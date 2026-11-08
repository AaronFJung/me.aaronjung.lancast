using System.Collections.Generic;
using UnityEngine;

namespace AaronJung.LanCast
{
    [AddComponentMenu("LAN Cast/LAN Cast Streamer")]
    public class LanCastStreamer : MonoBehaviour
    {
        // Each is its own video in the viewer's page, up to Max Cameras in the LAN Cast settings. At most one is the VR headset.
        public List<StreamCamera> Cameras = new() { new StreamCamera { Headset = true } };

        // Optional. One asset shared by every scene's streamer, so the quality is set in one place. Empty uses Quality below.
        public LanCastQuality QualityAsset;

        public StreamQuality Quality = new();

        private static bool autoEnableDone;

        // Whether this streamer handed its cameras to LanCast.
        private bool bound;
        private Transform head;
        private Camera madeCamera;

        // Opens the Casting panel, or closes it if it's open. For a UnityEvent, like a button in your own menu.
        public void RequestPanel()
        {
            LanCast.RequestPanel();
        }

        private void OnEnable()
        {
            var cameras = new List<Camera>();
            var headsetUsed = false;

            foreach (var entry in this.Cameras)
            {
                if (!entry.Headset)
                {
                    if (entry.Camera != null) cameras.Add(entry.Camera);
                    continue;
                }

                // The inspector allows only one, but code could set more.
                if (headsetUsed)
                {
                    Debug.LogWarning("LanCastStreamer has more than one VR headset camera, only the first is used.", this);
                    continue;
                }
                headsetUsed = true;

                var headset = this.HeadsetStreamCamera();
                if (headset != null) cameras.Add(headset);
                else Debug.LogError("LanCastStreamer found no VR headset camera. Tag the XR rig's camera MainCamera.", this);
            }

            if (cameras.Count == 0)
            {
                Debug.LogError("LanCastStreamer has no cameras to stream.", this);
                return;
            }

            var max = LanCastSettings.Current.MaxCameras;
            if (cameras.Count > max)
            {
                Debug.LogWarning($"LAN Cast streams at most {max} cameras (Edit, Project Settings, LAN Cast), the rest are ignored.", this);
            }

            // LAN Cast renders them itself, and only while someone is watching. Left on, Unity would render each of them
            // every frame even with casting off.
            foreach (var camera in cameras)
            {
                camera.enabled = false;
            }

            this.bound = true;
            LanCast.Bind(this, cameras, this.QualityAsset != null ? this.QualityAsset.Quality : this.Quality);
        }

        // A second camera riding on the headset camera. Never the headset camera itself, streaming takes a camera away from the headset.
        // Made once and kept, so disabling and enabling the streamer doesn't pile up cameras.
        private Camera HeadsetStreamCamera()
        {
            if (this.madeCamera != null)
            {
                return this.madeCamera;
            }

            var head = Camera.main;
            if (head == null)
            {
                return null;
            }

            // Not a child of the headset camera, a child would copy every shake. It follows from LateUpdate instead, a little behind.
            var cameraObject = new GameObject("LanCast Stream Camera");
            cameraObject.transform.SetPositionAndRotation(head.transform.position, head.transform.rotation);
            this.head = head.transform;

            var streamCamera = cameraObject.AddComponent<Camera>();
            streamCamera.enabled = false;
            streamCamera.clearFlags = head.clearFlags;
            streamCamera.backgroundColor = head.backgroundColor;
            streamCamera.nearClipPlane = head.nearClipPlane;
            streamCamera.farClipPlane = head.farClipPlane;
            streamCamera.cullingMask = head.cullingMask;

            this.madeCamera = streamCamera;
            return streamCamera;
        }

        // The stream camera follows the headset with a short delay, so viewers see a calmer picture than the wearer does.
        // Runs before LanCastRunner renders it (the runner is set to run later).
        private void LateUpdate()
        {
            if (this.madeCamera == null || this.head == null)
            {
                return;
            }

            var seconds = LanCastSettings.Current.HeadsetSmoothing;
            var catchUp = seconds <= 0f ? 1f : 1f - Mathf.Exp(-Time.unscaledDeltaTime / seconds);

            var stream = this.madeCamera.transform;

            // A teleport or a move of the rig shouldn't be a long glide, so a big jump is followed straight away.
            if ((stream.position - this.head.position).sqrMagnitude > 1f)
            {
                catchUp = 1f;
            }

            stream.SetPositionAndRotation(
                Vector3.Lerp(stream.position, this.head.position, catchUp),
                Quaternion.Slerp(stream.rotation, this.head.rotation, catchUp));
        }

        private void Start()
        {
            // Only the first streamer of the run decides. After that, someone turning it off in the panel stays off.
            if (autoEnableDone)
            {
                return;
            }
            autoEnableDone = true;

            if (LanCastSettings.Current.CastOnAppStart)
            {
                LanCast.Enable();
            }
        }

        // For projects with domain reload turned off, statics would otherwise survive into the next play.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            autoEnableDone = false;
        }

        private void OnDisable()
        {
            // Only lets go of its cameras. The viewers stay connected and see "switching" until the next scene's streamer binds its own.
            if (this.bound)
            {
                this.bound = false;
                LanCast.Unbind(this);
            }
        }
    }
}
