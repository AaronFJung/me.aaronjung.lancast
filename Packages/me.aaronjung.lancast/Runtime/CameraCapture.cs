using System;
using Unity.WebRTC;
using UnityEngine;
using UnityEngine.Rendering;

namespace AaronJung.LanCast
{
    public class CameraCapture : IDisposable
    {
        private readonly RenderTexture renderedTexture;

        private static readonly Type UrpData = Type.GetType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime");
        private static readonly System.Reflection.PropertyInfo UrpShadows = UrpData?.GetProperty("renderShadows");

        private Camera camera;
        private bool? urpShadows;

        public VideoStreamTrack Track { get; }

        public CameraCapture(StreamQuality quality)
        {
            // Anti aliasing is off by default, it makes each stream render cost more on a Quest GPU.
            this.renderedTexture = new RenderTexture(quality.Width, quality.Height, depth: 24, format: WebRTC.GetSupportedRenderTextureFormat(SystemInfo.graphicsDeviceType));
            this.renderedTexture.antiAliasing = quality.Samples;
            this.renderedTexture.Create();

            this.Track = new VideoStreamTrack(this.renderedTexture);
        }

        /// <summary>
        /// Point it at a camera. Null is fine, then the last frame just stays.
        /// </summary>
        public void Bind(Camera camera)
        {
            if (camera == this.camera)
            {
                return;
            }

            this.Unbind();

            this.camera = camera;
            this.urpShadows = null;

            if (camera == null)
            {
                return;
            }

            // Never the XR main camera, targetTexture takes it away from the headset.
            camera.targetTexture = this.renderedTexture;

            // In VR a camera is drawn for the headset's eyes by default, with their viewport and shape, which squeezes the picture into
            // part of this texture. None makes it an ordinary camera that fills the whole texture.
            camera.stereoTargetEye = StereoTargetEyeMask.None;

            // We render it ourselves at the stream's FPS instead of Unity rendering it every frame.
            camera.enabled = false;
        }

        public void Unbind()
        {
            // The scene may have destroyed it, or a newer capture may already be using it.
            if (this.camera != null && this.camera.targetTexture == this.renderedTexture)
            {
                this.camera.targetTexture = null;
            }

            this.camera = null;
        }

        /// <summary>
        /// False if there was nothing to render (no camera, or the scene took it with it).
        /// </summary>
        public bool Render(bool shadows)
        {
            if (this.camera == null)
            {
                return false;
            }

            if (GraphicsSettings.currentRenderPipeline != null)
            {
                this.SetUrpShadows(shadows);
                this.camera.Render();
            }
            else
            {
                // The built in pipeline has no per camera switch. The render is immediate, so this only affects the stream camera.
                var before = QualitySettings.shadows;
                if (!shadows) QualitySettings.shadows = ShadowQuality.Disable;

                this.camera.Render();

                QualitySettings.shadows = before;
            }

            return true;
        }

        // URP keeps this on a component it adds to the camera. Reached by name, so the package doesn't depend on URP,
        // and a project on another pipeline just skips it. Only changes it when it differs, it's a reflection call.
        private void SetUrpShadows(bool shadows)
        {
            if (this.urpShadows == shadows || UrpShadows == null)
            {
                return;
            }

            var data = this.camera.GetComponent(UrpData);
            if (data == null)
            {
                data = this.camera.gameObject.AddComponent(UrpData);
            }

            UrpShadows.SetValue(data, shadows);
            this.urpShadows = shadows;
        }

        public void Dispose()
        {
            this.Track?.Dispose();

            this.Unbind();

            if (this.renderedTexture != null)
            {
                this.renderedTexture.Release();
                UnityEngine.Object.Destroy(this.renderedTexture);
            }
        }
    }
}
