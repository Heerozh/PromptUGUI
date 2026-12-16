using System.Linq;
using NUnit.Framework;
using PromptUGUI.IR;
using PromptUGUI.Parser;
using PromptUGUI.Template;

namespace PromptUGUI.Tests.Parser
{
    /// <summary>
    /// Spec 2026-12-16 preview-block §3.1: <c>&lt;Preview&gt;</c> is not a node. Its children are spliced into the parent
    /// in place and flagged <see cref="ElementNode.PreviewOnly"/>, so the structure every rule sees is the one written,
    /// and the flag survives template expansion.
    /// </summary>
    public class PreviewBlockParseTests
    {
        private static UIDocument Parse(string body) => UIDocumentParser.Parse(
            "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'><Screen name='S'>"
            + body + "</Screen></PromptUGUI>");

        private static UIDocument Expand(string xml) => TemplateExpander.Expand(UIDocumentParser.Parse(xml));

        private static ElementNode Find(ElementNode root, string id)
        {
            if (root.Id == id) return root;
            foreach (var c in root.Children)
            {
                var found = Find(c, id);
                if (found != null) return found;
            }
            return null;
        }

        private static bool AnyTag(ElementNode root, string tag)
            => root.Tag == tag || root.Children.Any(c => AnyTag(c, tag));

        // ───── parsing ─────

        [Test]
        public void Its_children_are_spliced_in_place_and_flagged()
        {
            var doc = Parse("<Frame id='f'><Text id='a'>A</Text>"
                            + "<Preview><Text id='b'>B</Text><Frame id='c'><Text id='d'>D</Text></Frame></Preview>"
                            + "<Text id='e'>E</Text></Frame>");
            var f = doc.Screens[0].Root.Children[0];

            CollectionAssert.AreEqual(new[] { "a", "b", "c", "e" }, f.Children.Select(c => c.Id).ToArray(),
                "the block's children take its place among their siblings");
            CollectionAssert.AreEqual(new[] { false, true, true, false }, f.Children.Select(c => c.PreviewOnly).ToArray());
            Assert.IsFalse(Find(f, "d").PreviewOnly, "only the spliced nodes carry the flag; their subtrees go with them");
            Assert.IsFalse(AnyTag(doc.Screens[0].Root, "Preview"), "no node is left for the block itself");
        }

        [Test]
        public void It_works_under_the_screen_inside_an_Add_and_nested()
        {
            var doc = Parse("<Preview><Frame id='top'/></Preview>"
                            + "<Frame id='f'><Preview><Frame id='outer'><Preview><Text id='inner'>x</Text></Preview></Frame></Preview></Frame>"
                            + "<Variant when='v'><Add into='#f'><Preview><Text id='added'>y</Text></Preview></Add></Variant>");
            var screen = doc.Screens[0];

            Assert.IsTrue(Find(screen.Root, "top").PreviewOnly);
            Assert.IsTrue(Find(screen.Root, "outer").PreviewOnly);
            Assert.IsTrue(Find(screen.Root, "inner").PreviewOnly);
            var added = screen.Variants[0].Adds[0].Children.Single();
            Assert.AreEqual("added", added.Id);
            Assert.IsTrue(added.PreviewOnly);
        }

        [Test]
        public void An_empty_block_adds_nothing()
        {
            var f = Parse("<Frame id='f'><Preview/><Text id='a'>A</Text></Frame>").Screens[0].Root.Children[0];

            CollectionAssert.AreEqual(new[] { "a" }, f.Children.Select(c => c.Id).ToArray());
        }

        [Test]
        public void It_takes_no_attributes()
        {
            var ex = Assert.Throws<ParseException>(() => Parse("<Frame><Preview hidden='true'><Text>x</Text></Preview></Frame>"));
            StringAssert.Contains("<Preview>", ex.Message);
            StringAssert.Contains("no attributes", ex.Message);
        }

        [Test]
        public void It_holds_elements_not_text()
        {
            var ex = Assert.Throws<ParseException>(() => Parse("<Frame><Preview>sample</Preview></Frame>"));
            StringAssert.Contains("<Preview>", ex.Message);
        }

        [Test]
        public void It_cannot_be_a_templates_root()
        {
            var ex = Assert.Throws<ParseException>(() => UIDocumentParser.Parse(
                "<PromptUGUI version='1'><Template name='T'><Preview><Frame/></Preview></Template></PromptUGUI>"));
            StringAssert.Contains("<Preview>", ex.Message);
            StringAssert.Contains("root", ex.Message);
        }

        [Test]
        public void No_template_may_be_named_Preview()
        {
            var ex = Assert.Throws<ParseException>(() => UIDocumentParser.Parse(
                "<PromptUGUI version='1'><Template name='Preview'><Frame/></Template></PromptUGUI>"));
            StringAssert.Contains("reserved", ex.Message);
        }

        [Test]
        public void Ids_inside_share_the_scope_of_their_siblings()
        {
            var ex = Assert.Throws<ParseException>(() => Parse("<Frame><Text id='dup'>a</Text><Preview><Text id='dup'>b</Text></Preview></Frame>"));
            StringAssert.Contains("dup", ex.Message);
        }

        // ───── expansion ─────

        [Test]
        public void The_flag_survives_a_template_body()
        {
            var root = Expand(@"<PromptUGUI version='1'>
                <Template name='Card'><Frame><Text id='t'>x</Text><Preview><Text id='s'>sample</Text></Preview></Frame></Template>
                <Screen name='S'><Card id='c'/></Screen></PromptUGUI>").Screens[0].Root;

            Assert.IsFalse(Find(root, "t").PreviewOnly);
            Assert.IsTrue(Find(root, "s").PreviewOnly);
        }

        [Test]
        public void A_wrapped_invocation_flags_its_instance_root()
        {
            var root = Expand(@"<PromptUGUI version='1'>
                <Template name='Card'><Frame><Text id='t'>x</Text></Frame></Template>
                <Screen name='S'><Frame id='f'><Card id='real'/><Preview><Card id='sample'/></Preview></Frame></Screen>
                </PromptUGUI>").Screens[0].Root;

            Assert.IsFalse(Find(root, "real").PreviewOnly);
            var sample = Find(root, "sample");
            Assert.IsTrue(sample.IsTemplateInstanceRoot, "guard: the invocation expanded");
            Assert.IsTrue(sample.PreviewOnly);
        }

        [Test]
        public void A_wrapped_slot_flags_what_fills_it_and_slot_content_keeps_its_own_flag()
        {
            var root = Expand(@"<PromptUGUI version='1'>
                <Template name='Shell'><Frame><Preview><Slot/></Preview></Frame></Template>
                <Template name='Plain'><Frame><Slot/></Frame></Template>
                <Screen name='S'>
                  <Shell><Text id='filled'>a</Text></Shell>
                  <Plain><Text id='kept'>b</Text><Preview><Text id='own'>c</Text></Preview></Plain>
                </Screen></PromptUGUI>").Screens[0].Root;

            Assert.IsTrue(Find(root, "filled").PreviewOnly, "<Preview><Slot/></Preview>: the slot is preview content");
            Assert.IsFalse(Find(root, "kept").PreviewOnly);
            Assert.IsTrue(Find(root, "own").PreviewOnly, "slot content is cloned with its flag");
        }

        [Test]
        public void A_styled_node_keeps_the_flag()
        {
            var root = Expand(@"<PromptUGUI version='1'>
                <Style name='card' color='#222'/>
                <Screen name='S'><Frame id='f'><Preview><Frame id='styled' class='card'/></Preview></Frame></Screen>
                </PromptUGUI>").Screens[0].Root;

            var styled = Find(root, "styled");
            Assert.AreEqual("#222", styled.Attributes["color"], "guard: the class merged");
            Assert.IsTrue(styled.PreviewOnly);
        }
    }
}
