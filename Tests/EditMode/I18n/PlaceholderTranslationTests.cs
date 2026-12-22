using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.I18n;
using TMPro;

namespace PromptUGUI.Tests.EditMode.I18n
{
    // An <InputField>'s placeholder= is translated like a label: looked up under ctx, off with tr="false",
    // and looked up again when the locale changes.
    public class PlaceholderTranslationTests
    {
        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            TranslationStore.Instance.UnloadAll();
            TranslationStore.Instance.Load("en", new[]
            {
                new PoEntry { Msgid = "搜索", Msgstr = "Search" },
                new PoEntry { Msgctxt = "map", Msgid = "搜索", Msgstr = "Find on map" },
                new PoEntry { Msgid = "搜{{what}}", Msgstr = "Find {{what}}" },
            });
        }

        [TearDown]
        public void TearDown()
        {
            UI.Locale.Set(null);
            TranslationStore.Instance.UnloadAll();
            UI.ResetForTests();
        }

        private static InputField Open(string field, string templates = "")
        {
            UI.LoadDocument("test", "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>" + templates +
                                    "<Screen name='S'>" + field + "</Screen></PromptUGUI>");
            return UI.Open("S").Get<InputField>("f");
        }

        private static string Hint(InputField f) =>
            ((TMP_Text)f.GameObject.GetComponent<TMP_InputField>().placeholder).text;

        [Test]
        public void Placeholder_IsTranslated_AndFollowsTheLocale()
        {
            var f = Open("<InputField id='f' placeholder='搜索'/>");
            Assert.AreEqual("搜索", Hint(f));
            UI.Locale.Set("en");
            Assert.AreEqual("Search", Hint(f));
            UI.Locale.Set("zh-Hans");
            Assert.AreEqual("搜索", Hint(f));
        }

        [Test]
        public void Placeholder_UsesCtx()
        {
            UI.Locale.Set("en");
            Assert.AreEqual("Find on map", Hint(Open("<InputField id='f' ctx='map' placeholder='搜索'/>")));
        }

        [Test]
        public void Placeholder_TrFalse_StaysAsWritten()
        {
            UI.Locale.Set("en");
            Assert.AreEqual("搜索", Hint(Open("<InputField id='f' tr='false' placeholder='搜索'/>")));
        }

        [Test]
        public void Placeholder_ThatIsATemplateArgument_TranslatesTheArgument()
        {
            UI.Locale.Set("en");
            Assert.AreEqual("Search", Hint(Open("<Field id='f' hint='搜索'/>",
                "<Template name='Field'><Param name='hint'/><InputField placeholder='{{hint}}'/></Template>")));
        }

        [Test]
        public void Placeholder_WithATemplateSlot_TranslatesTheFormat()
        {
            UI.Locale.Set("en");
            Assert.AreEqual("Find X", Hint(Open("<Field id='f' what='X'/>",
                "<Template name='Field'><Param name='what'/><InputField placeholder='搜{{what}}'/></Template>")));
        }

        [Test]
        public void Placeholder_ActiveVariantValueWinsOverATemplateFormat()
        {
            UI.Locale.Set("en");
            Assert.AreEqual("Search", Hint(Open("<Field id='f' what='X'/>",
                "<Template name='Field'><Param name='what'/>" +
                "<InputField placeholder='搜{{what}}' placeholder.en='搜索'/></Template>")));
        }
    }
}
