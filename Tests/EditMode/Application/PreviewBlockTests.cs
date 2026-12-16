using System.Collections.Generic;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using R3;
using UnityEngine;
using PromptScreen = PromptUGUI.Application.Screen;

namespace PromptUGUI.Tests.Application
{
    /// <summary>
    /// Spec 2026-12-16 preview-block §3.2 / §3.3: the content of a <c>&lt;Preview&gt;</c> block is built only while
    /// <see cref="UI.ShowPreviewContent"/> is on. Every build path goes through the same check — a Screen, a runtime
    /// subtree, an <c>&lt;Add&gt;</c> block, a list's sample rows, a Collapsible header.
    /// </summary>
    public class PreviewBlockTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const string Templates =
            "<Template name='Row'><Frame height='30'><Text id='t'>row</Text></Frame></Template>"
            + "<Template name='Card'><Frame size='40x40'><Text id='real'>r</Text>"
            + "<Preview><Text id='sample'>s</Text></Preview></Frame></Template>";

        private static PromptScreen Open(string body)
        {
            UI.UnloadAll();
            UI.LoadDocument("t", "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>" + Templates
                                 + "<Screen name='S'>" + body + "</Screen></PromptUGUI>");
            return UI.Open("S");
        }

        private static string[] ChildNames(Transform t)
        {
            var names = new string[t.childCount];
            for (var i = 0; i < t.childCount; i++) names[i] = t.GetChild(i).name;
            return names;
        }

        private const string Sampled =
            "<Frame id='f' anchor='stretch'><Text id='a'>A</Text>"
            + "<Preview><Text id='b'>B</Text><Frame id='c'><Text id='d'>D</Text></Frame></Preview>"
            + "<Text id='e'>E</Text></Frame>";

        // ───── the switch ─────

        [Test]
        public void It_is_off_by_default()
        {
            Assert.IsFalse(UI.ShowPreviewContent);
        }

        [Test]
        public void In_the_game_a_preview_block_builds_nothing()
        {
            var s = Open(Sampled);

            Assert.AreEqual(2, s.Get("f").GameObject.transform.childCount, "only a and e");
            Assert.IsNotNull(s.Get("a"));
            Assert.IsNotNull(s.Get("e"));
            var ex = Assert.Throws<KeyNotFoundException>(() => s.Get("b"));
            StringAssert.Contains("<Preview>", ex.Message, "the miss says why the id is not there");
            Assert.Throws<KeyNotFoundException>(() => s.Get("d"));
        }

        [Test]
        public void While_previewing_it_is_built_in_place()
        {
            UI.ShowPreviewContent = true;
            var s = Open(Sampled);

            var f = s.Get("f").GameObject.transform;
            Assert.AreEqual(4, f.childCount);
            Assert.AreSame(s.Get("a").GameObject.transform, f.GetChild(0));
            Assert.AreSame(s.Get("b").GameObject.transform, f.GetChild(1));
            Assert.AreSame(s.Get("c").GameObject.transform, f.GetChild(2));
            Assert.AreSame(s.Get("e").GameObject.transform, f.GetChild(3));
            Assert.IsNotNull(s.Get("d"));
        }

        [Test]
        public void It_is_read_when_something_is_built()
        {
            var s = Open(Sampled);
            UI.ShowPreviewContent = true;

            Assert.AreEqual(2, s.Get("f").GameObject.transform.childCount, "an open Screen is not rebuilt");
        }

        // ───── list samples ─────

        private const string List =
            "<ScrollList id='list' size='100x300' itemTemplate='Row' {0}>"
            + "<Preview><Row id='ph1'/><Row id='ph2'/></Preview></ScrollList>";

        [TestCase("")]
        [TestCase("virtualize='true'")]
        public void A_lists_sample_rows_are_not_built_in_the_game_and_the_push_fills_it(string attrs)
        {
            var s = Open(string.Format(List, attrs));
            var list = s.Get<ScrollList>("list");

            Assert.AreEqual(0, list.ChildHostTransform.childCount, "no sample rows in the game");

            var bound = 0;
            list.BindItems(new ReactiveProperty<IReadOnlyList<int>>(new[] { 1, 2, 3 }), (IControl _, int _) => bound++);
            Assert.AreEqual(3, list.ItemCount, "the first push fills the list as usual");
            Assert.Greater(bound, 0);
        }

        [Test]
        public void While_previewing_the_samples_show_until_the_first_push()
        {
            UI.ShowPreviewContent = true;
            var s = Open(string.Format(List, ""));
            var list = s.Get<ScrollList>("list");
            Assert.AreEqual(2, list.ChildHostTransform.childCount, "the samples show");
            var sample = s.Get("ph1").GameObject;

            list.BindItems(new ReactiveProperty<IReadOnlyList<int>>(new[] { 1 }), (IControl _, int _) => { });

            Assert.IsTrue(sample == null, "the first push destroys the samples, as before");
        }

        // ───── every build path ─────

        [Test]
        public void A_runtime_instance_skips_its_preview_content()
        {
            var s = Open("<Frame id='host' anchor='stretch'/>");

            var card = s.Instantiate("Card", s.Get("host"));

            Assert.IsNotNull(card.Get<Text>("real"));
            Assert.Throws<KeyNotFoundException>(() => card.Get("sample"));
        }

        [Test]
        public void An_Add_block_skips_its_preview_content()
        {
            var s = Open("<Frame id='f' anchor='stretch'/>"
                         + "<Variant when='v'><Add into='#f'><Text id='x'>x</Text>"
                         + "<Preview><Text id='y'>y</Text></Preview></Add></Variant>");

            UI.Variants.Set("v", true);

            Assert.IsNotNull(s.Get("x"));
            Assert.AreEqual(1, s.Get("f").GameObject.transform.childCount);
        }

        [Test]
        public void A_collapsible_header_written_as_preview_content_is_skipped()
        {
            var s = Open("<Collapsible id='c' width='200' headerHeight='30' transition='0'>"
                         + "<Preview><Header><Text id='h'>sample header</Text></Header></Preview>"
                         + "<Text id='body'>b</Text></Collapsible>");

            Assert.IsNotNull(s.Get("body"));
            Assert.Throws<KeyNotFoundException>(() => s.Get("h"));
        }

        [Test]
        public void A_list_whose_columns_are_all_preview_content_is_no_table_in_the_game()
        {
            var s = Open("<ScrollList id='list' size='200x300' itemTemplate='Row'>"
                         + "<Preview><Column text='A' width='80'/></Preview></ScrollList>");

            Assert.IsFalse(s.Get<ScrollList>("list").IsTable, "built as what it has, not as what it was written with");
        }

        // ───── resets ─────

        [Test]
        public void ResetForTests_turns_it_off()
        {
            UI.ShowPreviewContent = true;
            UI.ResetForTests();
            Assert.IsFalse(UI.ShowPreviewContent);
        }

#if UNITY_6000_5_OR_NEWER
        [Test]
        public void Entering_play_mode_turns_it_off()
        {
            UI.ShowPreviewContent = true;
            UI.OnEnteringPlayModeForTests();
            Assert.IsFalse(UI.ShowPreviewContent, "a preview session's switch must not leak into the next Play");
        }
#endif

        // ───── the scene document host ─────

        [Test]
        public void The_document_host_shows_preview_content_and_restores_the_switch()
        {
            var hostGo = new GameObject("Host");
            try
            {
                var host = hostGo.AddComponent<PromptUGUIDocumentHost>();
                var asset = new TextAsset("<?xml version='1.0'?><PromptUGUI version='1'><Screen name='Doc'>"
                                          + "<Frame id='f' anchor='stretch'><Preview><Text id='sample'>s</Text></Preview></Frame>"
                                          + "</Screen></PromptUGUI>")
                { name = "Doc" };
                host.xmlAsset = asset;

                host.Refresh();

                Assert.IsNotNull(UI.Get("Doc").Get("sample"), "a design-time preview shows the samples");
                Assert.IsFalse(UI.ShowPreviewContent, "…and leaves the switch as it found it");
            }
            finally { Object.DestroyImmediate(hostGo); }
        }
    }
}
