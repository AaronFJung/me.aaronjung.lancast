using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine.Rendering;

namespace AaronJung.LanCast.Editor
{
    // Each of these cost real debugging time, so an Android build fails with the reason instead of "no video".
    internal class LanCastBuildValidator : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.Android)
            {
                return;
            }

            var problems = FindProblems();

            if (problems.Count > 0)
            {
                throw new BuildFailedException("LAN Cast can't build for Android yet:\n - " + string.Join("\n - ", problems));
            }
        }

        // Separate from OnPreprocessBuild so it can be run without a build.
        internal static List<string> FindProblems()
        {
            var problems = new List<string>();

            CheckGraphicsApi(problems);
            CheckArchitecture(problems);
            CheckInternetAccess(problems);
            CheckOpenXrInternet(problems);

            return problems;
        }

        // Unity.WebRTC logs "VulkanTexture2D::Init failed" and "Copy buffer is failed" every frame on Vulkan and never encodes a frame.
        // The bug is fixed upstream (com.unity.webrtc PR 1092) in 3.0.0 final. We depend on 3.0.0 pre.8, which came out before the fix.
        private static void CheckGraphicsApi(List<string> problems)
        {
            if (PlayerSettings.GetUseDefaultGraphicsAPIs(BuildTarget.Android))
            {
                problems.Add("Graphics API: Auto Graphics API for Android is on, and its list includes Vulkan. Turn it off in Player Settings, Other Settings and use only OpenGLES3 (Vulkan gives no video).");
                return;
            }

            var apis = PlayerSettings.GetGraphicsAPIs(BuildTarget.Android);

            if (apis.Contains(GraphicsDeviceType.Vulkan))
            {
                problems.Add("Graphics API: Vulkan is in the Android list. Remove it and use only OpenGLES3 (Vulkan gives no video).");
            }

            if (!apis.Contains(GraphicsDeviceType.OpenGLES3))
            {
                problems.Add("Graphics API: OpenGLES3 is missing from the Android list. Add it.");
            }
        }

        // "Auto" only adds INTERNET when Unity spots networking code, and it won't spot an HttpListener.
        // Unity.WebRTC only ships libwebrtc for 64 bit ARM, and only IL2CPP builds 64 bit. Without both the headset can't load it,
        // WebRTC never starts, and LAN Cast fails on the first stream texture.
        private static void CheckArchitecture(List<string> problems)
        {
            if (PlayerSettings.GetScriptingBackend(BuildTargetGroup.Android) != ScriptingImplementation.IL2CPP)
            {
                problems.Add("Scripting Backend: set it to IL2CPP in Player Settings, Other Settings. Unity WebRTC doesn't run on Mono.");
            }

            if ((PlayerSettings.Android.targetArchitectures & AndroidArchitecture.ARM64) == 0)
            {
                problems.Add("Target Architectures: tick ARM64 in Player Settings, Other Settings. Unity WebRTC only ships a 64 bit ARM library.");
            }
        }

        private static void CheckInternetAccess(List<string> problems)
        {
            if (!PlayerSettings.Android.forceInternetPermission)
            {
                problems.Add("Internet Access: set it to Require in Player Settings, Other Settings. The headset is the web server, without INTERNET nobody can connect.");
            }
        }

        // The OpenXR Meta Quest Support feature can strip INTERNET at build time. OpenXR is optional, so this is read without a reference to it.
        private static void CheckOpenXrInternet(List<string> problems)
        {
            // The features are sub assets inside the OpenXR settings file, so look through everything in the file.
            var features = AssetDatabase.FindAssets("t:MetaQuestFeature")
                .SelectMany(guid => AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GUIDToAssetPath(guid)))
                .Where(asset => asset != null && asset.GetType().Name == "MetaQuestFeature");

            foreach (var feature in features)
            {

                // Only counts if the feature is switched on.
                var enabled = feature.GetType().GetProperty("enabled")?.GetValue(feature) as bool? ?? false;
                if (!enabled) continue;

                var forceRemove = new SerializedObject(feature).FindProperty("forceRemoveInternetPermission");
                if (forceRemove != null && forceRemove.boolValue)
                {
                    problems.Add("OpenXR: \"Force Remove Internet Permission\" is on in the Meta Quest Support feature (Project Settings, XR Plug-in Management, OpenXR, Android). Turn it off.");
                    return;
                }
            }
        }
    }
}
