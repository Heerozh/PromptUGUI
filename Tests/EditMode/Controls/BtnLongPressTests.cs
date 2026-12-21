using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using R3;
using UnityEngine;
using UnityEngine.TestTools;
using static PromptUGUI.Tests.EditMode.Controls.HoldTestKit;
using static PromptUGUI.Tests.EditMode.Controls.SfxTestKit;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary><c>&lt;Btn longPress&gt;</c> on the pointer path (spec 2026-12-22-btn-long-press LP-D1…D8, D10).</summary>
    public class BtnLongPressTests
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
            UI.ResetForTests();
        }

        private sealed class Counts
        {
            public int Clicks;
            public int Longs;
        }

        private static (Btn btn, Counts n) Open(string attrs)
        {
            var s = OpenScreen($"<Btn id='b' {attrs}>Go</Btn>");
            var btn = s.Get<Btn>("b");
            var n = new Counts();
            btn.OnClick.Subscribe(_ => n.Clicks++).AddTo(s);
            btn.OnLongPress.Subscribe(_ => n.Longs++).AddTo(s);
            return (btn, n);
        }

        private int Denies => _cues.Count(c => c.Action == "deny");

        [Test]
        public void A_short_press_clicks_as_on_a_plain_button()
        {
            var (b, n) = Open("longPress='0.5'");
            var e = Down(b);
            _kit.Advance(0.1f);
            Release(b, e);
            Assert.AreEqual(1, n.Clicks);
            Assert.AreEqual(0, n.Longs);
            Assert.AreEqual("[btn.click→btn.click]", Describe(_cues));
        }

        [Test]
        public void Holding_to_the_end_long_presses_once_and_the_release_does_not_click()
        {
            var (b, n) = Open("longPress='0.5'");
            var e = Down(b);
            _kit.Advance(0.3f);
            Assert.AreEqual(0, n.Longs, "nothing while it charges");
            _kit.Advance(0.3f);
            Assert.AreEqual(1, n.Longs, "fires when full, the finger still down");
            Assert.AreEqual(0, n.Clicks);
            _kit.Advance(0.5f);
            Assert.AreEqual(1, n.Longs, "once per press");
            Release(b, e);
            Assert.AreEqual(0, n.Clicks, "the release that ends a long press does not click");
            Assert.AreEqual("[btn.long-press→btn.long-press]", Describe(_cues));

            e = Down(b);
            _kit.Advance(0.1f);
            Release(b, e);
            Assert.AreEqual(1, n.Clicks, "the next short press clicks again");
        }

        [Test]
        public void Nothing_shows_or_sounds_while_it_charges()
        {
            var (b, _) = Open("longPress='0.5'");
            var seen = new List<float>();
            b.OnHold.Subscribe(seen.Add);
            var e = Down(b);
            _kit.Advance(0.3f);
            Assert.AreEqual(0f, b.HoldProgress);
            Assert.IsFalse(b.IsHolding, "no holding state for the triggers");
            Assert.AreEqual(new List<float> { 0f }, seen, "OnHold stays at 0");
            Assert.IsNull(b.GameObject.transform.Find(HoldFillLayer.NodeName), "no fill layer");
            Assert.IsEmpty(_cues, "no charge cue");
            Release(b, e);
        }

        [Test]
        public void Releasing_after_a_long_press_on_a_button_greyed_out_meanwhile_raises_no_deny()
        {
            var (b, n) = Open("longPress='0.5'");
            b.OnLongPress.Subscribe(_ => b.Interactable = false);
            var e = Down(b);
            _kit.Advance(0.6f);
            Release(b, e);
            Assert.AreEqual(1, n.Longs);
            Assert.AreEqual(0, n.Clicks);
            Assert.AreEqual(0, Denies);
        }

        [Test]
        public void A_press_that_began_greyed_out_denies_on_release_and_never_long_presses()
        {
            var (b, n) = Open("longPress='0.5' interactable='false'");
            var e = Down(b);
            _kit.Advance(0.6f);
            Release(b, e);
            Assert.AreEqual(0, n.Longs);
            Assert.AreEqual(0, n.Clicks);
            Assert.AreEqual(1, Denies);
        }

        [Test]
        public void Sliding_off_ends_it_without_a_long_press()
        {
            var (b, n) = Open("longPress='0.5'");
            var e = Down(b);
            _kit.Advance(0.2f);
            Exit(b, e);
            _kit.Advance(0.6f);
            UpOnly(b, e);
            Assert.AreEqual(0, n.Longs);
            Assert.AreEqual(0, n.Clicks);
        }

        [Test]
        public void A_long_press_released_off_the_button_does_not_eat_the_next_click()
        {
            var (b, n) = Open("longPress='0.5'");
            var e = Down(b);
            _kit.Advance(0.6f);
            Exit(b, e);
            UpOnly(b, e);   // released outside: the module sends no click
            Assert.AreEqual(1, n.Longs);

            e = Down(b);
            _kit.Advance(0.1f);
            Release(b, e);
            Assert.AreEqual(1, n.Clicks);
        }

        [Test]
        public void A_grey_out_that_lasts_a_frame_voids_it_and_the_release_clicks_as_usual()
        {
            var (b, n) = Open("longPress='0.5'");
            var e = Down(b);
            _kit.Advance(0.1f);
            b.Interactable = false;
            _kit.Advance(0.05f);
            b.Interactable = true;
            _kit.Advance(0.6f);
            Assert.AreEqual(0, n.Longs, "voided");
            Release(b, e);
            Assert.AreEqual(1, n.Clicks, "a void does not eat the click a plain button would make");
        }

        [Test]
        public void longPress_true_takes_the_default_duration()
        {
            var (b, _) = Open("longPress='true'");
            Assert.AreEqual(Btn.DefaultHold, b.LongPress);
        }

        [Test]
        public void LongPress_from_code_turns_it_on_and_off()
        {
            var (b, n) = Open("");
            b.LongPress = 0.5f;
            var e = Down(b);
            _kit.Advance(0.6f);
            Release(b, e);
            Assert.AreEqual(1, n.Longs);
            Assert.AreEqual(0, n.Clicks);

            b.LongPress = 0f;
            e = Down(b);
            _kit.Advance(0.6f);
            Release(b, e);
            Assert.AreEqual(1, n.Longs);
            Assert.AreEqual(1, n.Clicks, "off again: a plain button");
        }

        [Test]
        public void hold_wins_over_longPress_and_warns()
        {
            LogAssert.Expect(LogType.Warning, new Regex("PUI-LONGPRESS-HOLD"));
            var (b, n) = Open("hold='0.5' longPress='0.5'");
            var e = Down(b);
            _kit.Advance(0.6f);
            Release(b, e);
            Assert.AreEqual(1, n.Clicks, "the hold confirms");
            Assert.AreEqual(0, n.Longs);
        }

        [Test]
        public void A_plain_Btn_has_no_long_press()
        {
            var (b, n) = Open("");
            var e = Down(b);
            _kit.Advance(1f);
            Release(b, e);
            Assert.AreEqual(1, n.Clicks);
            Assert.AreEqual(0, n.Longs);
            Assert.AreEqual(0f, b.LongPress);
        }
    }
}
