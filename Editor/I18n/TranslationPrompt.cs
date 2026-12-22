using System;
using System.IO;
using System.Text;

namespace PromptUGUI.Editor.I18n
{
    /// <summary>
    /// Where the translation system prompt comes from: the text file named by
    /// <see cref="TranslationProvider.systemPromptFile"/>, or the text stored in the
    /// settings asset when no file is named. The file exists for version control — in the
    /// asset the prompt is one escaped YAML string, which no diff can show line by line.
    /// </summary>
    internal static class TranslationPrompt
    {
        public const string DefaultDirectory = "ProjectSettings";
        public const string DefaultFileName = "PromptUGUI.TranslationPrompt";

        /// <summary>
        /// Reads the prompt to send. A named file that is missing or blank is an error, not a
        /// fall-back to the inline text: that text is whatever was there before the file, and a
        /// run with it would look fine and fill the .po with the wrong wording.
        /// </summary>
        public static bool TryResolve(
            TranslationProvider provider, out string prompt, out string error)
        {
            prompt = null;
            error = null;
            var path = provider.systemPromptFile;
            if (string.IsNullOrWhiteSpace(path))
            {
                prompt = provider.systemPrompt;
                return true;
            }
            string text;
            try
            {
                text = Read(path);
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or ArgumentException
                    or NotSupportedException)
            {
                error = $"Can't read the system prompt file '{path}': {ex.Message}";
                return false;
            }
            if (text.Length == 0)
            {
                error = $"The system prompt file '{path}' is empty.";
                return false;
            }
            prompt = text;
            return true;
        }

        /// <summary>
        /// Writes the inline prompt to <paramref name="path"/> and reads it from there from
        /// now on. The inline copy is cleared, so the project holds the prompt once.
        /// </summary>
        public static void MoveToFile(TranslationProvider provider, string path)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(
                path, Normalize(provider.systemPrompt) + "\n", new UTF8Encoding(false));
            provider.systemPromptFile = path;
            provider.systemPrompt = "";
        }

        /// <summary>
        /// Points the provider at another file, or back at the inline text when
        /// <paramref name="path"/> is blank. Going back after <see cref="MoveToFile"/> would
        /// leave an empty prompt, so then the file's text is copied inline; the file stays.
        /// </summary>
        public static void SetFile(TranslationProvider provider, string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                if (string.IsNullOrWhiteSpace(provider.systemPrompt)
                    && TryResolve(provider, out var text, out _))
                {
                    provider.systemPrompt = text;
                }
                path = "";
            }
            provider.systemPromptFile = path;
        }

        /// <summary>
        /// <paramref name="path"/> relative to the project folder, '/'-separated — the only
        /// form that means the same on a teammate's machine. Null when it is outside.
        /// </summary>
        public static string ToProjectPath(string path)
        {
            var root = Path.GetFullPath(".").Replace('\\', '/').TrimEnd('/') + "/";
            var full = Path.GetFullPath(path.Trim().Replace('\\', '/')).Replace('\\', '/');
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? full.Substring(root.Length)
                : null;
        }

        private static string Read(string path) => Normalize(File.ReadAllText(path));

        // The model gets the same bytes whatever line endings git checked the file out with.
        private static string Normalize(string text) =>
            (text ?? "").Replace("\r\n", "\n").TrimEnd();
    }
}
