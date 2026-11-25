using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace AaronJung.LanCast.Editor
{
    // Camera 1 to 4, each either the VR headset or a camera. Picking VR headset on one turns the others into cameras,
    // so there's never more than one. Everything else is laid out flat, no foldouts.
    [CustomEditor(typeof(LanCastStreamer))]
    internal class LanCastStreamerEditor : UnityEditor.Editor
    {
        private static readonly string[] Types = { "VR Headset", "Camera" };

        public override void OnInspectorGUI()
        {
            this.serializedObject.Update();

            EditorGUILayout.LabelField("Cameras", EditorStyles.boldLabel);

            var cameras = this.serializedObject.FindProperty(nameof(LanCastStreamer.Cameras));

            // Adding and removing wait until everything is drawn. Changing the row count mid draw breaks Unity's layout.
            var remove = -1;
            var add = false;

            for (var i = 0; i < cameras.arraySize; i++)
            {
                var headset = cameras.GetArrayElementAtIndex(i).FindPropertyRelative(nameof(StreamCamera.Headset));
                var camera = cameras.GetArrayElementAtIndex(i).FindPropertyRelative(nameof(StreamCamera.Camera));

                using (new EditorGUILayout.HorizontalScope())
                {
                    //EditorGUILayout.PrefixLabel($"Camera {i + 1}");

                    // As wide as "VR headset" needs, whatever the editor's font size.
                    var typeWidth = EditorStyles.popup.CalcSize(new GUIContent(Types[0])).x + 6;
                    var type = EditorGUILayout.Popup(headset.boolValue ? 0 : 1, Types, GUILayout.Width(typeWidth));
                    if (type == 0 && !headset.boolValue)
                    {
                        for (var j = 0; j < cameras.arraySize; j++)
                        {
                            cameras.GetArrayElementAtIndex(j).FindPropertyRelative(nameof(StreamCamera.Headset)).boolValue = false;
                        }
                    }
                    headset.boolValue = type == 0;

                    if (headset.boolValue)
                    {
                        // Only as wide as its text, so the "-" button stays in line with the other rows.
                        GUILayout.Label(Camera.main != null ? Camera.main.name : "No camera tagged MainCamera");
                        GUILayout.FlexibleSpace();
                    }
                    else
                    {
                        EditorGUILayout.PropertyField(camera, GUIContent.none);
                    }

                    if (GUILayout.Button("-", GUILayout.Width(22)))
                    {
                        remove = i;
                    }
                }
            }

            using (new EditorGUI.DisabledScope(cameras.arraySize >= LanCastSettings.Current.MaxCameras))
            {
                add = GUILayout.Button("Add Camera");
            }

            if (cameras.arraySize == 0)
            {
                EditorGUILayout.HelpBox("You must add at least one camera!", MessageType.Error);
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Quality", EditorStyles.boldLabel);

            var asset = this.serializedObject.FindProperty(nameof(LanCastStreamer.QualityAsset));
            var save = false;

            // Always draw the Quality Asset picker so the user can assign or clear it
            if (asset != null)
            {
                EditorGUILayout.PropertyField(asset, new GUIContent("Quality Asset"));
            }

            // If no asset is assigned, show the usual quality configuration on the component itself
            if (asset == null || asset.objectReferenceValue == null)
            {
                DrawQuality(this.serializedObject);
                //save = GUILayout.Button("Save as quality asset");
            }

            //if (asset.objectReferenceValue != null)
            //{
            //    // The asset's own values, edited right here. Every scene that uses the asset gets the change.
            //    //EditorGUILayout.HelpBox("These values are in the asset, so every scene that uses it shares them.", MessageType.None);

            //    var quality = new SerializedObject(asset.objectReferenceValue);
            //    quality.Update();
            //    DrawQuality(quality);
            //    quality.ApplyModifiedProperties();
            //}
            //else
            //{
            //    DrawQuality(this.serializedObject);
            //    save = GUILayout.Button("Save as quality asset");
            //}

            //EditorGUILayout.Space();
            //if (GUILayout.Button("Open LAN Cast settings"))
            //{
            //    SettingsService.OpenProjectSettings("Project/LAN Cast");
            //}

            if (remove >= 0)
            {
                cameras.DeleteArrayElementAtIndex(remove);
            }

            if (add)
            {
                cameras.arraySize++;
                var added = cameras.GetArrayElementAtIndex(cameras.arraySize - 1);
                added.FindPropertyRelative(nameof(StreamCamera.Headset)).boolValue = false;
                added.FindPropertyRelative(nameof(StreamCamera.Camera)).objectReferenceValue = null;
            }

            if (save)
            {
                this.SaveQualityAsset();
                this.serializedObject.ApplyModifiedProperties();
                GUIUtility.ExitGUI();
            }

            this.serializedObject.ApplyModifiedProperties();
        }

        private void Field(string path)
        {
            EditorGUILayout.PropertyField(this.serializedObject.FindProperty(path), true);
        }

        // The same four fields whether they live on the streamer or in a quality asset.
        private static void DrawQuality(SerializedObject owner)
        {
            // One click sets everything below. Roughly: Light is cheap, Balanced suits most, Smooth moves better, High is sharp.
            //using (new EditorGUILayout.HorizontalScope())
            //{
            //    foreach (var preset in Presets)
            //    {
            //        if (GUILayout.Button(preset.Name))
            //        {
            //            owner.FindProperty("Quality.Width").intValue = preset.Width;
            //            owner.FindProperty("Quality.Height").intValue = preset.Height;
            //            owner.FindProperty("Quality.FPS").intValue = preset.Fps;
            //            owner.FindProperty("Quality.MaxBitrateKbps").intValue = preset.Kbps;
            //            owner.FindProperty("Quality.AntiAliasing").enumValueIndex = (int)AntiAliasing.None;
            //            owner.FindProperty("Quality.Shadows").boolValue = false;
            //        }
            //    }
            //}

            foreach (var name in new[] { "Width", "Height", "FPS", "MaxBitrateKbps", "AntiAliasing", "Shadows" })
            {
                EditorGUILayout.PropertyField(owner.FindProperty("Quality." + name), true);
            }
        }

        private static readonly (string Name, int Width, int Height, int Fps, int Kbps)[] Presets =
        {
            ("Light", 960, 540, 24, 1500),
            ("Balanced", 1280, 720, 24, 3500),
            ("Smooth", 1280, 720, 36, 5000),
            ("High", 1920, 1080, 24, 7000),
        };

        // Puts the streamer's own values in a new asset and uses it. Done after everything is drawn, a dialog mid draw breaks the layout.
        private void SaveQualityAsset()
        {
            var path = EditorUtility.SaveFilePanelInProject("Save stream quality", "StreamQuality", "asset", "Where to save the quality settings.");
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            var created = ScriptableObject.CreateInstance<LanCastQuality>();
            created.Quality = ((LanCastStreamer)this.target).Quality.Clone();
            AssetDatabase.CreateAsset(created, path);

            this.serializedObject.FindProperty(nameof(LanCastStreamer.QualityAsset)).objectReferenceValue = created;
        }
    }

    // One control in a menu's list. Drawn like the default, except only the fields of its kind show,
    // and Scene only for Load Scene, the one action that uses it.
    [CustomPropertyDrawer(typeof(LanCastControl))]
    internal class LanCastControlDrawer : PropertyDrawer
    {
        private static IEnumerable<SerializedProperty> Fields(SerializedProperty control)
        {
            var kind = (ControlKind)control.FindPropertyRelative(nameof(LanCastControl.Kind)).enumValueIndex;
            var loadScene = control.FindPropertyRelative(nameof(LanCastControl.Action)).enumValueIndex == (int)ControlAction.LoadScene;

            var names = kind switch
            {
                ControlKind.Select => new[] { nameof(LanCastControl.Label), nameof(LanCastControl.Kind), nameof(LanCastControl.Style), nameof(LanCastControl.Options), nameof(LanCastControl.OnSelected) },
                ControlKind.Toggle => new[] { nameof(LanCastControl.Label), nameof(LanCastControl.Kind), nameof(LanCastControl.On), nameof(LanCastControl.OnToggled) },
                ControlKind.Submenu => new[] { nameof(LanCastControl.Label), nameof(LanCastControl.Kind), nameof(LanCastControl.Menu) },
                _ => new[] { nameof(LanCastControl.Label), nameof(LanCastControl.Kind), nameof(LanCastControl.Icon), nameof(LanCastControl.Action), nameof(LanCastControl.Scene), nameof(LanCastControl.OnPressed) },
            };

            foreach (var name in names)
            {
                if (name != nameof(LanCastControl.Scene) || loadScene)
                {
                    yield return control.FindPropertyRelative(name);
                }
            }
        }

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            var height = EditorGUIUtility.singleLineHeight;

            if (property.isExpanded)
            {
                foreach (var field in Fields(property))
                {
                    height += EditorGUI.GetPropertyHeight(field, true) + EditorGUIUtility.standardVerticalSpacing;
                }
            }

            return height;
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            // The button's own name, like the default list does, instead of "Element 0".
            var title = property.FindPropertyRelative(nameof(LanCastControl.Label)).stringValue;
            var line = new Rect(position.x, position.y, position.width, EditorGUIUtility.singleLineHeight);
            property.isExpanded = EditorGUI.Foldout(line, property.isExpanded, string.IsNullOrEmpty(title) ? label.text : title, true);

            if (!property.isExpanded)
            {
                return;
            }

            EditorGUI.indentLevel++;
            foreach (var field in Fields(property))
            {
                line.y += line.height + EditorGUIUtility.standardVerticalSpacing;
                line.height = EditorGUI.GetPropertyHeight(field, true);
                EditorGUI.PropertyField(line, field, true);
            }
            EditorGUI.indentLevel--;
        }
    }

    // Edit, Project Settings, LAN Cast. Creates the settings asset the first time it's opened.
    internal static class LanCastSettingsProvider
    {
        private const string AssetPath = "Assets/Resources/LanCastSettings.asset";

        [SettingsProvider]
        private static SettingsProvider Create()
        {
            UnityEditor.Editor editor = null;

            return new SettingsProvider("Project/LAN Cast", SettingsScope.Project)
            {
                label = "LAN Cast",
                keywords = new[] { "cast", "stream", "quest", "pairing", "port" },
                guiHandler = _ =>
                {
                    var settings = Load();

                    if (editor == null || editor.target != settings)
                    {
                        Object.DestroyImmediate(editor);
                        editor = UnityEditor.Editor.CreateEditor(settings);
                    }

                    editor.OnInspectorGUI();
                },
                deactivateHandler = () => Object.DestroyImmediate(editor),
            };
        }

        private static LanCastSettings Load()
        {
            var settings = AssetDatabase.LoadAssetAtPath<LanCastSettings>(AssetPath);

            if (settings == null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AssetPath));
                settings = ScriptableObject.CreateInstance<LanCastSettings>();
                AssetDatabase.CreateAsset(settings, AssetPath);
                AssetDatabase.SaveAssets();
            }

            return settings;
        }
    }

    internal static class LanCastCreateMenu
    {
        [MenuItem("GameObject/LAN Cast/LAN Cast", false, 10)]
        private static void CreateStreamer(MenuCommand command)
        {
            var gameObject = new GameObject("LanCast", typeof(LanCastStreamer));
            GameObjectUtility.SetParentAndAlign(gameObject, command.context as GameObject);
            Undo.RegisterCreatedObjectUndo(gameObject, "Create LAN Cast Streamer");
            Selection.activeObject = gameObject;
        }
    }

    // LanCast's threads would otherwise outlive a play session in the editor and keep the port, so the next play says "address already in use".
    [InitializeOnLoad]
    internal static class LanCastEditorCleanup
    {
        static LanCastEditorCleanup()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingPlayMode)
                {
                    LanCast.Shutdown();
                }
            };

            // A script recompile throws the domain away but not the listener thread.
            AssemblyReloadEvents.beforeAssemblyReload += LanCast.Shutdown;
        }
    }
}
