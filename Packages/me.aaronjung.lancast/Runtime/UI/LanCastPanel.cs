using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace AaronJung.LanCast.UI
{
    [AddComponentMenu("LAN Cast/UI/LAN Cast Panel")]
    public class LanCastPanel : MonoBehaviour
    {
        // Only one box. A second copy in another scene would double every popup.
        private static LanCastPanel instance;

        [Header("Box")]
        [SerializeField] private LanCastDialog panelDialog;

        [Header("Opening")]
        [Tooltip("How long the left Menu button (F2 in the editor) has to be held to open or close the panel, in seconds.")]
        [SerializeField] private float holdSeconds = 4f;

        [Header("Icons")]
        [SerializeField] private Sprite addressIcon;
        [SerializeField] private Sprite powerIcon;

        private float held;

        private void Awake()
        {
            if (instance != null && instance != this)
            {
                Destroy(this.gameObject);
                return;
            }
            instance = this;

            // LAN Cast keeps running through scene changes, so the box should too.
            if (this.transform.parent == null)
            {
                DontDestroyOnLoad(this.gameObject);
            }
        }

        // A long hold so it can't happen by accident, and on a button simulators rarely use.
        private void Update()
        {
            if (instance != this || !IsHeld())
            {
                this.held = 0f;
                return;
            }

            // Once per hold, at the moment it reaches the time.
            var before = this.held;
            this.held += Time.unscaledDeltaTime;

            if (before < this.holdSeconds && this.held >= this.holdSeconds)
            {
                this.Toggle();
            }
        }

        private static bool IsHeld()
        {
            if (Keyboard.current != null && Keyboard.current.f2Key.isPressed)
            {
                return true;
            }

            return InputDevices.GetDeviceAtXRNode(XRNode.LeftHand).TryGetFeatureValue(UnityEngine.XR.CommonUsages.menuButton, out var pressed) && pressed;
        }

        private void OnEnable()
        {
            LanCast.PanelRequested += this.Toggle;
            LanCast.ServerStarted += this.OnServerStarted;
        }

        private void OnDisable()
        {
            LanCast.PanelRequested -= this.Toggle;
            LanCast.ServerStarted -= this.OnServerStarted;
        }

        private void OnDestroy()
        {
            if (instance == this)
            {
                instance = null;
            }
        }

        public void Open()
        {
            this.panelDialog.Show(this.BuildContent(LanCast.IsEnabled, LanCast.Url));
        }

        public void Close()
        {
            this.panelDialog.Hide();
        }

        // Holding the button again closes it.
        public void Toggle()
        {
            if (this.panelDialog.IsOpen)
            {
                this.Close();
            }
            else
            {
                this.Open();
            }
        }

        private void Refresh()
        {
            this.panelDialog.Refresh(this.BuildContent(LanCast.IsEnabled, LanCast.Url));
        }

        private void OnServerStarted(string url) => this.Refresh();

        private DialogContent BuildContent(bool casting, string url)
        {
            var content = new DialogContent
            {
                Title = casting ? "Casting" : "Not Casting",
                Subtitle = casting
                    ? "Open the address below in Chrome or Edge on a device on the same network."
                    : "Enabling casting lets devices on your network watch everything you see in the headset, live.",
                PrimaryLabel = casting ? "Turn off" : "Turn on",
                PrimaryIcon = this.powerIcon,
                SecondaryLabel = "Close",
                StayOpenOnPrimary = true,
                OnPrimary = this.OnToggleCasting,
            };

            if (!casting)
            {
                return content;
            }

            if (url != null)
            {
                content.Rows.Add(new DialogRow(this.addressIcon, url.TrimEnd('/')));
            }

            return content;
        }

        private void OnToggleCasting()
        {
            if (LanCast.IsEnabled)
            {
                LanCast.Disable();
            }
            else
            {
                LanCast.Enable();
            }

            this.Refresh();
        }
    }

    internal static class LanCastUIMount
    {
        private static GameObject popup;
        private static GameObject panel;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init()
        {
            popup = null;
            panel = null;

            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;

            Mount();
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => Mount();

        private static void Mount()
        {
            // Only scenes with a streamer count, others leave things as they are.
            if (Object.FindObjectOfType<LanCastStreamer>() == null)
            {
                return;
            }

            if (!LanCastSettings.Current.BuiltInUI)
            {
                // Only ours. A popup or panel the scene placed itself stays.
                if (popup != null) Object.Destroy(popup);
                if (panel != null) Object.Destroy(panel);
                return;
            }

            // The buttons need an event system, and each scene brings its own or none.
            if (Object.FindObjectOfType<EventSystem>() == null)
            {
                new GameObject("EventSystem", typeof(EventSystem), typeof(XRUIInputModule));
            }

            // Each of these keeps itself alive through scene changes, and removes itself if a copy is already in the scene.
            if (popup == null)
            {
                popup = Object.Instantiate(Resources.Load<GameObject>("LanCastApprovalPopup"));
                popup.name = "LanCast Approval Popup";
            }
            if (panel == null)
            {
                panel = Object.Instantiate(Resources.Load<GameObject>("LanCastPanel"));
                panel.name = "LanCast Panel";
            }
        }
    }
}
