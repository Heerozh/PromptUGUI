using System.Linq;
using NUnit.Framework;
using PromptUGUI.Lint;
using PromptUGUI.Parser;

namespace PromptUGUI.Tests.EditMode.Lint
{
    /// <summary>Lint for drag and drop (spec 2026-11-16-drag-drop §8), over the document as written.</summary>
    public class DragDropRulesTests
    {
        private static PromptUGUI.IR.UIDocument Doc(string inner, string templates = "")
            => UIDocumentParser.Parse($@"<?xml version='1.0'?>
<PromptUGUI version='1'>{templates}<Screen name='S'>{inner}</Screen></PromptUGUI>");

        private static int Count(string code, string inner, string templates = "")
            => IRWalker.Walk(Doc(inner, templates)).Count(i => i.Code == code);

        // ───── PUI-DRAG-VALUE ─────

        [Test]
        public void Good_values_pass()
        {
            Assert.AreEqual(0, Count(DragDropRules.ValueCode,
                "<Frame drag='unit' drop='unit item' dragHold='auto' dragDuration='0.2s'/>" +
                "<Frame drag='none' drop='*' dragHold='400ms' dragDuration='0'/>" +
                "<Frame drag.compact='item' drop='a,b'/>"));
        }

        [Test]
        public void Bad_values_are_reported_base_and_variant()
        {
            Assert.AreEqual(1, Count(DragDropRules.ValueCode, "<Frame drag='true'/>"), "a switch, not a kind");
            Assert.AreEqual(1, Count(DragDropRules.ValueCode, "<Frame drag.compact='2fast'/>"));
            Assert.AreEqual(1, Count(DragDropRules.ValueCode, "<Frame drop='unit, !'/>"));
            Assert.AreEqual(1, Count(DragDropRules.ValueCode, "<Frame drag='u' dragHold='soon'/>"));
            Assert.AreEqual(1, Count(DragDropRules.ValueCode, "<Frame drag='u' dragDuration='auto'/>"), "no auto for the flight");
        }

        [Test]
        public void A_template_placeholder_is_not_judged()
        {
            Assert.AreEqual(0, Count(DragDropRules.ValueCode, "",
                "<Template name='Card'><Param name='kind' default='unit'/><Frame drag='{{kind}}'/></Template>"));
        }

        // ───── PUI-DRAG-HANDLE-ID ─────

        [Test]
        public void A_handle_inside_the_source_is_fine_and_a_missing_one_is_reported()
        {
            Assert.AreEqual(0, Count(DragDropRules.HandleCode,
                "<Frame drag='unit' dragHandle='grip'><Frame><Frame id='grip'/></Frame></Frame>"));
            Assert.AreEqual(1, Count(DragDropRules.HandleCode,
                "<Frame id='card' drag='unit' dragHandle='nope'><Frame id='grip'/></Frame>"));
        }

        [Test]
        public void A_handle_that_may_be_inside_a_template_invocation_is_left_to_the_expanded_pass()
        {
            Assert.AreEqual(0, Count(DragDropRules.HandleCode,
                "<Frame drag='unit' dragHandle='grip'><GripBar/></Frame>",
                "<Template name='GripBar'><Frame><Frame id='grip'/></Frame></Template>"));
        }

        [Test]
        public void A_handle_on_a_node_that_is_not_a_source_is_not_judged()
        {
            Assert.AreEqual(0, Count(DragDropRules.HandleCode, "<Frame dragHandle='nope'/>"));
        }

        // ───── PUI-DRAG-GHOST-ID (spec 2026-12-12-drag-ghost §7) ─────

        // Both passes, as the CLI runs them: the document as written, then the tree the runtime builds.
        private static int CountBoth(string code, string inner, string templates = "")
            => DocumentLinter.Walk(Doc(inner, templates)).Count(i => i.Code == code);

        [Test]
        public void A_ghost_picture_inside_the_source_is_fine()
        {
            Assert.AreEqual(0, CountBoth(DragDropRules.GhostCode,
                "<Btn drag='item' dragGhost='icon'><Frame><Image id='icon'/></Frame></Btn>" +
                "<Frame drag='item' dragGhost='star'><Icon id='star' name='ui:star'/></Frame>" +
                "<Frame drag='item' dragGhost='face'><RawImage id='face'/></Frame>"));
        }

        [Test]
        public void The_source_itself_may_be_the_picture()
        {
            Assert.AreEqual(0, CountBoth(DragDropRules.GhostCode, "<Icon id='gem' name='ui:gem' drag='item' dragGhost='gem'/>"));
        }

        [Test]
        public void A_ghost_that_names_nothing_inside_the_source_is_reported()
        {
            Assert.AreEqual(1, CountBoth(DragDropRules.GhostCode,
                "<Frame id='card' drag='item' dragGhost='nope'><Image id='icon'/></Frame>"));
            Assert.AreEqual(1, CountBoth(DragDropRules.GhostCode,
                "<Frame drag='item' dragGhost='icon'/><Image id='icon'/>"), "next to the source is not inside it");
        }

        [Test]
        public void A_ghost_that_names_something_other_than_a_picture_is_reported()
        {
            Assert.AreEqual(1, CountBoth(DragDropRules.GhostCode,
                "<Frame drag='item' dragGhost='bg'><Frame id='bg' color='#333'/></Frame>"));
            Assert.AreEqual(1, CountBoth(DragDropRules.GhostCode,
                "<Frame drag='item' dragGhost='label'><Text id='label'>x</Text></Frame>"));
        }

        [Test]
        public void A_ghost_behind_a_template_invocation_is_judged_on_the_expanded_tree()
        {
            const string tpl = "<Template name='Pic'><Frame><Image id='icon'/></Frame></Template>" +
                               "<Template name='Box'><Frame><Frame id='icon'/></Frame></Template>";
            Assert.AreEqual(0, Count(DragDropRules.GhostCode, "<Frame drag='item' dragGhost='icon'><Box/></Frame>", tpl),
                "as written the invocation hides what is inside");
            Assert.AreEqual(0, CountBoth(DragDropRules.GhostCode, "<Frame drag='item' dragGhost='icon'><Pic/></Frame>", tpl));
            Assert.AreEqual(1, CountBoth(DragDropRules.GhostCode, "<Frame drag='item' dragGhost='icon'><Box/></Frame>", tpl),
                "expanded, the node is a <Frame>");
        }

        [Test]
        public void A_ghost_in_a_row_template_is_judged()
        {
            Assert.AreEqual(1, CountBoth(DragDropRules.GhostCode, "<ScrollList itemTemplate='Cell'/>",
                "<Template name='Cell'><Btn drag='item' dragGhost='pic'><Image id='icon'/></Btn></Template>"));
        }

        [Test]
        public void No_ghost_none_or_no_source_is_not_judged()
        {
            Assert.AreEqual(0, CountBoth(DragDropRules.GhostCode,
                "<Frame drag='item' dragGhost='none'/><Frame dragGhost='nope'/><Frame drag='item'/>"));
        }

        [Test]
        public void A_ghost_written_in_a_variant_is_judged_too()
        {
            Assert.AreEqual(1, CountBoth(DragDropRules.GhostCode,
                "<Frame drag='item' dragGhost.portrait='nope'><Image id='icon'/></Frame>"));
        }

        [Test]
        public void Ghost_sizes_are_WxH_or_auto()
        {
            Assert.AreEqual(0, Count(DragDropRules.ValueCode,
                "<Frame drag='u' dragGhostSize='64x48'/><Frame drag='u' dragGhostSize='auto'/>" +
                "<Frame drag='u' dragGhostSize='12.5x8'/>"));
            Assert.AreEqual(1, Count(DragDropRules.ValueCode, "<Frame drag='u' dragGhostSize='64'/>"));
            Assert.AreEqual(1, Count(DragDropRules.ValueCode, "<Frame drag='u' dragGhostSize='0x10'/>"), "positive only");
            Assert.AreEqual(1, Count(DragDropRules.ValueCode, "<Frame drag='u' dragGhostSize.portrait='big'/>"));
        }

        // ───── PUI-DRAG-REORDER / -CAROUSEL-CARD ─────

        private const string CardRow =
            "<Template name='Row'><Frame height='40'><Frame id='card' anchor='stretch' drag='unit'/></Frame></Template>";

        [Test]
        public void A_source_in_a_sortable_list_row_is_reported()
        {
            Assert.AreEqual(1, Count(DragDropRules.ReorderCode, "<ScrollList itemTemplate='Row' reorder='true'/>", CardRow));
            Assert.AreEqual(1, Count(DragDropRules.ReorderCode,
                "<ScrollList reorder='false' reorder.wide='true'><Frame height='40' drag='unit'/></ScrollList>"),
                "any variant counts");
            Assert.AreEqual(0, Count(DragDropRules.ReorderCode, "<ScrollList itemTemplate='Row'/>", CardRow));
        }

        [Test]
        public void A_source_in_a_virtual_list_row_is_fine()
        {
            // Inside the row, and the row itself: the row a drag is lifted from stays for the session
            // (spec 2026-12-12-virtual-list-drag §6) — nothing about drag and drop is reported for it.
            Assert.IsEmpty(IRWalker.Walk(Doc("<ScrollList itemTemplate='Row' virtualize='true'/>", CardRow))
                .Where(i => i.Code.StartsWith("PUI-DRAG") || i.Code.StartsWith("PUI-DROP")));
            Assert.IsEmpty(IRWalker.Walk(Doc("<ScrollList itemTemplate='Cell' virtualize='true' columns='4' cellSize='60x40'/>",
                    "<Template name='Cell'><Frame drag='unit'/></Template>"))
                .Where(i => i.Code.StartsWith("PUI-DRAG") || i.Code.StartsWith("PUI-DROP")));
        }

        [Test]
        public void A_carousel_card_that_is_itself_a_source_is_reported()
        {
            Assert.AreEqual(1, Count(DragDropRules.CarouselCardCode,
                "<Carousel><Frame drag='unit'/><Frame/></Carousel>"));
            Assert.AreEqual(0, Count(DragDropRules.CarouselCardCode,
                "<Carousel><Frame><Frame anchor='stretch' drag='unit'/></Frame></Carousel>"), "inside the card is fine");
        }

        // ───── PUI-DROP-NO-SOURCE / PUI-LIFT-NO-SOURCE ─────

        [Test]
        public void A_target_hook_needs_a_drop_target_on_or_around_it()
        {
            Assert.AreEqual(1, Count(DragDropRules.NoTargetCode, "<Frame><Show on='drop-over'><Frame/></Show></Frame>"));
            Assert.AreEqual(1, Count(DragDropRules.NoTargetCode,
                "<Frame><Animation on='open' reverse-on='drop-out'><Frame/></Animation></Frame>"), "reverse-on too");
            Assert.AreEqual(0, Count(DragDropRules.NoTargetCode, "<Frame drop='unit'><Show on='drop-over'><Frame/></Show></Frame>"));
            Assert.AreEqual(0, Count(DragDropRules.NoTargetCode, "<Animation on='drop-over' drop='unit'><Frame/></Animation>"),
                "the node itself counts");
            Assert.AreEqual(0, Count(DragDropRules.NoTargetCode, "<Show on='drop-over@slot'><Frame/></Show>"), "@id is left to runtime");
            Assert.AreEqual(0, Count(DragDropRules.NoTargetCode, "",
                "<Template name='Slot'><Frame><Show on='receive'><Frame/></Show></Frame></Template>"), "a template body is exempt");
        }

        [Test]
        public void A_lift_hook_is_fine_inside_a_drag_source_as_well_as_a_list_row()
        {
            Assert.AreEqual(0, Count(StateTriggerRules.NoListRowCode, "<Frame drag='unit'><Trigger on='lift'/></Frame>"));
            Assert.AreEqual(0, Count(StateTriggerRules.NoListRowCode, "<Animation on='lift' drag='unit'><Frame/></Animation>"));
            Assert.AreEqual(1, Count(StateTriggerRules.NoListRowCode, "<Frame><Trigger on='drop'/></Frame>"));
            Assert.AreEqual(1, Count(StateTriggerRules.NoListRowCode, "<Frame drag='none'><Trigger on='lift'/></Frame>"),
                "drag='none' with no variant is never a source");
        }
    }
}
