using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using UnityEngine;
using UnityEngine.UI;
using PromptScreen = PromptUGUI.Application.Screen;

namespace PromptUGUI.Tests.EditMode.Application
{
    /// <summary>
    /// <c>Control.Interactable</c> keeps its state on a <see cref="CanvasGroup"/>, and no group reads as
    /// interactable — so a control gets one only when something disables it (spec
    /// 2026-09-17-common-attr-runtime-state-design §14). The undeclared attribute is still written as
    /// <c>true</c> every pass (a base-less <c>interactable.portrait</c> heals); writing <c>true</c> just costs
    /// nothing on a control that was never disabled.
    /// </summary>
    public class InteractableCanvasGroupTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private static PromptScreen Open(string body)
        {
            UI.LoadDocument("t", "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>"
                                 + "<Screen name='S'>" + body + "</Screen></PromptUGUI>");
            return UI.Open("S");
        }

        private static CanvasGroup[] Groups(IControl c) => c.GameObject.GetComponents<CanvasGroup>();

        // One of each control whose OnAfterApply bridges Interactable to a Selectable (a read every pass),
        // plus plain ones.
        private const string EveryKind =
            "<Frame id='frame'/><Text id='text'>x</Text><Image id='image'/>"
            + "<Btn id='btn'>x</Btn><Toggle id='toggle'>x</Toggle><InputField id='input'/>"
            + "<TabBar id='bar'><Tab id='tab' isOn='true'>A</Tab></TabBar>"
            + "<Collapsible id='fold' text='x' transition='0'><Frame/></Collapsible>";

        private static readonly string[] EveryId =
            { "frame", "text", "image", "btn", "toggle", "input", "bar", "tab", "fold" };

        [Test]
        public void A_control_that_is_never_disabled_has_no_CanvasGroup()
        {
            var s = Open(EveryKind);

            foreach (var id in EveryId)
                Assert.IsEmpty(Groups(s.Get(id)), $"'{id}': nothing disabled it, so nothing to keep");
        }

        [Test]
        public void ReSolve_adds_no_CanvasGroup_to_an_untouched_control()
        {
            var s = Open(EveryKind);

            s.ReSolve();
            UI.Variants.Set("portrait", true);
            UI.Variants.Set("portrait", false);

            foreach (var id in EveryId)
                Assert.IsEmpty(Groups(s.Get(id)), $"'{id}': every pass writes true, which adds nothing");
        }

        [Test]
        public void Reading_or_writing_true_adds_no_CanvasGroup()
        {
            var s = Open(EveryKind);

            foreach (var id in EveryId)
            {
                var c = s.Get(id);
                Assert.IsTrue(c.Interactable, $"'{id}': no group reads as interactable");
                c.Interactable = true;
                Assert.IsEmpty(Groups(c), $"'{id}'");
            }
        }

        [Test]
        public void Disabling_adds_one_group_and_enabling_again_keeps_it()
        {
            var s = Open("<Frame id='f'/>");
            var f = s.Get("f");

            f.Interactable = false;
            var group = f.GameObject.GetComponent<CanvasGroup>();
            Assert.IsTrue(group != null, "disabled: the state needs a group");
            Assert.IsFalse(group.interactable);
            Assert.IsTrue(group.blocksRaycasts, "still swallows the pointer (standard disabled semantics)");
            Assert.IsFalse(f.Interactable);

            f.Interactable = true;
            Assert.AreEqual(1, Groups(f).Length, "the same group, not a second one");
            Assert.IsTrue(group.interactable);
            Assert.IsTrue(f.Interactable);
        }

        [Test]
        public void A_group_added_by_a_later_disable_still_reaches_the_Selectables_below()
        {
            // The group used to exist from open; now the first disable puts it on, mid-life.
            var s = Open("<Frame id='p'><Btn id='b'>x</Btn></Frame>");
            var button = s.Get("b").GameObject.GetComponent<Button>();
            Assume.That(button.IsInteractable(), Is.True);

            s.Get("p").Interactable = false;
            Assert.IsFalse(button.IsInteractable(), "the parent's new group disables the subtree");

            s.Get("p").Interactable = true;
            Assert.IsTrue(button.IsInteractable());
        }

        [Test]
        public void A_declared_false_has_its_group_from_open()
        {
            var s = Open("<Frame id='f' interactable='false'/><Btn id='b' interactable='false'>x</Btn>");

            Assert.IsFalse(s.Get("f").GameObject.GetComponent<CanvasGroup>().interactable);
            Assert.IsFalse(s.Get("b").GameObject.GetComponent<CanvasGroup>().interactable);
            Assert.IsFalse(s.Get("b").GameObject.GetComponent<Button>().interactable);
        }

        [Test]
        public void A_base_less_variant_disable_heals_on_the_same_group()
        {
            var s = Open("<Btn id='b' interactable.portrait='false'>x</Btn>");
            var b = s.Get<Btn>("b");
            Assume.That(Groups(b), Is.Empty, "guard: the variant is off at open");

            UI.Variants.Set("portrait", true);
            Assert.IsFalse(b.Interactable);
            Assert.IsFalse(b.GameObject.GetComponent<Button>().interactable);

            UI.Variants.Set("portrait", false);
            Assert.IsTrue(b.Interactable, "the undeclared default is written again and heals");
            Assert.IsTrue(b.GameObject.GetComponent<Button>().interactable);
            Assert.AreEqual(1, Groups(b).Length);
            Assert.IsTrue(Groups(b)[0].interactable);
        }

        [Test]
        public void A_disable_from_code_is_still_runtime_owned()
        {
            var s = Open("<Frame id='f'/>");
            var f = s.Get("f");
            f.Interactable = false;

            s.ReSolve();
            UI.Variants.Set("mobile", true);

            Assert.IsFalse(f.Interactable, "the lock compares against a true baseline: false is a takeover");
            Assert.IsFalse(f.GameObject.GetComponent<CanvasGroup>().interactable);
        }

        [Test]
        public void Disabling_an_Animation_shares_the_group_it_fades()
        {
            var s = Open("<Animation id='a' fade='0.25:1' duration='0.3s' on='manual'><Frame/></Animation>");
            var a = s.Get("a");
            Assume.That(Groups(a).Length, Is.EqualTo(1), "guard: the Animation's own fade group");

            a.Interactable = false;
            s.ReSolve();

            Assert.AreEqual(1, Groups(a).Length, "disable reuses the fade group");
            Assert.IsFalse(Groups(a)[0].interactable);
        }

        [Test]
        public void An_Animation_declared_disabled_has_one_group_for_both()
        {
            var s = Open("<Animation id='a' interactable='false' fade='0.25:1' duration='0.3s' on='manual'>"
                         + "<Frame/></Animation>");
            var a = s.Get("a");

            Assert.AreEqual(1, Groups(a).Length);
            Assert.IsFalse(Groups(a)[0].interactable);
        }
    }
}
