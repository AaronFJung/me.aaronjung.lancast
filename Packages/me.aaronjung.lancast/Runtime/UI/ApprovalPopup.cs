using UnityEngine;

namespace AaronJung.LanCast.UI
{
    [AddComponentMenu("LAN Cast/UI/Approval Popup")]
    public class ApprovalPopup : MonoBehaviour
    {
        // Only one box. A second copy in another scene would double every popup.
        private static ApprovalPopup instance;

        [SerializeField] private LanCastDialog dialog;

        [Header("Icons")]
        [SerializeField] private Sprite browserIcon;
        [SerializeField] private Sprite addressIcon;
        [SerializeField] private Sprite codeIcon;
        [SerializeField] private Sprite allowIcon;
        [SerializeField] private Sprite denyIcon;

        private PairingRequest current;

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

        private void OnEnable()
        {
            LanCast.PairingRequested += this.Show;
        }

        private void OnDisable()
        {
            LanCast.PairingRequested -= this.Show;
        }

        private void OnDestroy()
        {
            if (instance == this)
            {
                instance = null;
            }
        }

        private void Show(PairingRequest request)
        {
            this.Forget();

            this.current = request;
            request.Closed += this.OnClosed; // also fires when the request times out, so the box closes itself

            this.dialog.Show(new DialogContent
            {
                Title = "Allow casting to this device?",
                Subtitle = "Everything you see in the headset will be shown on this device, live. You can stop casting at any time from the Casting menu.",
                Rows =
                {
                    new DialogRow(this.browserIcon, Describe(request.Viewer.UserAgent)),
                    new DialogRow(this.addressIcon, request.Viewer.RemoteAddress),
                    new DialogRow(this.codeIcon, request.Code.Insert(3, "-")), // the page shows it as "123-456"
                },
                Caption = "Check that their screen shows the same code.",
                PrimaryLabel = "Allow",
                PrimaryIcon = this.allowIcon,
                SecondaryLabel = "Deny",
                SecondaryIcon = this.denyIcon,
                TimeoutSeconds = request.SecondsLeft,
                OnPrimary = request.Approve,
                OnSecondary = request.Deny, // running out of time counts as a no
            });
        }

        private void OnClosed()
        {
            this.Forget();
            this.dialog.Hide();
        }

        private void Forget()
        {
            if (this.current != null)
            {
                this.current.Closed -= this.OnClosed;
                this.current = null;
            }
        }

        private static string Describe(string userAgent)
        {
            if (string.IsNullOrEmpty(userAgent)) return "Unknown Browser";

            // Edge says Chrome too, so it has to be checked first.
            var browser = userAgent.Contains("Edg/") ? "Edge"
                : userAgent.Contains("Chrome/") ? "Chrome"
                : userAgent.Contains("Firefox/") ? "Firefox"
                : "Browser";

            // Android says Linux and iPhone says Mac OS, so those come first.
            var system = userAgent.Contains("Windows") ? "Windows"
                : userAgent.Contains("Android") ? "Android"
                : userAgent.Contains("iPhone") || userAgent.Contains("iPad") ? "iOS"
                : userAgent.Contains("Mac OS") ? "Mac"
                : userAgent.Contains("Linux") ? "Linux"
                : null;

            return system != null ? $"{browser} on {system}" : browser;
        }
    }
}
