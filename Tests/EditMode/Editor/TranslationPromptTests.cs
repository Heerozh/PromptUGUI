using System.IO;
using System.Text;
using NUnit.Framework;
using PromptUGUI.Editor.I18n;
using UnityEngine;

namespace PromptUGUI.Tests.Editor
{
    public class TranslationPromptTests
    {
        private const string Dir = "Temp/PromptUGUITranslationPromptTests";
        private const string PromptPath = Dir + "/prompt.md";

        private TranslationProvider _provider;

        [SetUp]
        public void SetUp()
        {
            if (Directory.Exists(Dir)) Directory.Delete(Dir, recursive: true);
            Directory.CreateDirectory(Dir);
            _provider = ScriptableObject.CreateInstance<TranslationProvider>();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_provider);
            if (Directory.Exists(Dir)) Directory.Delete(Dir, recursive: true);
        }

        [Test]
        public void Resolve_NoFile_UsesInlineText()
        {
            _provider.systemPrompt = "inline";
            Assert.IsTrue(TranslationPrompt.TryResolve(_provider, out var prompt, out var error));
            Assert.AreEqual("inline", prompt);
            Assert.IsNull(error);
        }

        [Test]
        public void Resolve_File_WinsOverInlineText()
        {
            _provider.systemPrompt = "inline";
            _provider.systemPromptFile = PromptPath;
            File.WriteAllText(PromptPath, "from file {{targetLocale}}");
            Assert.IsTrue(TranslationPrompt.TryResolve(_provider, out var prompt, out _));
            Assert.AreEqual("from file {{targetLocale}}", prompt);
        }

        [Test]
        public void Resolve_File_SameTextWhateverTheCheckoutLineEndings()
        {
            _provider.systemPromptFile = PromptPath;
            File.WriteAllText(PromptPath, "a\r\nb\r\n", new UTF8Encoding(true));
            Assert.IsTrue(TranslationPrompt.TryResolve(_provider, out var prompt, out _));
            Assert.AreEqual("a\nb", prompt);
        }

        [Test]
        public void Resolve_MissingFile_FailsInsteadOfUsingInlineText()
        {
            _provider.systemPrompt = "inline";
            _provider.systemPromptFile = PromptPath;
            Assert.IsFalse(TranslationPrompt.TryResolve(_provider, out var prompt, out var error));
            Assert.IsNull(prompt);
            StringAssert.Contains(PromptPath, error);
        }

        [Test]
        public void Resolve_BlankFile_Fails()
        {
            _provider.systemPromptFile = PromptPath;
            File.WriteAllText(PromptPath, " \n\n");
            Assert.IsFalse(TranslationPrompt.TryResolve(_provider, out _, out var error));
            StringAssert.Contains(PromptPath, error);
        }

        [Test]
        public void MoveToFile_WritesLfUtf8_AndLeavesOneCopy()
        {
            _provider.systemPrompt = "翻译成 {{targetLocale}}\r\nrule";
            var path = Dir + "/sub/prompt.md";
            TranslationPrompt.MoveToFile(_provider, path);

            Assert.AreEqual(path, _provider.systemPromptFile);
            Assert.AreEqual("", _provider.systemPrompt);
            CollectionAssert.AreEqual(
                new UTF8Encoding(false).GetBytes("翻译成 {{targetLocale}}\nrule\n"),
                File.ReadAllBytes(path));
            Assert.IsTrue(TranslationPrompt.TryResolve(_provider, out var prompt, out _));
            Assert.AreEqual("翻译成 {{targetLocale}}\nrule", prompt);
        }

        [Test]
        public void SetFile_ClearedAfterMove_BringsTheFileTextBackInline()
        {
            _provider.systemPrompt = "a";
            TranslationPrompt.MoveToFile(_provider, PromptPath);
            File.WriteAllText(PromptPath, "edited\n");

            TranslationPrompt.SetFile(_provider, "");

            Assert.AreEqual("", _provider.systemPromptFile);
            Assert.AreEqual("edited", _provider.systemPrompt);
            Assert.IsTrue(File.Exists(PromptPath));
        }

        [Test]
        public void SetFile_Cleared_KeepsInlineTextThatIsStillThere()
        {
            _provider.systemPrompt = "inline";
            File.WriteAllText(PromptPath, "from file\n");
            TranslationPrompt.SetFile(_provider, PromptPath);
            TranslationPrompt.SetFile(_provider, " ");
            Assert.AreEqual("", _provider.systemPromptFile);
            Assert.AreEqual("inline", _provider.systemPrompt);
        }

        [Test]
        public void ToProjectPath_InsideProject_IsRelativeWithForwardSlashes()
        {
            var absolute = Path.GetFullPath(PromptPath);
            Assert.AreEqual(PromptPath, TranslationPrompt.ToProjectPath(absolute));
            Assert.AreEqual(PromptPath, TranslationPrompt.ToProjectPath(PromptPath.Replace('/', '\\')));
        }

        [Test]
        public void ToProjectPath_OutsideProject_IsNull()
        {
            var project = Path.GetFullPath(".").TrimEnd('/', '\\');
            Assert.IsNull(TranslationPrompt.ToProjectPath(project + "-sibling/prompt.md"));
            Assert.IsNull(TranslationPrompt.ToProjectPath("../prompt.md"));
        }
    }
}
