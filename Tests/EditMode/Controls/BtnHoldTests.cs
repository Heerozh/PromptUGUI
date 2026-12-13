using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using R3;
using UnityEngine;
using static PromptUGUI.Tests.EditMode.Controls.HoldTestKit;
using static PromptUGUI.Tests.EditMode.Controls.SfxTestKit;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary><c>&lt;Btn hold&gt;</c> on the pointer path (spec 2026-12-13-btn-hold §5, HOLD-D2…D6, D14, D15).</summary>
    public class BtnHoldTests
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
            PromptUGUISettings.FinderForTests = null;
            UI.ResetForTests();
        }

        private static (Btn btn, List<int> clicks) Open(string attrs, string inner = "Go")
        {
            var s = OpenScreen($"<Btn id='b' {attrs}>{inner}</Btn>");
            var btn = s.Get<Btn>("b");
            var clicks = new List<int>();
            btn.OnClick.Subscribe(_ => clicks.Add(1)).AddTo(s);
            return (btn, clicks);
        }

        private int Denies => _cues.Count(c => c.Action == "deny");

        [Test]
        public void Holding_to_the_end_clicks_once_and_the_release_does_not()
        {
            var (b, clicks) = Open("hold='0.5'");
            var e = Down(b);
            _kit.Advance(0.3f);
            Assert.AreEqual(0, clicks.Count, "no click while charging");
            _kit.Advance(0.3f);
            Assert.AreEqual(1, clicks.Count, "one click when full, the finger still down");
            Release(b, e);
            Assert.AreEqual(1, clicks.Count, "the release clicks nothing");

            e = Down(b);
            _kit.Advance(0.6f);
            Release(b, e);
            Assert.AreEqual(2, clicks.Count, "a fresh press runs a new round");
        }

        [Test]
        public void A_short_press_neither_clicks_nor_denies()
        {
            var (b, clicks) = Open("hold='0.5'");
            var e = Down(b);
            _kit.Advance(0.1f);
            Release(b, e);
            Assert.AreEqual(0, clicks.Count);
            Assert.AreEqual(0, Denies);
        }

        [Test]
        public void Releasing_after_the_hold_fired_on_a_greyed_out_button_raises_no_deny()
        {
            var (b, clicks) = Open("hold='0.5'");
            b.OnClick.Subscribe(_ => b.Interactable = false);   // the usual: request sent, button greyed out
            var e = Down(b);
            _kit.Advance(0.6f);
            Release(b, e);
            Assert.AreEqual(1, clicks.Count);
            Assert.AreEqual(0, Denies, "the release that ends a hold is not a click on a disabled button");
        }

        [Test]
        public void A_press_that_began_on_a_greyed_out_button_denies_on_release_as_before()
        {
            var (b, clicks) = Open("hold='0.5' interactable='false'");
            var e = Down(b);
            _kit.Advance(0.6f);
            Release(b, e);
            Assert.AreEqual(0, clicks.Count);
            Assert.AreEqual(1, Denies);
        }

        [Test]
        public void OnHold_replays_rises_stays_full_until_the_release_then_drops()
        {
            var (b, _) = Open("hold='0.5'");
            var seen = new List<float>();
            b.OnHold.Subscribe(seen.Add);
            Assert.AreEqual(new List<float> { 0f }, seen, "replays the current value");

            var e = Down(b);
            _kit.Advance(0.25f);
            Assert.AreEqual(0.5f, b.HoldProgress, 1e-3f);
            Assert.That(seen.Skip(1), Is.Ordered.Ascending);
            _kit.Advance(0.5f);
            Assert.AreEqual(1f, seen.Last());
            Assert.AreEqual(1f, b.HoldProgress);
            var count = seen.Count;
            _kit.Advance(0.5f);
            Assert.AreEqual(count, seen.Count, "no repeats while done");
            Release(b, e);
            Assert.AreEqual(0f, seen.Last());
            Assert.AreEqual(0f, b.HoldProgress);
        }

        [Test]
        public void A_cancel_drops_OnHold_to_zero_at_once()
        {
            var (b, _) = Open("hold='0.5'");
            var e = Down(b);
            _kit.Advance(0.2f);
            Exit(b, e);
            Assert.AreEqual(0f, b.HoldProgress);
        }

        [Test]
        public void A_grey_out_inside_one_frame_does_not_void_but_one_that_lasts_a_frame_does()
        {
            var (b, clicks) = Open("hold='0.5'");
            var e = Down(b);
            _kit.Advance(0.1f);
            b.Interactable = false;
            b.Interactable = true;   // a refresh that greys everything out, then restores
            _kit.Advance(0.5f);
            Assert.AreEqual(1, clicks.Count, "a flicker inside one frame does not interrupt the hold");
            Release(b, e);

            e = Down(b);
            _kit.Advance(0.1f);
            b.Interactable = false;
            _kit.Advance(0.05f);
            b.Interactable = true;
            _kit.Advance(1f);
            Assert.AreEqual(1, clicks.Count, "voided, and latched until the finger lifts");
            Release(b, e);
            e = Down(b);
            _kit.Advance(0.6f);
            Assert.AreEqual(2, clicks.Count);
            Release(b, e);
        }

        [Test]
        public void After_the_hold_fired_a_grey_out_and_back_does_not_restart_it()
        {
            var (b, clicks) = Open("hold='0.5'");
            Down(b);
            _kit.Advance(0.6f);
            b.Interactable = false;
            _kit.Advance(0.1f);
            b.Interactable = true;   // uGUI reports Pressed again: the finger never lifted
            _kit.Advance(1f);
            Assert.AreEqual(1, clicks.Count);
        }

        [Test]
        public void A_press_on_a_greyed_out_button_does_not_start_when_the_button_turns_on()
        {
            var (b, clicks) = Open("hold='0.5' interactable='false'");
            Down(b);
            b.Interactable = true;
            _kit.Advance(1f);
            Assert.AreEqual(0, clicks.Count);
        }

        [Test]
        public void Changing_Hold_mid_round_voids_it()
        {
            var (b, clicks) = Open("hold='0.5'");
            Down(b);
            _kit.Advance(0.1f);
            b.Hold = 1f;
            _kit.Advance(2f);
            Assert.AreEqual(0, clicks.Count);
        }

        [Test]
        public void Sliding_off_cancels_and_sliding_back_does_not_restart()
        {
            var (b, clicks) = Open("hold='0.5'");
            var e = Down(b);
            _kit.Advance(0.1f);
            Exit(b, e);
            ExecuteEnter(b, e);
            _kit.Advance(1f);
            Assert.AreEqual(0, clicks.Count);
        }

        [Test]
        public void A_release_outside_or_after_a_scroll_took_the_press_cancels()
        {
            var (b, clicks) = Open("hold='0.5'");
            var e = Down(b);
            _kit.Advance(0.1f);
            e.dragging = true;   // a parent ScrollRect took the press: uGUI sends the button an up
            UpOnly(b, e);
            _kit.Advance(1f);
            Assert.AreEqual(0, clicks.Count);
            Assert.AreEqual(0f, b.HoldProgress);
        }

        [Test]
        public void Another_finger_does_not_touch_the_round()
        {
            var (b, clicks) = Open("hold='0.5'");
            var first = Down(b, 0);
            _kit.Advance(0.1f);
            var second = Down(b, 1);
            Release(b, second);
            _kit.Advance(0.5f);
            Assert.AreEqual(1, clicks.Count, "the round follows the finger that started it");
            Release(b, first);
        }

        [Test]
        public void A_right_click_does_not_start()
        {
            var (b, clicks) = Open("hold='0.5'");
            var e = Pointer(b);
            e.button = UnityEngine.EventSystems.PointerEventData.InputButton.Right;
            UnityEngine.EventSystems.ExecuteEvents.Execute(b.GameObject, e, UnityEngine.EventSystems.ExecuteEvents.pointerDownHandler);
            _kit.Advance(1f);
            Assert.AreEqual(0, clicks.Count);
            Assert.AreEqual(0f, b.HoldProgress);
        }

        [Test]
        public void Hold_written_from_code_survives_a_ReSolve_and_an_untouched_one_follows_its_variant()
        {
            var s = OpenScreen("<Btn id='a' hold='0.5' hold.v='0'>A</Btn><Btn id='b' hold='0.5' hold.v='0'>B</Btn>");
            var a = s.Get<Btn>("a");
            var b = s.Get<Btn>("b");
            UI.Variants.Set("v", true);
            Assert.AreEqual(0f, a.Hold, "untouched: follows hold.v");
            UI.Variants.Set("v", false);
            Assert.AreEqual(0.5f, a.Hold, 1e-5f);

            b.Hold = 0.8f;
            UI.Variants.Set("v", true);
            Assert.AreEqual(0.8f, b.Hold, 1e-5f, "written by code: the ReSolve does not replay the XML value");
        }

        [Test]
        public void True_takes_the_settings_default()
        {
            var settings = ScriptableObject.CreateInstance<PromptUGUISettings>();
            settings.holdDuration = 0.8f;
            PromptUGUISettings.FinderForTests = () => new[] { settings };
            PromptUGUISettings.ResetInstanceCache();
            try
            {
                var (b, _) = Open("hold='true'");
                Assert.AreEqual(0.8f, b.Hold, 1e-5f);
                Assert.AreEqual(0.8f, Btn.DefaultHold, 1e-5f);

                settings.holdDuration = 0.01f;
                Assert.AreEqual(0.05f, Btn.DefaultHold, 1e-5f, "below 0.05 counts as 0.05");
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void Without_settings_the_default_is_six_tenths()
        {
            PromptUGUISettings.FinderForTests = () => new PromptUGUISettings[0];
            PromptUGUISettings.ResetInstanceCache();
            Assert.AreEqual(0.6f, Btn.DefaultHold, 1e-5f);
        }

        [Test]
        public void A_bad_value_warns_and_keeps_the_previous_one()
        {
            var (b, _) = Open("hold='0.5'");
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning,
                new System.Text.RegularExpressions.Regex("PUI-HOLD-VALUE"));
            b.HoldAttr = "auto";
            Assert.AreEqual(0.5f, b.Hold, 1e-5f);
        }

        [Test]
        public void A_plain_Btn_still_clicks_on_release_and_carries_nothing_new()
        {
            var (b, clicks) = Open("");
            var children = b.GameObject.transform.childCount;
            var e = Down(b);
            Release(b, e);
            Assert.AreEqual(1, clicks.Count);
            Assert.AreEqual(0f, b.Hold);
            Assert.AreEqual(0f, b.HoldProgress);
            Assert.AreEqual(children, b.GameObject.transform.childCount, "no fill layer on a plain button");
            Assert.IsFalse(b.GameObject.transform.Find("__HoldFill"));
        }

        [Test]
        public void Hold_zero_is_a_plain_button()
        {
            var (b, clicks) = Open("hold='0'");
            var e = Down(b);
            Release(b, e);
            Assert.AreEqual(1, clicks.Count);
        }

        private static void ExecuteEnter(Btn b, UnityEngine.EventSystems.PointerEventData e) =>
            UnityEngine.EventSystems.ExecuteEvents.Execute(b.GameObject, e,
                UnityEngine.EventSystems.ExecuteEvents.pointerEnterHandler);
    }
}
