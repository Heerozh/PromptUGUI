using System.Linq;
using NUnit.Framework;
using PromptUGUI.Lint;
using PromptUGUI.Parser;

namespace PromptUGUI.Tests.EditMode.Lint
{
    /// <summary>Lint for hold buttons (spec 2026-12-13-btn-hold §12).</summary>
    public class HoldRulesTests
    {
        private static PromptUGUI.IR.UIDocument Doc(string inner, string head = "")
            => UIDocumentParser.Parse($@"<?xml version='1.0'?>
<PromptUGUI version='1'>{head}<Screen name='S'>{inner}</Screen></PromptUGUI>");

        /// <summary>Both passes, the way the CLI runs them: as written and expanded.</summary>
        private static int Count(string code, string inner, string head = "")
            => DocumentLinter.Walk(Doc(inner, head)).Count(i => i.Code == code);

        // ───── PUI-HOLD-VALUE ─────

        [Test]
        public void Good_values_pass()
        {
            Assert.AreEqual(0, Count(HoldRules.ValueCode,
                "<Btn hold='true'/><Btn hold='false'/><Btn hold='none'/><Btn hold='0'/><Btn hold='0.8'/>" +
                "<Btn hold='1.2s' holdShake='2'/><Btn hold='600ms' holdShake='0'/><Btn hold.compact='true'/>"));
        }

        [Test]
        public void Bad_values_are_reported_base_variant_and_through_a_class()
        {
            Assert.AreEqual(1, Count(HoldRules.ValueCode, "<Btn hold='auto'/>"));
            Assert.AreEqual(1, Count(HoldRules.ValueCode, "<Btn hold='-1'/>"));
            Assert.AreEqual(1, Count(HoldRules.ValueCode, "<Btn hold.compact='long'/>"));
            Assert.AreEqual(1, Count(HoldRules.ValueCode, "<Btn hold='true' holdShake='-2'/>"));
            Assert.AreEqual(1, Count(HoldRules.ValueCode, "<Btn class='slow'/>", "<Style name='slow' hold='forever'/>"));
        }

        // ───── longPress (spec 2026-12-22-btn-long-press §6) ─────

        [Test]
        public void longPress_good_values_pass()
        {
            Assert.AreEqual(0, Count(HoldRules.LongPressValueCode,
                "<Btn longPress='true'/><Btn longPress='false'/><Btn longPress='none'/><Btn longPress='0'/>" +
                "<Btn longPress='0.5'/><Btn longPress='1.2s'/><Btn longPress='600ms'/><Btn longPress.compact='true'/>"));
        }

        [Test]
        public void longPress_bad_values_are_reported_base_variant_and_through_a_class()
        {
            Assert.AreEqual(1, Count(HoldRules.LongPressValueCode, "<Btn longPress='auto'/>"));
            Assert.AreEqual(1, Count(HoldRules.LongPressValueCode, "<Btn longPress='-1'/>"));
            Assert.AreEqual(1, Count(HoldRules.LongPressValueCode, "<Btn longPress.compact='long'/>"));
            Assert.AreEqual(1, Count(HoldRules.LongPressValueCode, "<Btn class='lp'/>",
                "<Style name='lp' longPress='forever'/>"));
            Assert.AreEqual(0, Count(HoldRules.ValueCode, "<Btn longPress='auto'/>"), "its own code, not hold's");
        }

        [Test]
        public void hold_and_longPress_on_one_button_is_reported()
        {
            Assert.AreEqual(1, Count(HoldRules.LongPressHoldCode, "<Btn hold='0.5' longPress='true'/>"));
            Assert.AreEqual(1, Count(HoldRules.LongPressHoldCode, "<Btn class='lp' hold='true'/>",
                "<Style name='lp' longPress='0.4'/>"));
            Assert.AreEqual(0, Count(HoldRules.LongPressHoldCode, "<Btn hold='0' longPress='true'/>"));
            Assert.AreEqual(0, Count(HoldRules.LongPressHoldCode, "<Btn hold='true' longPress='none'/>"));
            Assert.AreEqual(0, Count(HoldRules.LongPressHoldCode, "<Btn longPress='true'/><Btn hold='true'/>"));
        }

        [Test]
        public void longPress_and_drag_on_one_button_is_reported()
        {
            Assert.AreEqual(1, Count(HoldRules.DragCode, "<Btn longPress='true' drag='unit'/>"));
            Assert.AreEqual(0, Count(HoldRules.DragCode,
                "<Frame drag='unit'><Btn longPress='true'/></Frame>"), "around the button is fine");
        }

        [Test]
        public void long_press_is_a_Btn_sound_action()
        {
            Assert.IsTrue(SfxRules.IsBuiltinAction(SfxRules.LongPress));
            Assert.AreEqual(0, Count(SfxRules.ActionCode, "<Btn longPress='true' sfx='long-press:ui_switch'/>"));
        }

        // ───── PUI-HOLD-FILL ─────

        [Test]
        public void holdFill_naming_a_Progress_inside_the_button_passes()
        {
            Assert.AreEqual(0, Count(HoldRules.FillCode,
                "<Btn hold='true' holdFill='bar'><Frame><Progress id='bar'/></Frame></Btn>"));
        }

        [Test]
        public void holdFill_naming_nothing_or_something_else_is_reported()
        {
            Assert.AreEqual(1, Count(HoldRules.FillCode, "<Btn hold='true' holdFill='nope'/>"));
            Assert.AreEqual(1, Count(HoldRules.FillCode,
                "<Btn hold='true' holdFill='lbl'><Text id='lbl'>Go</Text></Btn>"));
        }

        [Test]
        public void holdFill_does_not_look_inside_a_nested_Btn_or_outside_the_button()
        {
            Assert.AreEqual(1, Count(HoldRules.FillCode,
                "<Btn hold='true' holdFill='bar'><Btn><Progress id='bar'/></Btn></Btn>"));
            Assert.AreEqual(1, Count(HoldRules.FillCode,
                "<Progress id='bar'/><Btn hold='true' holdFill='bar'/>"));
        }

        [Test]
        public void holdFill_inside_a_template_body_is_judged_in_the_body()
        {
            const string row = "<Template name='Row'><Btn hold='true' holdFill='bar'><Progress id='bar'/></Btn></Template>";
            Assert.AreEqual(0, Count(HoldRules.FillCode, "<Row/>", row));
            const string bad = "<Template name='Bad'><Btn hold='true' holdFill='missing'/></Template>";
            Assert.AreEqual(1, Count(HoldRules.FillCode, "", bad));
        }

        // ───── PUI-HOLD-INERT ─────

        [Test]
        public void holdColor_next_to_holdFill_is_inert_only_when_written_inline()
        {
            Assert.AreEqual(1, Count(HoldRules.InertCode,
                "<Btn hold='true' holdFill='bar' holdColor='red'><Progress id='bar'/></Btn>"));
            Assert.AreEqual(0, Count(HoldRules.InertCode,
                "<Btn class='tinted' hold='true' holdFill='bar'><Progress id='bar'/></Btn>",
                "<Style name='tinted' holdColor='red'/>"), "a style is broadcast: not judged");
        }

        // ───── PUI-HOLD-DRAG ─────

        [Test]
        public void A_hold_button_that_is_also_a_drag_source_is_reported()
        {
            Assert.AreEqual(1, Count(HoldRules.DragCode, "<Btn hold='true' drag='unit'/>"));
            Assert.AreEqual(1, Count(HoldRules.DragCode, "<Btn hold.compact='0.5' drag='unit'/>"));
            Assert.AreEqual(0, Count(HoldRules.DragCode, "<Btn hold='false' drag='unit'/>"));
            Assert.AreEqual(0, Count(HoldRules.DragCode, "<Btn hold='true' drag='none'/>"));
            Assert.AreEqual(0, Count(HoldRules.DragCode, "<Frame drag='unit'><Btn hold='true'/></Frame>"),
                "inside a source is fine: the button keeps its gesture, the rest of the source lifts");
        }

        // ───── PUI-HOLD-NO-SOURCE ─────

        [TestCase("holding")]
        [TestCase("hold-idle")]
        [TestCase("hold-done")]
        [TestCase("hold-cancel")]
        [TestCase("hold-short")]
        public void A_bare_hold_trigger_needs_a_Btn_around_it(string value)
        {
            Assert.AreEqual(0, Count(HoldRules.NoSourceCode, $"<Btn hold='true'><Trigger on='{value}'/></Btn>"));
            Assert.AreEqual(1, Count(HoldRules.NoSourceCode, $"<Frame><Trigger on='{value}'/></Frame>"));
        }

        [Test]
        public void reverse_on_counts_and_Show_and_Animation_too()
        {
            Assert.AreEqual(1, Count(HoldRules.NoSourceCode,
                "<Frame><Animation on='click@x' reverse-on='hold-idle' type='fade'/></Frame><Btn id='x'/>"));
            Assert.AreEqual(1, Count(HoldRules.NoSourceCode, "<Frame><Show on='holding'><Frame/></Show></Frame>"));
        }

        [Test]
        public void An_id_must_name_a_Btn()
        {
            Assert.AreEqual(0, Count(HoldRules.NoSourceCode, "<Btn id='go' hold='true'/><Trigger on='hold-done@go'/>"));
            Assert.AreEqual(1, Count(HoldRules.NoSourceCode, "<Frame id='f'/><Trigger on='hold-done@f'/>"));
            Assert.AreEqual(0, Count(HoldRules.NoSourceCode, "<Trigger on='hold-done@nowhere'/>"),
                "an id this document does not show is left to the runtime");
        }

        [Test]
        public void A_template_body_is_left_to_the_expanded_pass()
        {
            Assert.AreEqual(0, Count(HoldRules.NoSourceCode, "<Btn hold='true'><Glow/></Btn>",
                "<Template name='Glow'><Show on='holding'><Frame/></Show></Template>"));
        }

        // ───── PUI-HOLD-SHOW-EDGE ─────

        [TestCase("hold-done")]
        [TestCase("hold-cancel")]
        [TestCase("hold-short")]
        [TestCase("hold-done@go")]
        public void A_Show_cannot_follow_an_edge(string value)
        {
            Assert.AreEqual(1, Count(HoldRules.ShowEdgeCode,
                $"<Btn id='go' hold='true'><Show on='{value}'><Frame/></Show></Btn>"));
        }

        [Test]
        public void A_Show_may_follow_the_two_states()
        {
            Assert.AreEqual(0, Count(HoldRules.ShowEdgeCode,
                "<Btn hold='true'><Show on='holding'><Frame/></Show><Show on='hold-idle'><Frame/></Show></Btn>"));
        }

        // ───── D24: not reported ─────

        [Test]
        public void Hold_attributes_without_hold_are_not_reported()
        {
            var doc = Doc("<Btn holdColor='red' holdShake='2'><Show on='holding'><Frame/></Show></Btn>");
            Assert.IsFalse(DocumentLinter.Walk(doc).Any(i => i.Code.StartsWith("PUI-HOLD")),
                "code may turn the hold on later, or a class / theme / variant may");
        }
    }
}
