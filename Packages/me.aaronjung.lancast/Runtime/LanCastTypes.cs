using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;

namespace AaronJung.LanCast
{
    /// <summary>
    /// What the whole stream is doing right now. Sent to every page over the data channel.
    /// </summary>
    public enum ControlAction
    {
        // Only runs On Pressed.
        Custom,
        ReloadScene,
        LoadScene,
    }

    // What the page draws next to the label.
    public enum ControlIcon
    {
        None,
        Reset,
        Home,
        Play,
        Pause,
        Next,
        Back,
        Check,
        Up,
        Headset,
        Retry,
    }

    // A button runs something when it's pressed. A select holds one of several values. A toggle is on or off.
    // A submenu opens another menu in the viewer's drawer, with a Back row to return.
    public enum ControlKind
    {
        Button,
        Select,
        Toggle,
        Submenu,
    }

    // How a select looks on the page.
    public enum SelectStyle
    {
        // Cycle for up to 3 options, List for more.
        Auto,

        // A pill with the value on the right. Tapping it slides in the next option.
        Cycle,

        // A pill with the value on the right. Tapping it opens a panel with every option.
        List,
    }

    // One button, select, toggle or submenu in a LanCastMenu.
    [Serializable]
    public class LanCastControl
    {
        // Auto uses Cycle up to this many options.
        private const int AutoCycleMax = 3;

        public string Label = "Button";
        public ControlKind Kind;
        public ControlIcon Icon;
        public ControlAction Action = ControlAction.Custom;

        [Tooltip("Load Scene only: the scene's name, or its number in Build Settings.")]
        public string Scene;

        [Tooltip("Runs when the button is pressed, whatever the action is. For Custom it is the whole button.")]
        public UnityEvent OnPressed = new();

        [Tooltip("Select only: Cycle slides to the next option on each tap, List opens a panel with all of them. Auto picks Cycle for up to 3 options.")]
        public SelectStyle Style;

        [Tooltip("Select only: the choices, as the viewer reads them. The first one (0) is the default: it's what is picked when the scene starts.")]
        public string[] Options = { "Option 1", "Option 2" };

        // The option picked now, as an index into Options. Not saved: every scene start begins on the first one.
        [NonSerialized]
        private int selected;

        [Tooltip("Select only: runs with the number of the option (0 is the first) when a viewer or LanCast.SetSelected picks a different one.")]
        public UnityEvent<int> OnSelected = new();

        [Tooltip("Submenu only: the menu it opens. Opening it only changes that viewer's drawer, nothing runs on the headset. The row is hidden while the menu is disabled.")]
        public LanCastControlMenu Menu;

        [Tooltip("Toggle only: whether it is on. Starts as set here, and follows the viewer's taps while running.")]
        public bool On;

        [Tooltip("Toggle only: runs with the new state (true is on) when a viewer or LanCast.SetToggled flips it.")]
        public UnityEvent<bool> OnToggled = new();

        internal bool IsToggle => this.Kind == ControlKind.Toggle;

        // Flips it. Returns false if this isn't a toggle or it's already that way, and then nothing runs.
        internal bool SetOn(bool on)
        {
            if (!this.IsToggle || on == this.On)
            {
                return false;
            }

            this.On = on;
            this.OnToggled?.Invoke(on);
            return true;
        }

        internal bool IsSelect => this.Kind == ControlKind.Select && this.Options != null && this.Options.Length > 0;

        internal bool UsesList => this.Style == SelectStyle.List || (this.Style == SelectStyle.Auto && (this.Options?.Length ?? 0) > AutoCycleMax);

        // What goes out. Clamped, in case Options got shorter while it was picked.
        internal int CurrentOption => this.Options == null || this.Options.Length == 0 ? 0 : Mathf.Clamp(this.selected, 0, this.Options.Length - 1);

        // Picks an option. Returns false if it's not one of them or already picked, and then nothing runs.
        internal bool Select(int index)
        {
            if (!this.IsSelect || index < 0 || index >= this.Options.Length || index == this.CurrentOption)
            {
                return false;
            }

            this.selected = index;
            this.OnSelected?.Invoke(index);
            return true;
        }

        // owner is the scene of the menu that has this button, which is what Reload Scene reloads.
        internal void Press(UnityEngine.SceneManagement.Scene owner)
        {
            if (this.Kind != ControlKind.Button)
            {
                return;
            }

            this.OnPressed?.Invoke();

            if (this.Action == ControlAction.ReloadScene) LoadScene(owner.name);
            else if (this.Action == ControlAction.LoadScene) LoadScene(this.Scene);
        }

        // A scene's name, or its number in Build Settings. Unity can only load scenes that are in Build Settings, and just logs an error if not.
        private static void LoadScene(string scene)
        {
            var byNumber = int.TryParse(scene, out var number);

            if (!(byNumber ? Application.CanStreamedLevelBeLoaded(number) : Application.CanStreamedLevelBeLoaded(scene ?? "")))
            {
                Debug.LogWarning($"LAN Cast can't load scene \"{scene}\". It has to be in Build Settings.");
            }
            else if (byNumber) SceneManager.LoadScene(number);
            else SceneManager.LoadScene(scene);
        }
    }

    public enum AntiAliasing
    {
        None,
        Msaa2x,
        Msaa4x,
    }

    public enum StreamState
    {
        Live,

        // No camera is bound, usually mid scene change. The last frame stays on screen.
        Switching,

        // The app was paused (headset off, system menu).
        Paused,

        // LanCast.Disable() was called.
        Stopped
    }

    [Serializable]
    public class StreamQuality
    {
        public int Width = 1280;
        public int Height = 720;

        [Tooltip("Pick a number that divides the headset's refresh rate evenly, or the frames come unevenly. 18, 24, 36 and 72 for a 72 Hz Quest.")]
        public int FPS = 24;

        // Kbps in the inspector, WebRTC wants bits per second.
        [Tooltip("The most the video may use. About 0.1 bits per pixel per frame, and half as much again for busy scenes. 3500 suits 1280 x 720 at 24 fps.")]
        public int MaxBitrateKbps = 5000;

        [Tooltip("Smooths jagged edges, but every stream frame costs more. At 720p and above it usually isn't needed.")]
        public AntiAliasing AntiAliasing = AntiAliasing.None;

        [Tooltip("Shadows in the stream. Each stream frame has to draw them again, so leaving them off makes it cheaper. The wearer's own view isn't affected.")]
        public bool Shadows = false;

        public float FrameInterval => 1f / Mathf.Max(1, this.FPS);

        public uint MaxFramerate => (uint)Mathf.Max(1, this.FPS);

        public ulong MaxBitrateBps => (ulong)Mathf.Max(1, this.MaxBitrateKbps * 1000);

        // A copy, so changing the inspector values later doesn't change what's running behind LanCast's back.
        public StreamQuality Clone() => (StreamQuality)this.MemberwiseClone();

        // Same size and anti aliasing means the textures can stay. FPS, bitrate and shadows change in place either way.
        public bool SameTexture(StreamQuality other) => other != null && other.Width == this.Width && other.Height == this.Height && other.AntiAliasing == this.AntiAliasing;

        // The sample count the render texture wants.
        public int Samples => this.AntiAliasing switch
        {
            AntiAliasing.Msaa2x => 2,
            AntiAliasing.Msaa4x => 4,
            _ => 1,
        };
    }

    // One video in the viewer's page: either what the wearer sees, or a camera in the scene.
    [Serializable]
    public class StreamCamera
    {
        // The wearer's view. LAN Cast finds the camera tagged MainCamera and streams from its own camera on top of it.
        public bool Headset;

        // Used when Headset is off. A dedicated camera, LAN Cast takes it over and renders it into the stream.
        public Camera Camera;
    }

    // Who is watching. Handed to the events so the app can decide what to show.
    public class ViewerInfo
    {
        public string Id { get; }
        public string RemoteAddress { get; }
        public string UserAgent { get; }
        public DateTime ConnectedAt { get; internal set; }

        // True when the viewer was approved (or came back with a remembered token). Always false with pairing off.
        public bool IsPaired { get; internal set; }

        internal ViewerInfo(string remoteAddress, string userAgent)
        {
            this.Id = Guid.NewGuid().ToString("N").Substring(0, 8);
            this.RemoteAddress = remoteAddress;
            this.UserAgent = userAgent;
        }
    }

    public enum PairingMode
    {
        // Anyone on the network can watch.
        Off,

        // A new browser has to be approved in the headset first.
        RequireApproval
    }
}
