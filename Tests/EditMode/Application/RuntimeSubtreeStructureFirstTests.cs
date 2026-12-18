using System;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Parser;
using PromptUGUI.Registry;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.TestTools;
using PromptScreen = PromptUGUI.Application.Screen;

namespace PromptUGUI.Tests.EditMode.Application
{
    /// <summary>
    /// A runtime subtree is built in three steps (spec 2026-12-16-virtual-list-rows §3.3): its structure first — the root
    /// in place, its descendants away from the screen's hierarchy — then, back in place, every node's attributes in DFS
    /// post-order, then the activation.
    /// </summary>
    [NoAutoStaticsCleanup]   // s_destination is cleared in TearDown
    public class RuntimeSubtreeStructureFirstTests
    {
        private static RectTransform s_destination;

        /// <summary>Remembers where it was when it was attached and when its attributes were applied.</summary>
        public sealed class PlaceProbe : Control
        {
            public bool? AttachedInPlace, AppliedInPlace, LaterSiblingBuilt;

            public override void OnAttached() => AttachedInPlace = RectTransform.IsChildOf(s_destination);

            [UIAttr, Preserve]
            public string Mark
            {
                set
                {
                    AppliedInPlace = RectTransform.IsChildOf(s_destination);
                    LaterSiblingBuilt = RectTransform.parent != null && RectTransform.parent.Find("later") != null;
                }
            }
        }

        public sealed class ThrowOnAttach : Control
        {
            public override void OnAttached() => throw new InvalidOperationException("attach failed");
        }

        public sealed class ThrowOnApply : Control
        {
            [UIAttr, Preserve]
            public string Mark { set => throw new InvalidOperationException("apply failed"); }
        }

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            UI.Registry.Register<PlaceProbe>("PlaceProbe", null);
            UI.Registry.Register<ThrowOnAttach>("ThrowOnAttach", null);
            UI.Registry.Register<ThrowOnApply>("ThrowOnApply", null);
        }

        [TearDown]
        public void TearDown()
        {
            s_destination = null;
            UI.ResetForTests();
        }

        private static PromptScreen Open(string prelude, string body)
        {
            UI.LoadDocument("t", "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>" + prelude
                                 + "<Screen name='S'>" + body + "</Screen></PromptUGUI>");
            return UI.Open("S");
        }

        [Test]
        public void Descendants_are_built_away_from_the_screen_and_applied_in_place()
        {
            var s = Open("<Template name='Row'><Frame><PlaceProbe id='p' mark='x'/><Frame id='later'/></Frame></Template>",
                         "<Frame id='host'/>");
            var host = s.Get("host");
            s_destination = host.RectTransform;

            var p = (PlaceProbe)s.Instantiate("Row", host).Get("p");

            Assert.AreEqual(false, p.AttachedInPlace, "attached while its root was off the screen's hierarchy");
            Assert.AreEqual(true, p.AppliedInPlace, "applied back in place");
            Assert.AreEqual(true, p.LaterSiblingBuilt, "the whole structure exists before any attribute is applied");
        }

        [Test]
        public void The_root_is_attached_and_applied_in_place()
        {
            var s = Open("<Template name='P'><PlaceProbe mark='x'><Frame id='later'/></PlaceProbe></Template>",
                         "<Frame id='host'/>");
            var host = s.Get("host");
            s_destination = host.RectTransform;

            var p = (PlaceProbe)s.Instantiate("P", host);

            Assert.AreEqual(true, p.AttachedInPlace);
            Assert.AreEqual(true, p.AppliedInPlace);
        }

        [Test]
        public void The_root_lands_after_the_children_the_destination_already_had()
        {
            var s = Open("<Template name='Row'><Frame><Frame/><Frame/></Frame></Template>",
                         "<VStack id='host'><Frame/><Frame/></VStack>");
            var host = s.Get("host");

            var row = s.Instantiate("Row", host);

            Assert.AreEqual(host.RectTransform, row.RectTransform.parent);
            Assert.AreEqual(2, row.RectTransform.GetSiblingIndex());
            Assert.AreEqual(3, host.RectTransform.childCount);
        }

        [Test]
        public void A_build_that_fails_while_attaching_leaves_the_root_in_place_and_active()
        {
            var s = Open("<Template name='Bad'><Frame id='root'><Frame><ThrowOnAttach/></Frame></Frame></Template>",
                         "<Frame id='host'/>");
            var host = s.Get("host").RectTransform;

            Assert.Throws<InvalidOperationException>(() => s.Instantiate("Bad", s.Get("host")));

            Assert.AreEqual(1, host.childCount, "the half-built subtree stays where it was asked for");
            Assert.IsTrue(host.GetChild(0).gameObject.activeSelf);
        }

        [Test]
        public void A_build_that_fails_while_applying_leaves_the_root_in_place_and_active()
        {
            var s = Open("<Template name='Bad'><Frame id='root'><ThrowOnApply mark='x'/></Frame></Template>",
                         "<Frame id='host'/>");
            var host = s.Get("host").RectTransform;

            // The applier names the attribute: a setter's exception comes back as a ParseException.
            Assert.Throws<ParseException>(() => s.Instantiate("Bad", s.Get("host")));

            Assert.AreEqual(1, host.childCount);
            Assert.IsTrue(host.GetChild(0).gameObject.activeSelf);
        }

        [Test]
        public void A_tab_inside_a_runtime_row_joins_the_bar_it_is_built_into()
        {
            var s = Open("<Template name='TabRow'><Frame><Tab id='t' label='x'/></Frame></Template>",
                         "<TabBar id='bar'/>");
            var bar = s.Get("bar");

            var row = s.Instantiate("TabRow", bar);

            var toggle = row.Get("t").GameObject.GetComponent<UnityEngine.UI.Toggle>();
            Assert.IsNotNull(toggle.group, "found its group once in place");
            Assert.AreEqual(bar.GameObject.GetComponent<UnityEngine.UI.ToggleGroup>(), toggle.group);
            LogAssert.NoUnexpectedReceived();
        }
    }
}
