using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using R3;
using UnityEngine;
using static PromptUGUI.Tests.EditMode.Controls.HoldTestKit;
using static PromptUGUI.Tests.EditMode.Controls.SfxTestKit;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>What ends a hold from outside the gesture (spec 2026-12-13-btn-hold §6, HOLD-D7…D9).</summary>
    public class BtnHoldVoidTests
    {
        private HoldTestKit _kit;
        private List<SfxCue> _cues;

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            _cues = Record();
            _kit = new HoldTestKit();
        }

        [TearDown]
        public void TearDown()
        {
            LiftGesture.CanceledProbeForTests = null;
            UI.ResetForTests();
        }

        private const string Templates =
            "<Template name='Row'><Frame height='40'><Btn id='go' hold='0.5' anchor='stretch'>Go</Btn></Frame></Template>";

        private static PromptUGUI.Application.Screen OpenList(out ScrollList list)
        {
            var s = Open(Templates + "<Screen name='S'><ScrollList id='list' anchor='top-left' size='300x400' " +
                         "itemTemplate='Row'/></Screen>");
            list = s.Get<ScrollList>("list");
            return s;
        }

        private static List<IControl> Push(ScrollList list, IReadOnlyList<string> items, bool keyed)
        {
            var rows = new List<IControl>();
            if (keyed)
                list.BindItems(Observable.Return(items), (IControl row, string item) => rows.Add(row), item => item);
            else
                list.BindItems(Observable.Return(items), (IControl row, string item) => rows.Add(row));
            Canvas.ForceUpdateCanvases();
            return rows;
        }

        private int Cancels => _cues.Count(c => c.Action == "hold-cancel");

        [Test]
        public void A_push_without_keys_voids_every_hold_in_the_list()
        {
            OpenList(out var list);
            var rows = Push(list, new[] { "a", "b" }, keyed: false);
            var go = rows[0].Get<Btn>("go");
            var clicks = 0;
            go.OnClick.Subscribe(_ => clicks++);
            Down(go);
            _kit.Advance(0.1f);

            Push(list, new[] { "a", "b" }, keyed: false);
            _kit.Advance(1f);
            Assert.AreEqual(0, clicks, "row 0 may show another item now: the hold must not confirm it");
            Assert.AreEqual(1, Cancels);
        }

        [Test]
        public void A_keyed_push_keeps_a_row_that_keeps_its_item()
        {
            OpenList(out var list);
            var rows = Push(list, new[] { "a", "b" }, keyed: true);
            var go = rows[0].Get<Btn>("go");
            var clicks = 0;
            go.OnClick.Subscribe(_ => clicks++);
            Down(go);
            _kit.Advance(0.1f);

            Push(list, new[] { "a", "b", "c" }, keyed: true);
            _kit.Advance(0.5f);
            Assert.AreEqual(1, clicks, "the row still shows 'a'");
            Assert.AreEqual(0, Cancels);
        }

        [Test]
        public void A_keyed_push_that_takes_the_row_s_item_away_voids_it()
        {
            OpenList(out var list);
            var rows = Push(list, new[] { "a", "b" }, keyed: true);
            var go = rows[0].Get<Btn>("go");
            var clicks = 0;
            go.OnClick.Subscribe(_ => clicks++);
            Down(go);
            _kit.Advance(0.1f);

            Push(list, new[] { "b" }, keyed: true);
            _kit.Advance(1f);
            Assert.AreEqual(0, clicks);
            Assert.AreEqual(1, Cancels);
        }

        [Test]
        public void A_layer_opening_above_voids_the_hold()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5'>Go</Btn>");
            var b = s.Get<Btn>("b");
            var clicks = 0;
            b.OnClick.Subscribe(_ => clicks++);
            var e = Down(b);
            _kit.Advance(0.1f);

            PopupChain.DismissBelow(int.MaxValue);   // what a modal or a routed page opening above calls
            _kit.Advance(1f);
            Assert.AreEqual(0, clicks, "a dialog covered the button: the hold must not complete underneath");
            Assert.AreEqual(1, Cancels);
            Release(b, e);
        }

        [Test]
        public void The_Screen_starting_to_close_voids_the_hold()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5'>Go</Btn>");
            var b = s.Get<Btn>("b");
            var clicks = 0;
            b.OnClick.Subscribe(_ => clicks++);
            Down(b);
            _kit.Advance(0.1f);

            PopupChain.DismissUnder(s.RootGameObject.transform);   // what sealing a closing Screen calls
            _kit.Advance(1f);
            Assert.AreEqual(0, clicks);
            Assert.AreEqual(1, Cancels);
        }

        [Test]
        public void Losing_focus_voids_the_hold_and_needs_no_release()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5'>Go</Btn>");
            var b = s.Get<Btn>("b");
            var clicks = 0;
            b.OnClick.Subscribe(_ => clicks++);
            Down(b);
            _kit.Advance(0.1f);

            HoldRegistry.FocusChangedForTests(false);
            _kit.Advance(1f);
            Assert.AreEqual(0, clicks);
            Assert.AreEqual(1, Cancels);

            var e = Down(b);   // the touch is gone: a new press starts a new round straight away
            _kit.Advance(0.6f);
            Assert.AreEqual(1, clicks);
            Release(b, e);
        }

        [Test]
        public void A_system_cancelled_touch_is_not_a_short_press()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5'>Go</Btn>");
            var b = s.Get<Btn>("b");
            var shorts = 0;
            b.OnHoldShort.Subscribe(_ => shorts++);
            LiftGesture.CanceledProbeForTests = _ => true;
            var e = Down(b);
            _kit.Advance(0.1f);
            Release(b, e);
            Assert.AreEqual(0, shorts, "a call or the notification shade took the touch: no \"hold it\" hint");
            Assert.AreEqual(1, Cancels);
        }

        [Test]
        public void A_ReSolve_does_not_void_and_the_progress_carries_on()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5'>Go</Btn>");
            var b = s.Get<Btn>("b");
            var clicks = 0;
            b.OnClick.Subscribe(_ => clicks++);
            Down(b);
            _kit.Advance(0.2f);

            UI.Variants.Set("unrelated", true);   // a variant flip somewhere re-solves every Screen
            Assert.AreEqual(0.4f, b.HoldProgress, 1e-3f);
            _kit.Advance(0.35f);
            Assert.AreEqual(1, clicks);
            Assert.AreEqual(0, Cancels);
        }

        [Test]
        public void Hiding_the_button_voids_the_hold_on_the_next_frame()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5'>Go</Btn>");
            var b = s.Get<Btn>("b");
            var clicks = 0;
            b.OnClick.Subscribe(_ => clicks++);
            Down(b);
            _kit.Advance(0.1f);

            b.Hidden = true;
            _kit.Advance(0.05f);
            Assert.AreEqual(1, Cancels);
            b.Hidden = false;
            _kit.Advance(1f);
            Assert.AreEqual(0, clicks, "the press went away with the button");
        }

        [Test]
        public void A_click_handler_that_ends_holds_elsewhere_holds_back_no_other_hold_that_frame()
        {
            var s = OpenScreen("<Btn id='a' hold='0.2'>A</Btn><Btn id='c' hold='1'>C</Btn><Frame id='elsewhere' size='10x10'/>");
            var a = s.Get<Btn>("a");
            var c = s.Get<Btn>("c");
            var elsewhere = s.Get<Frame>("elsewhere").RectTransform;
            // What a list push or a dialog does from inside a click: end the holds under some node, mid-walk.
            a.OnClick.Subscribe(_ => HoldRegistry.CancelUnder(elsewhere));
            var ea = Down(a, -1);
            var ec = Down(c, 2);

            _kit.Advance(0.2f);
            Assert.AreEqual(0.2f, c.HoldProgress, 1e-3f, "c advanced in the very frame a completed");
            Assert.AreEqual(0, Cancels);
            Release(a, ea);
            Release(c, ec);
        }
    }
}
