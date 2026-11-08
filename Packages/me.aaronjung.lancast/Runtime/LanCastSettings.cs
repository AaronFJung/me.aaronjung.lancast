using UnityEngine;

namespace AaronJung.LanCast
{
    /// <summary>
    /// The app wide settings, edited under Edit, Project Settings, LAN Cast. 
    /// </summary>
    public class LanCastSettings : ScriptableObject
    {
        [Tooltip("Turns casting on when the app launches. Only the first scene with a streamer counts, after that only the Casting panel or LanCast.Enable/Disable change it.")]
        public bool CastOnAppStart = true;

        [Tooltip("Most cameras viewers can see at once. Each one is its own video in the browser.")]
        [Range(1, 8)] public int MaxCameras = 4;

        [Tooltip("Adds LAN Cast's approval popup and Casting panel on their own when they're needed. Turn it off to use your own UI.")]
        public bool BuiltInUI = true;

        [Tooltip("Whether a new browser has to be approved in the headset first.")]
        public PairingMode Pairing = PairingMode.RequireApproval;

        [Tooltip("How long the headset waits for someone to approve a new viewer.")]
        public int PairingTimeoutSeconds = 60;

        public int Port = 8876;

        [Tooltip("Serve this page instead of the built in one.")]
        public TextAsset Content;

        [Tooltip("How smoothly the stream follows the headset, so viewers don't see every small shake. It's how long the stream takes to catch up, in seconds. 0 follows the headset exactly.")]
        [Range(0f, 0.5f)] public float HeadsetSmoothing = 0.1f;

        [Tooltip("The browser tab's title, like your company's name. Empty means LAN Cast.")]
        public string PageTitle;

        [Header("Intro")]
        [Tooltip("Shown on the browser page each time it opens, with the name under it. Leave both empty for no intro.")]
        public Texture2D IntroImage;

        [Tooltip("Shown under the intro image each time the browser page opens. Leave both empty for no intro.")]
        public string IntroName;

        private static LanCastSettings current;

        public static LanCastSettings Current
        {
            get
            {
                if (current == null)
                {
                    current = Resources.Load<LanCastSettings>("LanCastSettings");
                }

                if (current == null)
                {
                    current = CreateInstance<LanCastSettings>();
                }

                return current;
            }
        }

        // For projects with domain reload turned off, and so an asset created in the editor is picked up on the next play.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            current = null;
        }
    }
}
