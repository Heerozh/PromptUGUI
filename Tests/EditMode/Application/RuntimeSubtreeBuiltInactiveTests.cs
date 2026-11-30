using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Parser;
using PromptUGUI.Registry;
using UnityEngine;
using PromptScreen = PromptUGUI.Application.Screen;

namespace PromptUGUI.Tests.EditMode.Application
{
    /// <summary>
    /// A runtime subtree — an itemTemplate row, <c>Screen.Instantiate</c> — is built and has its attributes applied
    /// while its root is inactive, and is activated once when it is complete (spec 2026-11-30
    /// template-instance-build-cost §3.1). The caller gets it back active, unless the root declared itself hidden; a
    /// Screen being opened keeps applying its attributes on the active tree.
    /// </summary>
    public class RuntimeSubtreeBuiltInactiveTests
    {
        /// <summary>Remembers whether it was in the active hierarchy at each step of its build.</summary>
        public sealed class ActiveProbe : Control
        {
            public bool? AtAttach, InSetter, AtAfterApply;

            public override void OnAttached() => AtAttach = GameObject.activeInHierarchy;

            [UIAttr, Preserve]
            public string Mark { set => InSetter = GameObject.activeInHierarchy; }

            internal override void OnAfterApply() => AtAfterApply = GameObject.activeInHierarchy;
        }

        /// <summary>Instantiates <c>Inner</c> under itself while its own subtree is still being applied.</summary>
        public sealed class NestingProbe : Control
        {
            public IControl Inner;

            internal override void OnAfterApply()
            {
                if (Inner == null) Inner = UI.OwnerScreenOf(this).Instantiate("Inner", this);
            }
        }

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            UI.Registry.Register<ActiveProbe>("ActiveProbe", null);
            UI.Registry.Register<NestingProbe>("NestingProbe", null);
        }

        [TearDown] public void TearDown() => UI.ResetForTests();

        private static PromptScreen Open(string prelude, string body)
        {
            UI.LoadDocument("t", "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>" + prelude
                                 + "<Screen name='S'>" + body + "</Screen></PromptUGUI>");
            return UI.Open("S");
        }

        private static ActiveProbe Probe(IControl c) => (ActiveProbe)c;

        [Test]
        public void A_runtime_subtree_is_attached_and_applied_inactive_then_handed_back_active()
        {
            var s = Open("<Template name='Row'><Frame><ActiveProbe id='p' mark='x'/></Frame></Template>",
                         "<Frame id='host'/>");

            var row = s.Instantiate("Row", s.Get("host"));
            var p = Probe(row.Get("p"));

            Assert.AreEqual(false, p.AtAttach);
            Assert.AreEqual(false, p.InSetter);
            Assert.AreEqual(false, p.AtAfterApply);
            Assert.IsTrue(p.GameObject.activeInHierarchy, "active by the time the caller has it");
        }

        [Test]
        public void The_root_waits_too()
        {
            var s = Open("<Template name='P'><ActiveProbe mark='x'/></Template>", "<Frame id='host'/>");

            var p = Probe(s.Instantiate("P", s.Get("host")));

            Assert.AreEqual(false, p.AtAttach);
            Assert.AreEqual(false, p.AtAfterApply);
            Assert.IsTrue(p.GameObject.activeSelf);
        }

        [Test]
        public void A_screen_being_opened_still_applies_on_the_active_tree()
        {
            var s = Open("", "<ActiveProbe id='p' mark='x'/>");
            var p = Probe(s.Get("p"));

            Assert.AreEqual(true, p.InSetter);
            Assert.AreEqual(true, p.AtAfterApply);
        }

        [Test]
        public void The_root_comes_back_as_its_hidden_says()
        {
            var s = Open("<Template name='Hidden'><Frame hidden='true'/></Template>"
                         + "<Template name='Shown'><Frame hidden='false'/></Template>"
                         + "<Template name='Plain'><Frame/></Template>"
                         + "<Template name='Portrait'><Frame hidden.portrait='true'/></Template>",
                         "<Frame id='host'/>");
            var host = s.Get("host");

            Assert.IsFalse(s.Instantiate("Hidden", host).GameObject.activeSelf, "declared hidden stays hidden");
            Assert.IsTrue(s.Instantiate("Shown", host).GameObject.activeSelf);
            Assert.IsTrue(s.Instantiate("Plain", host).GameObject.activeSelf);
            Assert.IsTrue(s.Instantiate("Portrait", host).GameObject.activeSelf, "the variant is off");

            UI.Variants.Set("portrait", true);
            Assert.IsFalse(s.Instantiate("Portrait", host).GameObject.activeSelf, "the variant is on");
        }

        [Test]
        public void A_nested_build_waits_for_the_outer_one()
        {
            var s = Open("<Template name='Outer'><Frame><NestingProbe id='n'/></Frame></Template>"
                         + "<Template name='Inner'><ActiveProbe mark='x'/></Template>",
                         "<Frame id='host'/>");

            var outer = s.Instantiate("Outer", s.Get("host"));
            var inner = Probe(((NestingProbe)outer.Get("n")).Inner);

            Assert.AreEqual(false, inner.AtAfterApply, "built inside the outer subtree, which is still inactive");
            Assert.IsTrue(inner.GameObject.activeInHierarchy, "and active once the outer one is done");
        }

        [Test]
        public void A_show_root_keeps_what_its_state_source_decided()
        {
            // Not held inactive: it hides itself while its source is not hovered, and an activation at the end would
            // undo that.
            var s = Open("<Template name='Hover'><Show on='state-hover'><Frame size='4x4'/></Show></Template>",
                         "<Btn id='b' size='40x20'/><Btn size='40x20'><Show id='twin' on='state-hover'><Frame size='4x4'/></Show></Btn>");
            var built = s.Instantiate("Hover", s.Get("b"));
            var twin = s.Get("twin");

            Assume.That(twin.GameObject.activeSelf, Is.False, "guard: not hovered, so the screen-built one is hidden");
            Assert.AreEqual(twin.GameObject.activeSelf, built.GameObject.activeSelf);
        }

        [Test]
        public void A_popover_root_stays_as_closed_as_a_screen_built_one()
        {
            var s = Open("<Template name='Pop'><Popover transition='0'><Frame size='10x10'/></Popover></Template>",
                         "<Frame id='host'/><Popover id='twin' transition='0'><Frame size='10x10'/></Popover>");
            var built = (Popover)s.Instantiate("Pop", s.Get("host"));
            var twin = s.Get<Popover>("twin");

            Assert.IsFalse(built.IsOpen);
            Assert.AreEqual(twin.GameObject.activeSelf, built.GameObject.activeSelf);
        }

        [Test]
        public void A_failed_build_leaves_the_half_built_root_active_as_before()
        {
            var s = Open("<Template name='Bad'><Frame><Frame width='clamp(10, 50%, 100)' scale='2'/></Frame></Template>",
                         "<Frame id='host'/>");
            var host = s.Get("host").GameObject.transform;

            Assert.Throws<ParseException>(() => s.Instantiate("Bad", s.Get("host")));

            Assert.AreEqual(1, host.childCount);
            Assert.IsTrue(host.GetChild(0).gameObject.activeSelf);
        }
    }
}
