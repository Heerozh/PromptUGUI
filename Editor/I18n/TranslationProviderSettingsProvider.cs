using System.IO;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace PromptUGUI.Editor.I18n
{
    internal static class TranslationProviderSettingsProvider
    {
        private const string ProviderPath = "ProjectSettings/PromptUGUI.asset";
        private const string AuthPath = "UserSettings/PromptUGUI/Auth.asset";

        internal static TranslationProvider GetOrCreateProvider()
        {
            var loaded = InternalEditorUtility.LoadSerializedFileAndForget(ProviderPath);
            if (loaded != null && loaded.Length > 0 && loaded[0] is TranslationProvider tp) return tp;
            var fresh = ScriptableObject.CreateInstance<TranslationProvider>();
            Save(fresh, ProviderPath);
            return fresh;
        }

        internal static TranslationAuth GetOrCreateAuth()
        {
            var loaded = InternalEditorUtility.LoadSerializedFileAndForget(AuthPath);
            if (loaded != null && loaded.Length > 0 && loaded[0] is TranslationAuth a) return a;
            var fresh = ScriptableObject.CreateInstance<TranslationAuth>();
            Save(fresh, AuthPath);
            return fresh;
        }

        internal static void Save(Object obj, string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            InternalEditorUtility.SaveToSerializedFileAndForget(new[] { obj }, path, allowTextSerialization: true);
        }

        [SettingsProvider]
        public static SettingsProvider Create() => new("Project/PromptUGUI/Translation", SettingsScope.Project)
        {
            label = "Translation",
            guiHandler = _ =>
            {
                var tp = GetOrCreateProvider();
                var auth = GetOrCreateAuth();
                EditorGUI.BeginChangeCheck();
                // Delayed: normalizing on every keystroke would append the suffix mid-typing.
                tp.endpoint = TranslationClient.NormalizeEndpoint(
                    EditorGUILayout.DelayedTextField("Endpoint", tp.endpoint));
                tp.model = EditorGUILayout.TextField("Model", tp.model);
                var moveToFile = DrawSystemPrompt(tp);
                EditorGUILayout.Space();
                auth.apiKey = EditorGUILayout.PasswordField("API Key (UserSettings)", auth.apiKey);
                if (EditorGUI.EndChangeCheck())
                {
                    Save(tp, ProviderPath);
                    Save(auth, AuthPath);
                }
                if (moveToFile)
                {
                    MovePromptToFile(tp);
                    // The save panel ran its own event loop; this layout pass is stale.
                    GUIUtility.ExitGUI();
                }
            },
            keywords = new System.Collections.Generic.HashSet<string> {
                "PromptUGUI", "Translation", "OpenAI", "i18n", "System Prompt",
            },
        };

        private static readonly GUIContent PromptFileLabel = new("System Prompt File",
            "Text file (e.g. .md) the system prompt is read from, relative to the project folder. " +
            "Empty = use the text stored in " + ProviderPath + ".");

        /// <summary>Returns true when "Move to File..." was clicked.</summary>
        private static bool DrawSystemPrompt(TranslationProvider tp)
        {
            var moveToFile = false;
            string typed;
            using (new EditorGUILayout.HorizontalScope())
            {
                // Delayed: half a path is a missing file.
                typed = EditorGUILayout.DelayedTextField(PromptFileLabel, tp.systemPromptFile);
                if (string.IsNullOrEmpty(tp.systemPromptFile))
                {
                    moveToFile = GUILayout.Button("Move to File...", GUILayout.Width(110));
                }
                else
                {
                    using (new EditorGUI.DisabledScope(!File.Exists(tp.systemPromptFile)))
                    {
                        if (GUILayout.Button("Open", GUILayout.Width(110)))
                            EditorUtility.OpenWithDefaultApp(tp.systemPromptFile);
                    }
                }
            }

            if (string.IsNullOrEmpty(tp.systemPromptFile))
            {
                EditorGUILayout.LabelField("System Prompt");
                tp.systemPrompt = EditorGUILayout.TextArea(tp.systemPrompt, GUILayout.Height(140));
            }
            else if (TranslationPrompt.TryResolve(tp, out var prompt, out var error))
            {
                EditorGUILayout.LabelField("System Prompt (read-only, edit the file)");
                using (new EditorGUI.DisabledScope(true))
                    EditorGUILayout.TextArea(prompt, GUILayout.MinHeight(140));
            }
            else
            {
                EditorGUILayout.HelpBox(error, MessageType.Error);
            }

            // Last: another source draws other controls, and this event is laid out for the old one.
            if (typed != tp.systemPromptFile) SetPromptFile(tp, typed);
            return moveToFile;
        }

        private static void SetPromptFile(TranslationProvider tp, string typed)
        {
            if (string.IsNullOrWhiteSpace(typed))
            {
                TranslationPrompt.SetFile(tp, "");
                return;
            }
            var path = TranslationPrompt.ToProjectPath(typed);
            if (path == null) WarnOutsideProject(typed);
            else TranslationPrompt.SetFile(tp, path);
        }

        private static void MovePromptToFile(TranslationProvider tp)
        {
            var picked = EditorUtility.SaveFilePanel(
                "Move System Prompt to File",
                Path.GetFullPath(TranslationPrompt.DefaultDirectory),
                TranslationPrompt.DefaultFileName, "md");
            if (string.IsNullOrEmpty(picked)) return;
            var path = TranslationPrompt.ToProjectPath(picked);
            if (path == null)
            {
                WarnOutsideProject(picked);
                return;
            }
            TranslationPrompt.MoveToFile(tp, path);
            Save(tp, ProviderPath);
            // Drop the text area's edit buffer, or it is drawn over the preview.
            GUIUtility.keyboardControl = 0;
            if (path.StartsWith("Assets/")) AssetDatabase.Refresh();
        }

        private static void WarnOutsideProject(string path) => Debug.LogWarning(
            $"[PromptUGUI] The system prompt file must be inside the project folder: {path}");
    }
}
