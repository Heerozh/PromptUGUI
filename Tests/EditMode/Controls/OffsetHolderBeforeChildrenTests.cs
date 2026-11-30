using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using UnityEngine;
using PromptScreen = PromptUGUI.Application.Screen;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// A control that declares a press / select offset makes its content holder before its children are built, so
    /// they go straight into it instead of being moved there one by one afterwards (spec 2026-11-30
    /// template-instance-build-cost §3.2). What ends up where, in which order, is unchanged.
    /// </summary>
    public class OffsetHolderBeforeChildrenTests
    {
        private const string HolderName = "_offsetHolder";
        private const int Normal = 0, Pressed = 2;

        /// <summary>Remembers what it was put under when it was created.</summary>
        public sealed class ParentProbe : Control
        {
            public string ParentAtAttach;

            public override void OnAttached() => ParentAtAttach = GameObject.transform.parent.name;
        }

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            UI.Registry.Register<ParentProbe>("ParentProbe", null);
        }

        [TearDown] public void TearDown() => UI.ResetForTests();

        private static PromptScreen Open(string body)
        {
            UI.LoadDocument("t", "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>"
                                 + "<Screen name='S'>" + body + "</Screen></PromptUGUI>");
            return UI.Open("S");
        }

        private static string BuiltUnder(PromptScreen s, string id) => ((ParentProbe)s.Get(id)).ParentAtAttach;

        private static Transform Holder(IControl c) => c.GameObject.transform.Find(HolderName);

        private static int Holders(IControl c)
        {
            var n = 0;
            foreach (Transform child in c.GameObject.transform)
                if (child.name == HolderName) n++;
            return n;
        }

        [Test]
        public void A_btn_with_pressedOffset_builds_its_children_inside_the_holder()
        {
            var s = Open("<Btn id='b' pressedOffset='0,-4'><ParentProbe id='p'/></Btn>");

            Assert.AreEqual(HolderName, BuiltUnder(s, "p"), "built there, not moved there");
            Assert.AreEqual(1, Holders(s.Get("b")));
        }

        [Test]
        public void An_offset_declared_only_in_a_variant_makes_the_holder_first_too()
        {
            var s = Open("<Btn id='b' pressedOffset.portrait='0,-4'><ParentProbe id='p'/></Btn>");
            var btn = s.Get<Btn>("b");
            var press = btn.GameObject.GetComponent<PuiButton>();

            Assert.AreEqual(HolderName, BuiltUnder(s, "p"));
            var holder = (RectTransform)Holder(btn);
            press.SimulateState(Pressed);
            Assert.AreEqual(Vector2.zero, holder.anchoredPosition, "the variant is off: no offset");

            press.SimulateState(Normal);
            UI.Variants.Set("portrait", true);
            press.SimulateState(Pressed);
            Assert.AreEqual(new Vector2(0, -4), holder.anchoredPosition);
        }

        [Test]
        public void Without_an_offset_the_children_stay_direct()
        {
            var s = Open("<Btn id='b'><ParentProbe id='p'/></Btn>");

            Assert.AreEqual("b", BuiltUnder(s, "p"));
            Assert.AreEqual(0, Holders(s.Get("b")));
        }

        [Test]
        public void A_tab_with_selectedOffset_and_a_toggle_with_pressedOffset_too()
        {
            var s = Open("<TabBar id='bar'><Tab id='t' isOn='true' selectedOffset='0,-2'><ParentProbe id='p1'/></Tab></TabBar>"
                         + "<Toggle id='g' pressedOffset='0,-2'><ParentProbe id='p2'/></Toggle>");

            Assert.AreEqual(HolderName, BuiltUnder(s, "p1"));
            Assert.AreEqual(HolderName, BuiltUnder(s, "p2"));
        }

        [Test]
        public void A_toggles_own_parts_still_come_before_the_authored_children()
        {
            var s = Open("<Toggle id='g' pressedOffset='0,-2'><ParentProbe id='p'/></Toggle>");
            var holder = Holder(s.Get("g"));
            var background = holder.Find("Background");

            Assert.IsNotNull(background, "the toggle's own parts are in the holder");
            Assert.Less(background.GetSiblingIndex(), s.Get("p").GameObject.transform.GetSiblingIndex(),
                "drawn under the authored content, as before");
        }

        [Test]
        public void The_surface_stays_first_the_holder_second_and_the_content_keeps_its_order()
        {
            var s = Open("<Btn id='b' radius='4' text='Go' pressedOffset='0,-4'>"
                         + "<ParentProbe id='p1'/><ParentProbe id='p2'/></Btn>");
            var root = s.Get("b").GameObject.transform;
            var holder = root.GetChild(1);

            Assert.AreEqual(ProceduralSurface.NodeName, root.GetChild(0).name);
            Assert.AreEqual(HolderName, holder.name);
            Assert.AreEqual(s.Get("p1").GameObject.transform, holder.GetChild(0));
            Assert.AreEqual(s.Get("p2").GameObject.transform, holder.GetChild(1));
            Assert.AreEqual("Label", holder.GetChild(2).name, "the auto label, made during the pass, last as before");
        }
    }
}
