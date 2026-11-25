using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Unity.WebRTC;
using UnityEngine;

namespace AaronJung.LanCast
{
    // Everything that has to outlive scenes. LanCast (the static) holds the one instance, LanCastRunner gives it Unity callbacks.
    internal class LanCastService
    {
        // Time for the Stopped message to leave before the connections are cut.
        private const float FlushSeconds = 0.25f;

        private readonly LanCastSettings settings;
        private readonly MainThreadBridge mainThread = new();
        private readonly ViewerSessions viewers;
        private readonly LanCastHttpServer httpServer;
        private readonly AndroidWifiLock wifiLock = new();
        private readonly CameraCapture[] captures;
        private readonly FrameThrottle throttle = new();

        private LanCastRunner runner;
        private Camera[] cameras;

        // Every control the pages were sent, by the id they know it by, and the scene of the menu it's in (what Reload Scene reloads).
        // And the menus themselves, as the pages get them.
        private LanCastControl[] controls = new LanCastControl[0];
        private UnityEngine.SceneManagement.Scene[] controlScenes = new UnityEngine.SceneManagement.Scene[0];
        private List<ControlMenu> menus = new() { new ControlMenu { id = 0, title = "Controls", items = new List<ControlItem>() } };

        // Goes up on every build of the menus. Ids change between builds, so a press or pick from a page with an older build is ignored.
        private int menusVersion;

        // A build that came out empty between scenes wasn't sent. The next scene binding sends what's there, even if it has no menus.
        private bool menusHeldBack;

        // What the captures were built for. FPS and bitrate change in place, a new size needs new textures.
        private StreamQuality quality;
        private StreamQuality builtQuality;

        // Goes up on every Bind, and goes out with the camera count. A page fades on it, so a scene with the same count still fades.
        private int sceneEpoch;

        private bool renderedThisFrame;
        private bool paused;
        private bool disabled;

        public StreamState State { get; private set; }

        // Looked up each time, so joining a network after casting started still shows the right address.
        public string Url => $"http://{NetworkAddress.Best()}:{this.settings.Port}{LanCastHttpServer.PagePath}";

        public int ViewerCount => this.viewers.ConnectedCount;

        public int CameraCount => this.cameras.Length;

        // Must be created on Unity's main thread, MainThreadBridge captures it.
        public LanCastService(LanCastSettings settings, Camera[] cameras, StreamQuality quality)
        {
            this.settings = settings;
            this.captures = new CameraCapture[settings.MaxCameras];
            this.cameras = cameras;
            this.quality = quality;
            this.State = this.ComputeState();

            this.viewers = new ViewerSessions(this.mainThread, this.Tracks, () => this.quality, () => this.State, () => new SceneInfo(this.CameraCount, this.sceneEpoch), new ControlsLink { Items = () => this.menus, Version = () => this.menusVersion, Press = this.PressFromPage, Select = this.SelectFromPage }) { IsOpen = true };
            this.viewers.ViewerConnected += LanCast.RaiseViewerConnected;
            this.viewers.ViewerDisconnected += LanCast.RaiseViewerDisconnected;
            this.viewers.CountChanged += () => LanCast.RaiseViewerCountChanged(this.ViewerCount);

            var pairingTimeoutMilliseconds = settings.PairingTimeoutSeconds * 1000;

            // The page asks for these first, so it knows whether to expect a pairing step, how many videos to offer and
            // what to show in its intro. Pairing gets its own wait on top of the usual 5s.
            var introPng = EncodeIntro(settings.IntroImage);
            var settingsJson = JsonUtility.ToJson(new SettingsMessage
            {
                pairing = settings.Pairing == PairingMode.RequireApproval,
                pairTimeoutSeconds = settings.PairingTimeoutSeconds,
                maxCameras = settings.MaxCameras,
                introName = settings.IntroName,
                introImage = introPng != null,
            });
            this.httpServer = new LanCastHttpServer(settings.Port, WebClientPage.Load(settings.Content, settings.PageTitle), settingsJson, introPng, this.AuthorizeAsync, this.viewers.AcceptOfferAsync, pairingTimeoutMilliseconds + 5000);

            // Menus enabled before casting started.
            this.RebuildMenus(broadcast: false);
        }

        // The image as PNG bytes for the page's intro, through a RenderTexture so it works whatever the texture's import settings.
        private static byte[] EncodeIntro(Texture2D image)
        {
            if (image == null)
            {
                return null;
            }

            var scale = Mathf.Min(1f, 512f / Mathf.Max(image.width, image.height));
            var width = Mathf.Max(1, Mathf.RoundToInt(image.width * scale));
            var height = Mathf.Max(1, Mathf.RoundToInt(image.height * scale));

            var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var previous = RenderTexture.active;
            var copy = new Texture2D(width, height, TextureFormat.RGBA32, false);

            try
            {
                Graphics.Blit(image, target);
                RenderTexture.active = target;
                copy.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                copy.Apply();
                return copy.EncodeToPNG();
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.Destroy(copy);
            }
        }

        public void Start()
        {
            // Don't call WebRTC.ConfigureNativeLogging: a second call (casting off and on) crashes the next connection.
            this.runner = LanCastRunner.Create(this);

            // The server first, so nothing below can stop the page from being reachable.
            var serving = this.httpServer.Start();

            // Only removes latency spikes. Without it (no WAKE_LOCK permission, for one) casting still works.
            try
            {
                this.wifiLock.Acquire();
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"LanCast could not take the WiFi low latency lock, casting works without it: {e.Message}");
            }

            // Made up front so a viewer connecting doesn't hitch the headset. Nothing renders or encodes until someone watches.
            this.SyncCaptures();
            this.runner.StartCoroutine(this.PushRenderedFrames());

            if (serving)
            {
                Debug.Log($"LanCast is casting at {this.Url}");
                LanCast.RaiseServerStarted(this.Url);
            }
        }

        // Builds the menus the pages get from every enabled LanCastMenu. Menu 0 is the top level: the menus no other menu opens as a submenu,
        // their controls one after another. Every other menu is one that a submenu row opens, with its own id (the menu's instance id,
        // so one menu coming or going doesn't renumber the rest). A pair of menus that only open each other has no top level to
        // start from, so the first of them becomes one.
        // broadcast sends the result to the pages that are watching.
        private void RebuildMenus(bool broadcast)
        {
            LanCast.MenusDirty = false;

            var active = new List<LanCastControlMenu>();
            foreach (var menu in LanCast.Menus)
            {
                if (menu != null && menu.isActiveAndEnabled) active.Add(menu);
            }

            var activeSet = new HashSet<LanCastControlMenu>(active);
            var opened = new HashSet<LanCastControlMenu>();
            foreach (var menu in active)
            {
                foreach (var control in menu.Controls)
                {
                    if (control != null && control.Kind == ControlKind.Submenu && control.Menu != null && control.Menu != menu) opened.Add(control.Menu);
                }
            }

            var roots = new List<LanCastControlMenu>();
            foreach (var menu in active)
            {
                if (!opened.Contains(menu)) roots.Add(menu);
            }

            var reached = new HashSet<LanCastControlMenu>(roots);
            void Reach(LanCastControlMenu from)
            {
                foreach (var control in from.Controls)
                {
                    if (control != null && control.Kind == ControlKind.Submenu && control.Menu != null && activeSet.Contains(control.Menu) && reached.Add(control.Menu))
                    {
                        Reach(control.Menu);
                    }
                }
            }

            foreach (var root in roots.ToArray()) Reach(root);

            foreach (var menu in active)
            {
                if (reached.Add(menu))
                {
                    roots.Add(menu);
                    Reach(menu);
                }
            }

            var top = new ControlMenu { id = 0, title = roots.Count == 1 ? roots[0].DisplayTitle : "Controls", items = new List<ControlItem>() };
            var wire = new List<ControlMenu> { top };
            var wireOf = new Dictionary<LanCastControlMenu, ControlMenu>();

            foreach (var menu in active)
            {
                if (roots.Contains(menu))
                {
                    wireOf[menu] = top;
                }
                else
                {
                    var child = new ControlMenu { id = menu.GetInstanceID(), title = menu.DisplayTitle, items = new List<ControlItem>() };
                    wire.Add(child);
                    wireOf[menu] = child;
                }
            }

            var flat = new List<LanCastControl>();
            var scenes = new List<UnityEngine.SceneManagement.Scene>();

            // Top level menus first, in the order they were enabled, then the rest.
            var order = new List<LanCastControlMenu>(roots);
            order.AddRange(active.FindAll(m => !roots.Contains(m)));

            foreach (var menu in order)
            {
                var into = wireOf[menu];

                foreach (var control in menu.Controls)
                {
                    if (control == null)
                    {
                        continue;
                    }

                    var item = new ControlItem { id = flat.Count, label = control.Label, icon = control.Icon.ToString().ToLowerInvariant() };

                    if (control.Kind == ControlKind.Submenu)
                    {
                        // Nowhere to go: no menu, a disabled one, or this one itself.
                        if (control.Menu == null || !wireOf.TryGetValue(control.Menu, out var target) || target == into)
                        {
                            continue;
                        }

                        item.kind = "submenu";
                        item.target = target.id;
                    }
                    else if (control.Kind == ControlKind.Select)
                    {
                        item.kind = "select";
                        item.style = control.UsesList ? "list" : "cycle";
                        item.options = control.Options != null ? new List<string>(control.Options) : new List<string>();
                        item.value = control.CurrentOption;
                    }
                    else if (control.IsToggle)
                    {
                        item.kind = "toggle";
                        item.value = control.On ? 1 : 0;
                    }

                    flat.Add(control);
                    scenes.Add(menu.gameObject.scene);
                    into.items.Add(item);
                }
            }

            this.controls = flat.ToArray();
            this.controlScenes = scenes.ToArray();
            this.menus = wire;
            this.menusVersion++;

            // The old scene's menus are gone and the next one's aren't there yet: the pages keep what they have until it's here.
            // What they press meanwhile has an older version, so it's ignored.
            var between = flat.Count == 0 && this.cameras.Length == 0;
            this.menusHeldBack = between;

            if (broadcast && !between)
            {
                this.viewers.BroadcastControls();
            }
        }

        private void PressFromPage(int id, int version)
        {
            if (version == this.menusVersion) this.PressControl(id);
        }

        private void SelectFromPage(int id, int value, int version)
        {
            if (version == this.menusVersion) this.SelectControl(id, value);
        }

        // A page picked an option or flipped a toggle (value 1 is on), or the app did. Every page gets the value that stands afterwards,
        // the one that asked too, so a change that was refused puts its page back.
        private void SelectControl(int id, int value)
        {
            if (id < 0 || id >= this.controls.Length)
            {
                return;
            }

            var control = this.controls[id];
            if (!control.IsSelect && !control.IsToggle)
            {
                return;
            }

            try
            {
                if (control.IsToggle) control.SetOn(value != 0);
                else control.Select(value);
            }
            catch (System.Exception e)
            {
                Debug.LogException(e);
            }

            this.viewers.BroadcastValue(id, control.IsToggle ? (control.On ? 1 : 0) : control.CurrentOption);
        }

        public void SetSelected(LanCastControl control, int index)
        {
            this.SelectControl(System.Array.IndexOf(this.controls, control), index);
        }

        public void SetToggled(LanCastControl control, bool on)
        {
            this.SelectControl(System.Array.IndexOf(this.controls, control), on ? 1 : 0);
        }

        // A page pressed button id. Ignored if there's no such button, for example in the middle of a scene change.
        private void PressControl(int id)
        {
            if (id < 0 || id >= this.controls.Length)
            {
                return;
            }

            try
            {
                this.controls[id].Press(this.controlScenes[id]);
            }
            catch (System.Exception e)
            {
                Debug.LogException(e);
            }
        }

        // A scene's cameras and quality. Viewers stay connected: the video lines stay, only what feeds them changes.
        // newScene is false for a quality change in the same scene, so the pages don't fade for it.
        public void Bind(Camera[] newCameras, StreamQuality newQuality, bool newScene = true)
        {
            this.cameras = newCameras;
            this.quality = newQuality;
            if (newScene) this.sceneEpoch++;

            // A scene with no menus at all never makes the menus change, so the pages would keep the last scene's. Send what's there now.
            if (this.menusHeldBack && newCameras.Length > 0) LanCast.MenusDirty = true;

            var old = this.SyncCaptures();

            this.viewers.SetTracks(this.Tracks());
            this.viewers.ApplyQuality();
            this.viewers.BroadcastCameras();

            this.FreeWhenRetired(old);
            this.RefreshState();
        }

        // Viewers still connected let go of these just now, but one that left may still be closing with them.
        private async void FreeWhenRetired(List<CameraCapture> old)
        {
            if (old.Count == 0)
            {
                return;
            }

            await this.viewers.WhenRetired();

            foreach (var capture in old)
            {
                capture.Dispose();
            }
        }

        // Called by the runner every LateUpdate.
        public void Tick()
        {
            // A scene can take its cameras with it without telling anyone, so look every frame.
            this.RefreshState();

            // Menus enabled, disabled or edited since the last frame. Looked at here so a scene full of them goes out as one message.
            if (LanCast.MenusDirty)
            {
                this.RebuildMenus(broadcast: true);
            }

            // Nobody watching, don't pay for the render.
            if (this.viewers.Count == 0)
            {
                return;
            }

            if (!this.throttle.ShouldRender(Time.unscaledTime, Time.unscaledDeltaTime, this.quality.FrameInterval))
            {
                return;
            }

            foreach (var capture in this.captures)
            {
                if (capture != null && capture.Render(this.quality.Shadows))
                {
                    this.renderedThisFrame = true;
                }
            }
        }

        public void SetPaused(bool paused)
        {
            this.paused = paused;
            this.RefreshState();
        }

        // immediate skips the short wait for the Stopped message to leave. For quitting, where there's no next frame.
        public void Disable(bool immediate)
        {
            if (this.disabled)
            {
                return;
            }

            this.disabled = true;
            this.viewers.IsOpen = false;
            LanCast.Gate.CancelPending();

            // Tell the pages first, they're still connected.
            this.RefreshState();

            // Free the port now so Enable() can run again right away.
            this.httpServer.Dispose();
            this.wifiLock.Release();

            if (immediate || this.runner == null)
            {
                this.FinishNow();
            }
            else
            {
                this.runner.RunAfter(FlushSeconds, this.Teardown);
            }
        }

        // The connections close in the background, the tracks and textures go once they're done.
        private async void Teardown()
        {
            this.viewers.DropAll();
            await this.viewers.WhenRetired();
            this.FreeCaptures();
        }

        // For quitting and leaving play mode, there's no next frame: close and free everything right here.
        // Also called on one that was turned off moments ago and may still be closing in the background.
        public void FinishNow()
        {
            this.viewers.DropAll();
            this.viewers.FinishNow();
            this.FreeCaptures();
        }

        // Safe to call twice.
        private void FreeCaptures()
        {
            for (var i = 0; i < this.captures.Length; i++)
            {
                this.captures[i]?.Dispose();
                this.captures[i] = null;
            }

            this.runner?.DestroySelf();
            this.runner = null;
        }

        // One capture per bound camera. Returns the ones nobody wants any more, for the caller to dispose once
        // the viewers have stopped using their tracks.
        private List<CameraCapture> SyncCaptures()
        {
            var old = new List<CameraCapture>();

            // A new size needs new textures. Anything else the senders take in place.
            if (this.builtQuality != null && !this.builtQuality.SameTexture(this.quality))
            {
                for (var i = 0; i < this.captures.Length; i++)
                {
                    if (this.captures[i] != null) old.Add(this.captures[i]);
                    this.captures[i] = null;
                }
            }
            this.builtQuality = this.quality.Clone();

            for (var i = 0; i < this.captures.Length; i++)
            {
                if (i < this.cameras.Length)
                {
                    this.captures[i] ??= new CameraCapture(this.quality);
                    this.captures[i].Bind(this.cameras[i]);
                }
                else if (this.captures[i] != null)
                {
                    old.Add(this.captures[i]);
                    this.captures[i] = null;
                }
            }

            return old;
        }

        // One entry per video line, null where there is no camera.
        private VideoStreamTrack[] Tracks()
        {
            var tracks = new VideoStreamTrack[this.captures.Length];
            for (var i = 0; i < tracks.Length; i++)
            {
                tracks[i] = this.captures[i]?.Track;
            }
            return tracks;
        }

        // Steps Unity.WebRTC's own update loop by hand, only on frames something rendered.
        // WebRTC.Update() copies every track's texture into its encoder at the end of the frame. Without it the browser connects and gets nothing.
        private IEnumerator PushRenderedFrames()
        {
            var update = WebRTC.Update();
            update.MoveNext(); // runs it up to its first WaitForEndOfFrame

            var endOfFrame = new WaitForEndOfFrame();
            while (true)
            {
                yield return endOfFrame;

                if (this.renderedThisFrame)
                {
                    this.renderedThisFrame = false;
                    update.MoveNext(); // does the copy into the encoders, then parks at its next yield
                }
            }
        }

        private Task<string> AuthorizeAsync(OfferRequest offer, CancellationToken cancellation)
        {
            if (this.settings.Pairing == PairingMode.Off)
            {
                return Task.FromResult<string>(null);
            }

            return this.mainThread.Run(() =>
            {
                if (!this.viewers.IsOpen) throw new System.InvalidOperationException("LanCast is disabled");

                return LanCast.Gate.AuthorizeAsync(offer.Viewer, offer.Code, offer.Token, this.settings.PairingTimeoutSeconds * 1000, cancellation);
            });
        }

        private StreamState ComputeState()
        {
            if (this.disabled) return StreamState.Stopped;
            if (this.paused) return StreamState.Paused;
            if (this.cameras.Length == 0) return StreamState.Switching;

            return StreamState.Live;
        }

        private void RefreshState()
        {
            var state = this.ComputeState();

            if (state == this.State)
            {
                return;
            }

            this.State = state;
            this.viewers.Broadcast(state);
            LanCast.RaiseStateChanged(state);
        }
    }

    public static class WebClientPage
    {
        // Built by npm run build in Web~, lands in Runtime/Resources.
        private const string ResourceName = "LanCastClient";

        // If it isn't there serve a test page instead of throwing a NullReferenceException.
        private const string Fallback = "<!DOCTYPE html><html><head><title>Test</title></head><body><p>Hello! LanCastClient is missing, run npm run build in the package's Web~ folder.</p></body></html>";

        public static string Load(TextAsset overridePage, string title)
        {
            var page = overridePage != null ? overridePage : Resources.Load<TextAsset>(ResourceName);
            var html = page != null ? page.text : Fallback;

            // Put in the headset side, so the tab already has the right name before the page's code runs.
            if (!string.IsNullOrWhiteSpace(title))
            {
                html = Regex.Replace(html, "<title>[^<]*</title>", $"<title>{System.Net.WebUtility.HtmlEncode(title.Trim())}</title>");
            }

            return html;
        }
    }
}
