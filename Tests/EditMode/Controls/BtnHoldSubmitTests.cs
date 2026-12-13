using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using R3;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using static PromptUGUI.Tests.EditMode.Controls.SfxTestKit;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>A hold started by the Submit key (spec 2026-12-13-btn-hold §7, HOLD-D21).</summary>
    public class BtnHoldSubmitTests
    {
        private HoldTestKit _kit;
        private List<SfxCue> _cues;
        private bool _held;
        private GameObject _ownEs;

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            _cues = Record();
            _kit = new HoldTestKit();
            _held = true;
            UI.Navigation.SubmitHeldProbe = () => _held;
            if (Object.FindAnyObjectByType<EventSystem>() == null)
                _ownEs = new GameObject("EventSystem", typeof(EventSystem));
        }

        [TearDown]
        public void TearDown()
        {
            UI.ResetForTests();
            if (_ownEs != null) Object.DestroyImmediate(_ownEs);
        }

        private static EventSystem Es() => Object.FindAnyObjectByType<EventSystem>();

        private static (Btn btn, List<int> clicks) Open(string attrs)
        {
            var s = OpenScreen($"<Btn id='b' {attrs}>Go</Btn>");
            var btn = s.Get<Btn>("b");
            var clicks = new List<int>();
            btn.OnClick.Subscribe(_ => clicks.Add(1)).AddTo(s);
            return (btn, clicks);
        }

        private static InteractState StateOf(Btn b) => b.GameObject.GetComponent<PuiButton>().Current;

        [Test]
        public void Submit_charges_while_the_key_is_down_and_clicks_when_full()
        {
            var (b, clicks) = Open("hold='0.5'");
            Submit(b.GameObject);
            Assert.AreEqual(0, clicks.Count, "Submit no longer clicks at once");
            Assert.AreEqual(InteractState.Pressed, StateOf(b), "pressed for as long as the key is down");
            _kit.Advance(0.3f);
            Assert.AreEqual(InteractState.Pressed, StateOf(b), "not just one fade");
            _kit.Advance(0.3f);
            Assert.AreEqual(1, clicks.Count);
            Assert.AreEqual(InteractState.Pressed, StateOf(b), "still down after it fired");

            _held = false;
            _kit.Advance(0.05f);
            Assert.AreNotEqual(InteractState.Pressed, StateOf(b));
            Assert.AreEqual(0f, b.HoldProgress);
            Assert.AreEqual(1, clicks.Count);
        }

        [Test]
        public void Letting_go_early_is_a_short_press()
        {
            var (b, clicks) = Open("hold='0.5'");
            var shorts = 0;
            b.OnHoldShort.Subscribe(_ => shorts++);
            Submit(b.GameObject);
            _kit.Advance(0.1f);
            _held = false;
            _kit.Advance(0.05f);
            Assert.AreEqual(0, clicks.Count);
            Assert.AreEqual(1, shorts);
            Assert.AreEqual("[btn.hold→btn.hold, btn.hold-cancel→btn.hold-cancel]", Describe(_cues));
        }

        [Test]
        public void Moving_the_focus_away_voids_it()
        {
            var (b, clicks) = Open("hold='0.5'");
            Es().SetSelectedGameObject(b.GameObject);
            Submit(b.GameObject);
            _kit.Advance(0.1f);
            Es().SetSelectedGameObject(null);
            _kit.Advance(1f);
            Assert.AreEqual(0, clicks.Count);
            Assert.AreEqual(1, _cues.Count(c => c.Action == "hold-cancel"));
        }

        [Test]
        public void A_key_still_held_from_an_earlier_press_starts_nothing_without_a_new_Submit()
        {
            var (b, clicks) = Open("hold='0.5'");
            Submit(b.GameObject);
            _kit.Advance(0.6f);
            Assert.AreEqual(1, clicks.Count);
            Submit(b.GameObject);   // a repeat while done: ignored
            _kit.Advance(1f);
            Assert.AreEqual(1, clicks.Count);
        }

        [Test]
        public void The_Submit_that_only_wakes_the_cursor_starts_nothing()
        {
            var (b, clicks) = Open("hold='0.5'");
            UI.UseGamepadNavigation();
            UI.Navigation.Mode = UI.Navigation.NavMode.Pointer;
            Submit(b.GameObject);
            _kit.Advance(1f);
            Assert.AreEqual(0, clicks.Count);
            Assert.IsEmpty(_cues);
            Assert.AreEqual(UI.Navigation.NavMode.Directional, UI.Navigation.Mode);
        }

        [Test]
        public void Submit_on_a_greyed_out_hold_button_denies()
        {
            var (b, clicks) = Open("hold='0.5' interactable='false'");
            Submit(b.GameObject);
            _kit.Advance(1f);
            Assert.AreEqual(0, clicks.Count);
            Assert.AreEqual("[btn.deny→btn.deny]", Describe(_cues));
        }

        [Test]
        public void When_nothing_can_read_the_key_Submit_starts_nothing_and_warns_once()
        {
            UI.Navigation.SubmitHeldProbe = null;
            Assume.That(EventSystem.current, Is.Null, "EditMode normally has no current EventSystem, hence no input module to read");
            var (b, clicks) = Open("hold='0.5'");
            LogAssert.Expect(LogType.Warning, new Regex("SubmitHeldProbe"));
            Submit(b.GameObject);
            Submit(b.GameObject);
            _kit.Advance(1f);
            Assert.AreEqual(0, clicks.Count);
            Assert.IsEmpty(_cues);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void A_plain_Btn_still_clicks_on_Submit()
        {
            var (b, clicks) = Open("");
            Submit(b.GameObject);
            Assert.AreEqual(1, clicks.Count);
        }
    }
}
