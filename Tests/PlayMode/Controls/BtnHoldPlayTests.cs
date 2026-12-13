using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using R3;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using Screen = PromptUGUI.Application.Screen;   // disambiguates UnityEngine.Screen

namespace PromptUGUI.Tests.PlayMode.Controls
{
    /// <summary>
    /// A hold on real frames (spec 2026-12-13-btn-hold §5, §10): the registry's runner advances it on unscaled time, so a
    /// paused game still confirms; and a Screen that starts closing mid-hold — closing for as long as its exit plays —
    /// still reports the end of the charge.
    /// </summary>
    public class BtnHoldPlayTests
    {
        private const string Header = "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'><Screen name='S'>";
        private const string Footer = "</Screen></PromptUGUI>";

        private float _savedTimeScale;

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            _savedTimeScale = Time.timeScale;
        }

        [TearDown]
        public void TearDown()
        {
            Time.timeScale = _savedTimeScale;
            UI.ResetForTests();
        }

        private static Screen Open(string body)
        {
            UI.LoadDocument("t", Header + body + Footer);
            return UI.Open("S");
        }

        private static PointerEventData Down(Btn b)
        {
            var e = new PointerEventData(EventSystem.current)
            {
                button = PointerEventData.InputButton.Left,
                pointerId = -1,
                eligibleForClick = true,
            };
            e.pointerCurrentRaycast = new RaycastResult { gameObject = b.GameObject };
            e.pointerPress = b.GameObject;
            ExecuteEvents.Execute(b.GameObject, e, ExecuteEvents.pointerDownHandler);
            return e;
        }

        private static void Release(Btn b, PointerEventData e)
        {
            ExecuteEvents.Execute(b.GameObject, e, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(b.GameObject, e, ExecuteEvents.pointerClickHandler);
        }

        [UnityTest]
        public IEnumerator A_hold_completes_on_real_frames_while_the_game_is_paused()
        {
            var b = Open("<Btn id='b' hold='0.2' size='160x48'>Go</Btn>").Get<Btn>("b");
            var clicks = 0;
            b.OnClick.Subscribe(_ => clicks++);
            Time.timeScale = 0f;

            var e = Down(b);
            yield return new WaitForSecondsRealtime(0.08f);
            Assert.That(b.HoldProgress, Is.GreaterThan(0f).And.LessThan(1f), "advancing frame by frame");
            Assert.AreEqual(0, clicks);

            yield return new WaitForSecondsRealtime(0.3f);
            Assert.AreEqual(1, clicks, "unscaled time: a pause menu's button still confirms");
            Assert.AreEqual(1f, b.HoldProgress, "full until the release");

            Release(b, e);
            Assert.AreEqual(1, clicks, "the release does not click again");
            Assert.AreEqual(0f, b.HoldProgress);
        }

        [UnityTest]
        public IEnumerator A_Screen_that_starts_closing_mid_hold_still_reports_the_end_of_the_charge()
        {
            var screen = Open(
                "<Animation id='a' on='close' fade='1:0' duration='0.3s' easing='linear'>" +
                "<Btn id='b' hold='1' size='160x48'>Go</Btn></Animation>");
            var b = screen.Get<Btn>("b");
            var cues = new List<SfxCue>();
            UI.Sfx.OnCue.Subscribe(c =>
            {
                if (c.Kind == "btn") cues.Add(c);
            });

            var e = Down(b);
            yield return null;
            yield return null;
            Assert.AreEqual(1, cues.Count, "the charge began");
            Assert.AreEqual("hold", cues[0].Action);

            UI.Close("S");
            Assert.IsTrue(screen.IsClosing, "the exit plays: the Screen is closing, not gone");
            Assert.AreEqual(2, cues.Count, "a closing Screen reports no click — but a charge sound must still be told to stop");
            Assert.AreEqual("hold-cancel", cues[1].Action);

            yield return new WaitForSecondsRealtime(1.2f);
            Assert.AreEqual(2, cues.Count, "and nothing completes behind the exit");
            Assert.IsNull(screen.RootGameObject);
            _ = e;
        }

        [UnityTest]
        public IEnumerator The_runner_stops_ticking_once_nothing_holds()
        {
            var b = Open("<Btn id='b' hold='0.1' size='160x48'>Go</Btn>").Get<Btn>("b");
            var e = Down(b);
            yield return new WaitForSecondsRealtime(0.25f);
            Release(b, e);
            yield return null;
            Assert.AreEqual(0, HoldRegistry.ActiveCount, "an idle button leaves the per-frame list");
        }
    }
}
