using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using UnityEngine;

[assembly: InternalsVisibleTo("AaronJung.LanCast.Editor")]

namespace AaronJung.LanCast
{
    /// <summary>
    /// Lan Cast public interface.
    /// </summary>
    public static class LanCast
    {
        private static LanCastService service;

        // The last one turned off. Its viewers close in the background, so quitting has to be able to finish it.
        private static LanCastService stopping;

        // Remembered here, not in the service, so cameras bound before Enable() (or between a Disable and the next Enable) aren't lost.
        private static object boundOwner;
        private static Camera[] boundCameras = new Camera[0];
        private static StreamQuality boundQuality;

        // Every enabled LanCastMenu, in the order they were enabled. The service builds the pages' menus from them.
        private static readonly List<LanCastControlMenu> menus = new();

        // A menu came or went or changed. The service picks it up on its next tick, so a scene change's many menus go out once.
        internal static bool MenusDirty;

        internal static IReadOnlyList<LanCastControlMenu> Menus => menus;

        internal static PairingGate Gate = new(RaisePairingRequested);

        public static bool IsEnabled => service != null;

        public static StreamState State => service?.State ?? StreamState.Stopped;

        // What to type in the laptop's browser. Null until enabled.
        public static string Url => service?.Url;

        // Viewers that really connected, not the ones still negotiating or waiting for approval.
        public static int ViewerCount => service?.ViewerCount ?? 0;

        // How many cameras the viewers see right now.
        public static int CameraCount => boundCameras.Length;

        public static event Action<string> ServerStarted;
        public static event Action<ViewerInfo> ViewerConnected;
        public static event Action<ViewerInfo> ViewerDisconnected;
        public static event Action<int> ViewerCountChanged;
        public static event Action<StreamState> StateChanged;

        // Show Request.Code and call Approve() or Deny(). With nobody subscribed every new viewer is turned away.
        public static event Action<PairingRequest> PairingRequested;

        // For the app's own input (a held button, a menu) to ask whatever UI is listening to open.
        public static event Action PanelRequested;

        // Starts casting with the app wide LanCastSettings. Does nothing if it's already running. Call it on Unity's main thread.
        public static void Enable()
        {
            if (service != null)
            {
                return;
            }

            if (SynchronizationContext.Current == null)
            {
                Debug.LogError("LanCast.Enable() has to be called on Unity's main thread.");
                return;
            }

            service = new LanCastService(LanCastSettings.Current, boundCameras, boundQuality ?? new StreamQuality());
            service.Start();
        }

        // Tells the pages, then shuts everything down a moment later so the message can leave.
        public static void Disable()
        {
            Stop(immediate: false);
        }

        // Straight away, for quitting and the editor's play mode exit.
        internal static void Shutdown()
        {
            Stop(immediate: true);
        }

        private static void Stop(bool immediate)
        {
            var running = service;
            service = null;

            if (running != null)
            {
                stopping = running;
                running.Disable(immediate);
            }

            // Quitting: one turned off moments ago may still be closing connections in the background, and there's no next frame.
            if (immediate)
            {
                stopping?.FinishNow();
                stopping = null;
            }
        }

        // The cameras and quality the viewers get, up to LanCastSettings.MaxCameras. A new scene can swap them without anyone reconnecting.
        // The owner is whoever binds (a LanCastStreamer), so only it can unbind again.
        public static void Bind(object owner, IEnumerable<Camera> cameras, StreamQuality quality)
        {
            boundOwner = owner;
            boundCameras = cameras.Where(c => c != null).Take(LanCastSettings.Current.MaxCameras).ToArray();
            boundQuality = quality?.Clone() ?? new StreamQuality();
            service?.Bind(boundCameras, boundQuality);
        }

        // Only does anything if the owner is still the one bound. The new scene's Awake can run before the old one's OnDestroy, so the order isn't safe to assume.
        public static void Unbind(object owner)
        {
            if (!ReferenceEquals(boundOwner, owner))
            {
                return;
            }

            boundOwner = null;
            boundCameras = new Camera[0];
            service?.Bind(boundCameras, boundQuality ?? new StreamQuality());
        }

        internal static void AddMenu(LanCastControlMenu menu)
        {
            if (!menus.Contains(menu))
            {
                menus.Add(menu);
            }
            MenusDirty = true;
        }

        internal static void RemoveMenu(LanCastControlMenu menu)
        {
            menus.Remove(menu);
            MenusDirty = true;
        }

        internal static void MenusChanged()
        {
            MenusDirty = true;
        }

        // Picks an option of a select from the app. Every page follows, and OnSelected runs like it does for a page's pick.
        public static void SetSelected(LanCastControl control, int index)
        {
            if (service != null)
            {
                service.SetSelected(control, index);
            }
            else
            {
                control?.Select(index);
            }
        }

        // Flips a toggle from the app. Every page follows, and OnToggled runs like it does for a page's tap.
        public static void SetToggled(LanCastControl control, bool on)
        {
            if (service != null)
            {
                service.SetToggled(control, on);
            }
            else
            {
                control?.SetOn(on);
            }
        }

        // Changes resolution, FPS and bitrate while casting. Nobody gets disconnected.
        public static void SetQuality(StreamQuality quality)
        {
            boundQuality = quality.Clone();
            service?.Bind(boundCameras, boundQuality, newScene: false);
        }

        public static void RequestPanel()
        {
            Raise(PanelRequested);
        }

        // Every remembered browser has to be approved again.
        public static void RevokeAllPairings()
        {
            Gate.RevokeAll();
        }

        internal static void RaiseServerStarted(string url) => Raise(ServerStarted, url);
        internal static void RaiseViewerConnected(ViewerInfo viewer) => Raise(ViewerConnected, viewer);
        internal static void RaiseViewerDisconnected(ViewerInfo viewer) => Raise(ViewerDisconnected, viewer);
        internal static void RaiseViewerCountChanged(int count) => Raise(ViewerCountChanged, count);
        internal static void RaiseStateChanged(StreamState state) => Raise(StateChanged, state);

        // False if nobody is subscribed.
        internal static bool RaisePairingRequested(PairingRequest request)
        {
            if (PairingRequested == null)
            {
                return false;
            }

            Raise(PairingRequested, request);
            return true;
        }

        // One subscriber throwing shouldn't stop the others, or break the connection code that raised it.
        private static void Raise(Action action)
        {
            if (action == null) return;

            foreach (Action handler in action.GetInvocationList())
            {
                try { handler(); }
                catch (Exception e) { Debug.LogException(e); }
            }
        }

        private static void Raise<T>(Action<T> action, T argument)
        {
            if (action == null) return;

            foreach (Action<T> handler in action.GetInvocationList())
            {
                try { handler(argument); }
                catch (Exception e) { Debug.LogException(e); }
            }
        }

        // For projects with domain reload turned off, statics would otherwise survive into the next play.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            service = null;
            stopping = null;
            boundOwner = null;
            boundCameras = new Camera[0];
            boundQuality = null;
            menus.Clear();
            MenusDirty = false;
            Gate = new PairingGate(RaisePairingRequested);

            ServerStarted = null;
            ViewerConnected = null;
            ViewerDisconnected = null;
            ViewerCountChanged = null;
            StateChanged = null;
            PairingRequested = null;
            PanelRequested = null;
        }
    }
}
