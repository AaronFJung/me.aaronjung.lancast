using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace AaronJung.LanCast.UI
{
    [AddComponentMenu("LAN Cast/UI/LAN Cast Dialog")]
    public class LanCastDialog : MonoBehaviour
    {
        [Header("Parts")]
        [Tooltip("The visible card. Keep this script on a parent that stays active.")]
        [SerializeField] private GameObject panel;
        [SerializeField] private TMP_Text titleText;
        [SerializeField] private TMP_Text subtitleText;
        [SerializeField] private TMP_Text captionText;
        [Tooltip("Where the rows go.")]
        [SerializeField] private Transform body;
        [Tooltip("The row that gets copied for each line. Leave it switched off.")]
        [SerializeField] private LanCastDialogRow rowTemplate;

        [Header("Buttons")]
        [SerializeField] private Button primaryButton;
        [SerializeField] private TMP_Text primaryLabel;
        [SerializeField] private Image primaryIcon;
        [Tooltip("The bright part of the primary button. It shrinks from right to left while a timeout runs.")]
        [SerializeField] private RectTransform primaryFill;
        [SerializeField] private Button secondaryButton;
        [SerializeField] private TMP_Text secondaryLabel;
        [SerializeField] private Image secondaryIcon;

        [Header("Look")]
        [Tooltip("Colors the primary button. Applied when the app starts.")]
        [SerializeField] private Color accent = new Color(0.812f, 0.725f, 0.569f);

        [Header("Following the wearer")]
        [Tooltip("The headset camera. Empty means Camera.main.")]
        [SerializeField] private Transform head;
        [Tooltip("Meters in front of them.")]
        [SerializeField] private float distance = 1.2f;
        [Tooltip("How far they can look away before the box comes back to them.")]
        [SerializeField] private float followAngle = 30f;
        [SerializeField] private float followSpeed = 4f;

        private readonly List<GameObject> rows = new();

        private Sprite defaultPrimaryIcon;
        private Sprite defaultSecondaryIcon;
        private DialogContent content;
        private float shownAt;
        private bool prepared;
        private bool following;

        public bool IsOpen => this.panel.activeSelf;

        // Raised once each time the box closes, whichever way.
        public event Action Closed;

        private Transform Head => this.head != null ? this.head : (Camera.main != null ? Camera.main.transform : null);

        private void Awake()
        {
            this.Prepare();
            this.SetVisible(false);
        }

        // Done once, from Awake or from the first Show, whichever comes first.
        private void Prepare()
        {
            if (this.prepared)
            {
                return;
            }
            this.prepared = true;

            this.defaultPrimaryIcon = this.primaryIcon.sprite;
            this.defaultSecondaryIcon = this.secondaryIcon.sprite;

            this.ApplyAccent();

            this.primaryButton.onClick.AddListener(this.OnPrimary);
            this.secondaryButton.onClick.AddListener(this.OnSecondary);
        }

        // Shows the box in front of the wearer. If one is already open it is replaced.
        public void Show(DialogContent newContent)
        {
            this.Prepare();
            this.Apply(newContent);
            this.shownAt = Time.unscaledTime;

            // A world space canvas needs an event camera for mouse clicks (the editor). In VR the XR raycaster handles it.
            var canvas = this.panel.GetComponent<Canvas>();
            if (canvas != null && canvas.worldCamera == null)
            {
                canvas.worldCamera = Camera.main;
            }

            this.transform.position = this.SpotInFront();
            this.SetVisible(true);
        }

        // Changes what an open box says, for things that update while it is on screen (a viewer count, a state).
        // It doesn't move the box or restart a countdown. Does nothing if the box is closed.
        public void Refresh(DialogContent newContent)
        {
            if (!this.IsOpen)
            {
                return;
            }

            this.Prepare();
            this.Apply(newContent);
        }

        private void Apply(DialogContent newContent)
        {
            this.content = newContent;

            this.SetText(this.titleText, newContent.Title);
            this.SetText(this.subtitleText, newContent.Subtitle);
            this.SetText(this.captionText, newContent.Caption);

            this.primaryLabel.text = newContent.PrimaryLabel;
            this.secondaryLabel.text = newContent.SecondaryLabel;
            this.primaryIcon.sprite = newContent.PrimaryIcon != null ? newContent.PrimaryIcon : this.defaultPrimaryIcon;
            this.secondaryIcon.sprite = newContent.SecondaryIcon != null ? newContent.SecondaryIcon : this.defaultSecondaryIcon;

            this.ClearRows();
            foreach (var row in newContent.Rows)
            {
                var view = Instantiate(this.rowTemplate, this.body);
                view.gameObject.SetActive(true);
                view.Set(row);
                this.rows.Add(view.gameObject);
            }
            this.body.gameObject.SetActive(this.rows.Count > 0);
        }

        // Closes the box without calling any of the actions.
        public void Hide()
        {
            if (!this.IsOpen)
            {
                return;
            }

            this.SetVisible(false);
            this.ClearRows();
            this.Closed?.Invoke();
        }

        private void OnPrimary()
        {
            if (this.content != null && this.content.StayOpenOnPrimary)
            {
                this.content.OnPrimary?.Invoke();
                return;
            }

            this.Finish(this.content?.OnPrimary);
        }

        private void OnSecondary()
        {
            this.Finish(this.content?.OnSecondary);
        }

        // Close first, then run the action, so an action can open the next box.
        private void Finish(Action action)
        {
            this.Hide();
            action?.Invoke();
        }

        private void Update()
        {
            if (!this.IsOpen || this.content == null || this.content.TimeoutSeconds <= 0f)
            {
                return;
            }

            // Only the right edge moves, so the fill drains from right to left.
            var left = 1f - (Time.unscaledTime - this.shownAt) / this.content.TimeoutSeconds;
            this.primaryFill.anchorMax = new Vector2(Mathf.Clamp01(left), 1f);

            if (left <= 0f)
            {
                this.Finish(this.content.OnTimeout ?? this.content.OnSecondary);
            }
        }

        private void LateUpdate()
        {
            var h = this.Head;
            if (!this.IsOpen || h == null)
            {
                return;
            }

            var flat = Vector3.ProjectOnPlane(h.forward, Vector3.up).normalized;
            var toPanel = Vector3.ProjectOnPlane(this.transform.position - h.position, Vector3.up);

            // Start chasing once they've looked well away, so it doesn't swim with every small head movement.
            // Then keep going until it's back in front of them, so it glides there in one go instead of in steps.
            if (Vector3.Angle(flat, toPanel) > this.followAngle)
            {
                this.following = true;
            }

            if (this.following)
            {
                var target = this.SpotInFront();

                // Same speed at any frame rate, and it still moves while the game itself is paused (time scale 0).
                var step = 1f - Mathf.Exp(-this.followSpeed * Time.unscaledDeltaTime);
                this.transform.position = Vector3.Lerp(this.transform.position, target, step);

                if ((this.transform.position - target).sqrMagnitude < 0.0004f)
                {
                    this.following = false;
                }
            }

            // Always face them. Canvas text reads when you look along the canvas's forward direction.
            var away = this.transform.position - h.position;
            if (away.sqrMagnitude > 0.0001f)
            {
                this.transform.rotation = Quaternion.LookRotation(away);
            }
        }

        // A part with no text is switched off, so the layout closes the gap instead of leaving an empty line.
        private void SetText(TMP_Text label, string value)
        {
            label.gameObject.SetActive(!string.IsNullOrEmpty(value));
            label.text = value;
        }

        private void SetVisible(bool visible)
        {
            this.panel.SetActive(visible);

            // Start every box with a full primary button.
            if (visible)
            {
                this.primaryFill.anchorMax = Vector2.one;
            }
        }

        private void ClearRows()
        {
            foreach (var row in this.rows)
            {
                // Destroy waits until the end of the frame, so hide it now or the layout still counts it.
                row.SetActive(false);

                // Destroy does nothing outside play mode (the editor previewing a prefab).
                if (Application.isPlaying) Destroy(row);
                else DestroyImmediate(row);
            }
            this.rows.Clear();
        }

        // The empty part of the button is a pale version of the accent, so the dark label reads on both halves.
        private void ApplyAccent()
        {
            this.primaryFill.GetComponent<Image>().color = this.accent;
            this.primaryButton.targetGraphic.color = Color.Lerp(this.accent, Color.white, 0.6f);
        }

        private Vector3 SpotInFront()
        {
            var h = this.Head;
            if (h == null)
            {
                return this.transform.position;
            }

            // Ignore looking up or down so the box stays upright at head height.
            var flat = Vector3.ProjectOnPlane(h.forward, Vector3.up).normalized;
            return h.position + flat * this.distance;
        }
    }

    // What a dialog says and does. Leave out whatever you don't need: no subtitle, rows or caption just hides that part.
    public class DialogContent
    {
        public string Title;
        public string Subtitle;

        // The lines in the middle.
        public List<DialogRow> Rows = new();

        // Small text just above the buttons, for the last thing they should know before choosing.
        public string Caption;

        public string PrimaryLabel = "OK";
        public string SecondaryLabel = "Cancel";

        // Null keeps the prefab's own icons (a check and a cross).
        public Sprite PrimaryIcon;
        public Sprite SecondaryIcon;

        // Seconds before the box answers for them, with the primary button draining as a countdown. 0 means it waits forever.
        public float TimeoutSeconds;

        // For toggles and settings: keep the box open after the primary button, so it can show the new state.
        public bool StayOpenOnPrimary;

        public Action OnPrimary;
        public Action OnSecondary;

        // What happens when the countdown runs out. Falls back to OnSecondary, so running out of time is a "no".
        public Action OnTimeout;
    }

    // One line in the middle of a dialog: a round icon and some text.
    public class DialogRow
    {
        public Sprite Icon;
        public string Text;

        public DialogRow(Sprite icon, string text)
        {
            this.Icon = icon;
            this.Text = text;
        }
    }
}
