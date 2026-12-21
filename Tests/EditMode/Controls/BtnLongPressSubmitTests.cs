using System.Collections.Generic;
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
    /// <summary>A long press by the Submit key (spec 2026-12-22-btn-long-press LP-D9).</summary>
    public class BtnLongPressSubmitTests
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

        private static InteractState StateOf(Btn b) => b.GameObject.GetComponent<PuiButton>().Current;

        [Test]
        public void Letting_go_early_clicks_on_the_key_up()
        {
            var (b, n) = Open("longPress='0.5'");
            Submit(b.GameObject);
            Assert.AreEqual(0, n.Clicks, "no click on the key down");
            Assert.AreEqual(InteractState.Pressed, StateOf(b), "pressed while the key is down");
            _kit.Advance(0.2f);
            _held = false;
            _kit.Advance(0.05f);
            Assert.AreEqual(1, n.Clicks);
            Assert.AreEqual(0, n.Longs);
            Assert.AreEqual("[btn.click→btn.click]", Describe(_cues));
            Assert.AreNotEqual(InteractState.Pressed, StateOf(b));
        }

        [Test]
        public void Holding_the_key_long_presses_and_the_key_up_does_not_click()
        {
            var (b, n) = Open("longPress='0.5'");
            Submit(b.GameObject);
            _kit.Advance(0.6f);
            Assert.AreEqual(1, n.Longs);
            Assert.AreEqual(0, n.Clicks);
            _held = false;
            _kit.Advance(0.05f);
            Assert.AreEqual(0, n.Clicks);
            Assert.AreEqual("[btn.long-press→btn.long-press]", Describe(_cues));
        }

        [Test]
        public void Moving_the_focus_away_voids_it_without_a_click()
        {
            var (b, n) = Open("longPress='0.5'");
            Submit(b.GameObject);
            _kit.Advance(0.2f);
            ExecuteEvents.Execute(b.GameObject, new BaseEventData(EventSystem.current), ExecuteEvents.deselectHandler);
            _held = false;
            _kit.Advance(0.6f);
            Assert.AreEqual(0, n.Clicks);
            Assert.AreEqual(0, n.Longs);
        }

        [Test]
        public void When_nothing_can_read_the_key_Submit_clicks_at_once_and_warns_once()
        {
            UI.Navigation.SubmitHeldProbe = null;
            Assume.That(EventSystem.current, Is.Null, "EditMode normally has no current EventSystem, hence no input module to read");
            var (b, n) = Open("longPress='0.5'");
            LogAssert.Expect(LogType.Warning, new Regex("SubmitHeldProbe"));
            Submit(b.GameObject);
            Submit(b.GameObject);
            Assert.AreEqual(2, n.Clicks, "the main action stays available");
            Assert.AreEqual(0, n.Longs);
            LogAssert.NoUnexpectedReceived();
        }
    }
}
