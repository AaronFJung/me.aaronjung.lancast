using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Unity.WebRTC;
using UnityEngine;

namespace AaronJung.LanCast
{
    // One browser watching. Unity's thread only.
    internal class ViewerSession : IDisposable
    {
        private const int IceGatheringTimeoutMilliseconds = 3000;

        private readonly RTCPeerConnection pc;
        private readonly VideoStreamTrack[] tracks;
        private readonly Func<StreamQuality> getQuality;
        private readonly Func<StreamState> currentState;
        private readonly Func<SceneInfo> currentCameras;
        private readonly ControlsLink controlsLink;

        // One per video line the browser asked for, in order. The line stays, only the track in it changes.
        private readonly List<RTCRtpSender> senders = new();

        private ControlChannel control;
        private Task closing;

        public ViewerInfo Info { get; }

        // True once the connection reached Connected, so we know whether anyone should hear about it leaving.
        public bool HasConnected { get; private set; }

        public event Action<ViewerSession> Connected;

        // Raised when the connection Failed or Closed, so whoever holds the list can drop us.
        public event Action<ViewerSession> Ended;

        public ViewerSession(VideoStreamTrack[] tracks, Func<StreamQuality> getQuality, ViewerInfo info, Func<StreamState> currentState, Func<SceneInfo> currentCameras, ControlsLink controlsLink)
        {
            this.tracks = tracks;
            this.getQuality = getQuality;
            this.Info = info;
            this.currentState = currentState;
            this.currentCameras = currentCameras;
            this.controlsLink = controlsLink;

            // LAN only: no STUN/TURN, host candidates only.
            var config = new RTCConfiguration { iceServers = new RTCIceServer[0] };
            this.pc = new RTCPeerConnection(ref config);

            // The page opens a data channel in its offer.
            this.pc.OnDataChannel = channel =>
            {
                this.control = new ControlChannel(channel, this.currentState, this.currentCameras, this.controlsLink);
            };

            this.pc.OnConnectionStateChange = state =>
            {
                Debug.Log($"LanCast viewer is {state}");

                if (state == RTCPeerConnectionState.Connected && !this.HasConnected)
                {
                    this.HasConnected = true;
                    this.Connected?.Invoke(this);
                }
                else if (state == RTCPeerConnectionState.Failed || state == RTCPeerConnectionState.Closed)
                {
                    this.Ended?.Invoke(this);
                }
            };
        }

        public void Send(StreamState state)
        {
            this.control?.SendState(state);
        }

        public void SendCameras(SceneInfo scene)
        {
            this.control?.SendCameras(scene);
        }

        public void SendControls()
        {
            this.control?.SendControls();
        }

        public void SendValue(int id, int value)
        {
            this.control?.SendValue(id, value);
        }

        // Puts a camera's video into each line, or nothing where there is no camera. No negotiation, so it takes about a frame.
        public void SetTracks(VideoStreamTrack[] newTracks)
        {
            for (var i = 0; i < this.senders.Count; i++)
            {
                this.senders[i].ReplaceTrack(i < newTracks.Length ? newTracks[i] : null);
            }
        }

        // FPS and bitrate for every line. A new size doesn't need this, the new texture just flows through.
        public void ApplyQuality(StreamQuality quality)
        {
            foreach (var sender in this.senders)
            {
                var error = SetLimits(sender, quality);
                if (error.errorType != RTCErrorType.None)
                {
                    Debug.LogWarning($"LanCast could not change a viewer's quality: {error.errorType}");
                }
            }
        }

        // Takes the browser's offer, returns the answer SDP to send back.
        // The token is cancelled when the HTTP side gave up on us, so we don't finish an offer nobody is waiting for.
        public async Task<string> AnswerAsync(string offer, CancellationToken cancellation)
        {
            // 1. Remote offer. Creates the recvonly video transceivers the browser asked for (one per camera it can show).
            var remote = new RTCSessionDescription { type = RTCSdpType.Offer, sdp = offer };
            await this.pc.SetRemoteDescription(ref remote).Asyncify();
            cancellation.ThrowIfCancellationRequested();

            // 2. H.264 only.
            // GetCapabilities lists codecs this device can send.
            // SetCodecPreferences restricts a transceiver to those codecs, in order. Must run before CreateAnswer.
            // rtx is kept so NACK retransmissions still work.
            var codecs = RTCRtpSender.GetCapabilities(TrackKind.Video).codecs
                .Where(c => c.mimeType.Equals("video/H264", StringComparison.OrdinalIgnoreCase)
                         || c.mimeType.Equals("video/rtx", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (!codecs.Any(c => c.mimeType.Equals("video/H264", StringComparison.OrdinalIgnoreCase))) throw new NotSupportedException("No H.264 encoder on this device");

            // 3. Every video line sends, even the empty ones. A line can only start later if it was agreed as sending now.
            //    A line with no camera gets a null track and just stays quiet until one is put in.
            var slot = 0;
            foreach (var transceiver in this.pc.GetTransceivers())
            {
                var codecErr = transceiver.SetCodecPreferences(codecs);
                if (codecErr != RTCErrorType.None) throw new WebRtcOperationException(new RTCError { errorType = codecErr, message = "SetCodecPreferences failed" });

                transceiver.Direction = RTCRtpTransceiverDirection.SendOnly;
                transceiver.Sender.ReplaceTrack(slot < this.tracks.Length ? this.tracks[slot] : null);

                this.senders.Add(transceiver.Sender);
                slot++;
            }

            // 4. Answer.
            var answerOp = await this.pc.CreateAnswer().Asyncify();
            var answer = answerOp.Desc;
            await this.pc.SetLocalDescription(ref answer).Asyncify();
            cancellation.ThrowIfCancellationRequested();

            // 5. Sender limits. Encodings only exist after negotiation, so this goes here.
            var quality = this.getQuality();
            foreach (var sender in this.senders)
            {
                var paramErr = SetLimits(sender, quality);
                if (paramErr.errorType != RTCErrorType.None) throw new WebRtcOperationException(paramErr);
            }

            // 6. No trickle: wait until every candidate is baked into the SDP.
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (this.pc.GatheringState != RTCIceGatheringState.Complete)
            {
                cancellation.ThrowIfCancellationRequested();
                if (timer.ElapsedMilliseconds > IceGatheringTimeoutMilliseconds) throw new TimeoutException("ICE gathering did not complete");
                await Task.Yield();
            }

            return this.pc.LocalDescription.sdp;
        }

        private static RTCError SetLimits(RTCRtpSender sender, StreamQuality quality)
        {
            var parameters = sender.GetParameters();
            foreach (var enc in parameters.encodings)
            {
                enc.maxFramerate = quality.MaxFramerate;
                enc.maxBitrate = quality.MaxBitrateBps;
            }
            return sender.SetParameters(parameters);
        }

        // Close() waits for WebRTC to tear down every video line, a few hundred ms on a Quest, so it runs on a pool thread.
        // Safe to call more than once.
        public Task CloseInBackground()
        {
            return this.closing ??= Task.Run(() => this.pc.Close());
        }

        // On Unity's thread, after CloseInBackground() finished. Frees what's left, which is quick once it's closed.
        public void Dispose()
        {
            this.pc.Dispose();
        }
    }

    internal class ViewerSessions
    {
        private readonly MainThreadBridge mainThread;
        private readonly Func<VideoStreamTrack[]> getTracks;
        private readonly Func<StreamQuality> getQuality;
        private readonly Func<StreamState> currentState;
        private readonly Func<SceneInfo> currentCameras;
        private readonly ControlsLink controlsLink;

        // Only ever touched on Unity's thread so no lock needed.
        private readonly List<ViewerSession> sessions = new();

        // Viewers that left and are still closing on a pool thread. The tracks they used can't be freed until they're done.
        private readonly List<ViewerSession> closing = new();
        private readonly List<Task> retiring = new();

        // False while LanCast is disabled, so an offer that raced the disable doesn't start a stream nobody is updating.
        public bool IsOpen { get; set; }

        // Everyone we're talking to, including ones still negotiating. This is what decides if we pay for rendering.
        public int Count => this.sessions.Count;

        // Only the ones that really connected. This is the number apps should show.
        public int ConnectedCount => this.sessions.Count(s => s.HasConnected);

        public event Action<ViewerInfo> ViewerConnected;
        public event Action<ViewerInfo> ViewerDisconnected;
        public event Action CountChanged;

        // getTracks gives the track for each video line, null where there is no camera.
        public ViewerSessions(MainThreadBridge mainThread, Func<VideoStreamTrack[]> getTracks, Func<StreamQuality> getQuality, Func<StreamState> currentState, Func<SceneInfo> currentCameras, ControlsLink controlsLink)
        {
            this.mainThread = mainThread;
            this.getTracks = getTracks;
            this.getQuality = getQuality;
            this.currentState = currentState;
            this.currentCameras = currentCameras;
            this.controlsLink = controlsLink;
        }

        // Safe to call from the HTTP thread, the work itself hops to Unity's.
        public Task<string> AcceptOfferAsync(OfferRequest offer, CancellationToken cancellation)
        {
            return this.mainThread.Run(() => this.AcceptOnMainThreadAsync(offer, cancellation));
        }

        private async Task<string> AcceptOnMainThreadAsync(OfferRequest offer, CancellationToken cancellation)
        {
            // Gave up or disabled between the request coming in and now.
            cancellation.ThrowIfCancellationRequested();
            if (!this.IsOpen) throw new InvalidOperationException("LanCast is disabled");

            var session = new ViewerSession(this.getTracks(), this.getQuality, offer.Viewer, this.currentState, this.currentCameras, this.controlsLink);
            session.Connected += this.OnConnected;
            session.Ended += this.Drop;
            this.sessions.Add(session);

            try
            {
                return await session.AnswerAsync(offer.Sdp, cancellation);
            }
            catch
            {
                this.Drop(session);
                throw;
            }
        }

        private void OnConnected(ViewerSession session)
        {
            session.Info.ConnectedAt = DateTime.UtcNow;

            this.ViewerConnected?.Invoke(session.Info);
            this.CountChanged?.Invoke();
        }

        // Safe to call twice, it just returns if the session was already dropped.
        public void Drop(ViewerSession session)
        {
            if (!this.sessions.Remove(session))
            {
                return;
            }

            this.retiring.Add(this.Retire(session));

            // Nobody heard about a viewer that never connected, so nobody needs to hear it left.
            if (session.HasConnected)
            {
                this.ViewerDisconnected?.Invoke(session.Info);
                this.CountChanged?.Invoke();
            }
        }

        public void DropAll()
        {
            // ToArray() since Drop() removes from the list we're looping over.
            foreach (var session in this.sessions.ToArray())
            {
                this.Drop(session);
            }
        }

        // Closes it without holding up the frame, then frees it back on Unity's thread (await resumes there).
        private async Task Retire(ViewerSession session)
        {
            this.closing.Add(session);

            try
            {
                await session.CloseInBackground();

                // FinishNow() may have freed it already.
                if (this.closing.Remove(session))
                {
                    session.Dispose();
                }
            }
            catch (Exception e)
            {
                // Never let it fail the task, whoever waits on WhenRetired() still has tracks to free.
                Debug.LogException(e);
            }
        }

        // Done once every viewer that left has closed and been freed. The tracks they used have to outlive them.
        public Task WhenRetired()
        {
            this.retiring.RemoveAll(t => t.IsCompleted);
            return Task.WhenAll(this.retiring);
        }

        // For quitting, when there's no next frame to finish on: wait for the closes right here and free everything.
        public void FinishNow()
        {
            foreach (var session in this.closing)
            {
                try
                {
                    session.CloseInBackground().Wait(2000);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }

                session.Dispose();
            }

            this.closing.Clear();
            this.retiring.Clear();
        }

        public void Broadcast(StreamState state)
        {
            foreach (var session in this.sessions)
            {
                session.Send(state);
            }
        }

        // Swaps what every viewer's video lines carry. No negotiation, the browser just gets different frames.
        public void SetTracks(VideoStreamTrack[] tracks)
        {
            foreach (var session in this.sessions)
            {
                session.SetTracks(tracks);
            }
        }

        public void ApplyQuality()
        {
            var quality = this.getQuality();

            foreach (var session in this.sessions)
            {
                session.ApplyQuality(quality);
            }
        }

        public void BroadcastControls()
        {
            foreach (var session in this.sessions)
            {
                session.SendControls();
            }
        }

        public void BroadcastValue(int id, int value)
        {
            foreach (var session in this.sessions)
            {
                session.SendValue(id, value);
            }
        }

        public void BroadcastCameras()
        {
            var scene = this.currentCameras();

            foreach (var session in this.sessions)
            {
                session.SendCameras(scene);
            }
        }
    }

    // What the controls channel needs from the service: the buttons to show, and what to do when one is pressed.
    internal class ControlsLink
    {
        public Func<List<ControlMenu>> Items;

        // Which build of the menus Items is. Ids are only good for the build they came with, so a press or pick carries it back.
        public Func<int> Version;

        // Control id, then the version the page had.
        public Action<int, int> Press;

        // Control id, the option number, then the version the page had.
        public Action<int, int, int> Select;
    }

    // The data channel to one page. The browser opens it. We send status and the buttons, and it sends back button presses.
    internal class ControlChannel
    {
        private readonly RTCDataChannel channel;
        private readonly ControlsLink link;

        public ControlChannel(RTCDataChannel channel, Func<StreamState> currentState, Func<SceneInfo> currentCameras, ControlsLink link)
        {
            this.channel = channel;
            this.link = link;

            this.channel.OnMessage = this.OnMessage;

            // A page that connects mid scene change should know right away.
            this.channel.OnOpen = () => this.SendAll(currentState(), currentCameras());

            // It might already be open by the time we get it.
            if (this.channel.ReadyState == RTCDataChannelState.Open)
            {
                this.SendAll(currentState(), currentCameras());
            }
        }

        public void SendState(StreamState state) => this.Send(ControlMessage.ForState(state));

        public void SendCameras(SceneInfo scene) => this.Send(ControlMessage.ForCameras(scene));

        private void SendAll(StreamState state, SceneInfo scene)
        {
            this.SendState(state);
            this.SendCameras(scene);
            this.SendControls();
        }

        public void SendControls() => this.Send(ControlMessage.ForControls(this.link.Items(), this.link.Version()));

        public void SendValue(int id, int value) => this.Send(ControlMessage.ForValue(id, value));

        // A page pressed a button.
        private void OnMessage(byte[] bytes)
        {
            try
            {
                var message = JsonUtility.FromJson<ControlMessage>(System.Text.Encoding.UTF8.GetString(bytes));
                if (message != null && message.type == "press")
                {
                    this.link.Press(message.id, message.version);
                }
                else if (message != null && message.type == "select")
                {
                    this.link.Select(message.id, message.value, message.version);
                }
            }
            catch (ArgumentException)
            {
                // Not JSON, ignore it.
            }
        }

        private void Send(ControlMessage message)
        {
            if (this.channel.ReadyState != RTCDataChannelState.Open)
            {
                return;
            }

            try
            {
                this.channel.Send(JsonUtility.ToJson(message));
            }
            catch (InvalidOperationException)
            {
                // Closed under us. The viewer is going away anyway.
            }
        }
    }

    // What goes over the data channel, as JSON. Web~/src/App.tsx reads it.
    [Serializable]
    internal class ControlItem
    {
        public int id;
        public string label;
        public string icon;

        // "button", "select", "toggle" or "submenu". The rest is for selects: "cycle" or "list", the choices, and which one is picked.
        // A toggle uses value too (1 is on). A submenu has the id of the menu it opens in target.
        public string kind = "button";
        public string style;
        public List<string> options;
        public int value;
        public int target;
    }

    // One drawer page: a title (what a Back row to it says) and its controls. Menu 0 is the top level.
    [Serializable]
    internal class ControlMenu
    {
        public int id;
        public string title;
        public List<ControlItem> items;
    }

    [Serializable]
    internal class ControlMessage
    {
        public int v = 1;
        public string type;
        public string state;

        // How many video lines have a camera in them. Only in "cameras" messages.
        public int count;

        // Goes up every time a scene binds its cameras, so a page can tell a new scene from the same one even when the count is the same.
        public int epoch;

        // The menus, in "controls" messages. And id is which control a page pressed, in "press" messages.
        public List<ControlMenu> menus;
        public int id;

        // Which build of the menus: sent with "controls", and back with "press" and "select" so an id from an older build is ignored.
        public int version;

        // Which option a select has: sent in "value" messages, and in "select" messages when a page picks one.
        public int value;

        public static ControlMessage ForControls(List<ControlMenu> menus, int version) => new() { type = "controls", menus = menus, version = version };

        public static ControlMessage ForValue(int id, int value) => new() { type = "value", id = id, value = value };

        public static ControlMessage ForState(StreamState state) => new() { type = "state", state = state.ToString().ToLowerInvariant() };

        public static ControlMessage ForCameras(SceneInfo scene) => new() { type = "cameras", count = scene.Count, epoch = scene.Epoch };
    }

    // The scene's camera count, and how many scenes have bound so far.
    internal readonly struct SceneInfo
    {
        public readonly int Count;
        public readonly int Epoch;

        public SceneInfo(int count, int epoch)
        {
            this.Count = count;
            this.Epoch = epoch;
        }
    }
}
