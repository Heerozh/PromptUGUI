using System.Collections.Generic;
using NUnit.Framework;
using PromptUGUI.Controls.Internal;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>The pure hold state machine (spec 2026-12-13-btn-hold §5): phases, timing, ends, the latch.</summary>
    public class HoldGestureTests
    {
        private HoldGesture _g;
        private List<string> _log;

        [SetUp]
        public void SetUp()
        {
            _g = new HoldGesture();
            _log = new List<string>();
            _g.Started += () => _log.Add("started");
            _g.Advanced += p => _log.Add($"advanced {p:0.00}");
            _g.Completed += () => _log.Add("completed");
            _g.Ended += r => _log.Add("ended " + r);
            _g.Relaxed += () => _log.Add("relaxed");
        }

        [Test]
        public void Starts_only_from_idle_and_reports_it()
        {
            Assert.IsTrue(_g.TryStart(1, 1f, 0f));
            Assert.AreEqual(HoldPhase.Charging, _g.Phase);
            Assert.AreEqual(1, _g.PointerId);
            Assert.IsFalse(_g.TryStart(2, 1f, 0f), "a second press while charging does not start another round");
            CollectionAssert.AreEqual(new[] { "started" }, _log);
        }

        [Test]
        public void A_duration_of_zero_never_starts()
        {
            Assert.IsFalse(_g.TryStart(1, 0f, 0f));
            Assert.AreEqual(HoldPhase.Idle, _g.Phase);
            Assert.IsEmpty(_log);
        }

        [Test]
        public void Ticks_advance_and_completion_fires_once()
        {
            _g.TryStart(1, 0.5f, 0f);
            _g.Tick(0.1f);
            _g.Tick(0.2f);
            Assert.AreEqual(0.4f, _g.Progress, 1e-4f);
            _g.Tick(0.3f);
            _g.Tick(0.4f);
            _g.Tick(0.5f);
            Assert.AreEqual(HoldPhase.Done, _g.Phase);
            Assert.AreEqual(1f, _g.Progress);
            _g.Tick(0.6f);
            _g.Tick(0.7f);
            CollectionAssert.AreEqual(new[]
            {
                "started", "advanced 0.20", "advanced 0.40", "advanced 0.60", "advanced 0.80", "completed",
            }, _log, "no Advanced(1): the completion itself reports the full value");
        }

        [Test]
        public void One_frame_advances_at_most_a_tenth_of_a_second()
        {
            _g.TryStart(1, 1f, 0f);
            _g.Tick(10f);
            Assert.AreEqual(0.1f, _g.Progress, 1e-4f, "a hitch or a return from the background does not complete it");
            Assert.AreEqual(HoldPhase.Charging, _g.Phase);
        }

        [Test]
        public void Done_waits_for_the_same_pointer_to_lift()
        {
            _g.TryStart(1, 0.1f, 0f);
            _g.Tick(0.1f);
            Assert.AreEqual(HoldPhase.Done, _g.Phase);

            _g.Release(2, asShort: true);
            Assert.AreEqual(HoldPhase.Done, _g.Phase, "another finger lifting is not the release");
            Assert.IsFalse(_g.TryStart(1, 0.1f, 0.2f), "latched until the real release");

            _g.Release(1, asShort: true);
            Assert.AreEqual(HoldPhase.Idle, _g.Phase);
            Assert.AreEqual(0f, _g.Progress);
            CollectionAssert.AreEqual(new[] { "started", "completed", "relaxed" }, _log);
            Assert.IsTrue(_g.TryStart(1, 0.1f, 0.3f), "a fresh press starts a new round");
        }

        [Test]
        public void A_short_release_ends_it_and_goes_idle()
        {
            _g.TryStart(1, 1f, 0f);
            _g.Tick(0.1f);
            _g.Release(1, asShort: true);
            Assert.AreEqual(HoldPhase.Idle, _g.Phase);
            Assert.AreEqual(0f, _g.Progress);
            CollectionAssert.AreEqual(new[] { "started", "advanced 0.10", "ended Short" }, _log);
        }

        [Test]
        public void A_release_that_would_not_click_ends_it_as_released()
        {
            _g.TryStart(1, 1f, 0f);
            _g.Release(1, asShort: false);
            Assert.AreEqual(HoldPhase.Idle, _g.Phase);
            CollectionAssert.AreEqual(new[] { "started", "ended Released" }, _log);
        }

        [Test]
        public void Sliding_off_cancels_and_sliding_back_does_not_restart()
        {
            _g.TryStart(1, 1f, 0f);
            _g.Tick(0.1f);
            _g.Exit(1);
            Assert.AreEqual(HoldPhase.Spent, _g.Phase);
            Assert.AreEqual(0f, _g.Progress);
            _g.Tick(0.2f);
            _g.Exit(1);
            Assert.IsFalse(_g.TryStart(1, 1f, 0.3f));
            _g.Release(1, asShort: true);
            Assert.AreEqual(HoldPhase.Idle, _g.Phase);
            CollectionAssert.AreEqual(new[] { "started", "advanced 0.10", "ended Exited", "relaxed" }, _log);
        }

        [Test]
        public void Voiding_while_charging_waits_for_the_release_unless_the_pointer_is_gone()
        {
            _g.TryStart(1, 1f, 0f);
            _g.Void(pointerGone: false);
            Assert.AreEqual(HoldPhase.Spent, _g.Phase);
            _g.Release(1, asShort: true);
            Assert.AreEqual(HoldPhase.Idle, _g.Phase);

            _g.TryStart(1, 1f, 1f);
            _g.Void(pointerGone: true);
            Assert.AreEqual(HoldPhase.Idle, _g.Phase);
            CollectionAssert.AreEqual(new[]
            {
                "started", "ended Voided", "relaxed", "started", "ended Voided",
            }, _log);
        }

        [Test]
        public void Voiding_after_done_keeps_the_latch_unless_the_pointer_is_gone()
        {
            _g.TryStart(1, 0.1f, 0f);
            _g.Tick(0.1f);
            _g.Void(pointerGone: false);
            Assert.AreEqual(HoldPhase.Done, _g.Phase, "greying out after the hold fired is not a release");
            _g.Void(pointerGone: true);
            Assert.AreEqual(HoldPhase.Idle, _g.Phase);
            CollectionAssert.AreEqual(new[] { "started", "completed", "relaxed" }, _log);
        }

        [Test]
        public void Other_pointers_do_not_touch_the_round()
        {
            _g.TryStart(1, 1f, 0f);
            _g.Exit(2);
            _g.Release(2, asShort: true);
            _g.Tick(0.1f);
            Assert.AreEqual(HoldPhase.Charging, _g.Phase);
            Assert.AreEqual(0.1f, _g.Progress, 1e-4f);
        }

        [Test]
        public void Clear_goes_idle_silently()
        {
            _g.TryStart(1, 1f, 0f);
            _g.Tick(0.1f);
            _log.Clear();
            _g.Clear();
            Assert.AreEqual(HoldPhase.Idle, _g.Phase);
            Assert.AreEqual(0f, _g.Progress);
            Assert.IsEmpty(_log);
        }

        [Test]
        public void Reentrant_calls_from_the_handlers_are_safe()
        {
            var g = new HoldGesture();
            var ends = new List<HoldEnd>();
            g.Completed += () => g.Void(pointerGone: true);   // the click handler destroys the button
            g.Started += () => { };
            g.Ended += ends.Add;
            g.TryStart(1, 0.1f, 0f);
            g.Tick(0.1f);
            Assert.AreEqual(HoldPhase.Idle, g.Phase);
            Assert.IsEmpty(ends, "a completed round has no end");

            var g2 = new HoldGesture();
            g2.Started += () => g2.Void(pointerGone: false);   // a cue handler greys the button out
            Assert.IsTrue(g2.TryStart(1, 1f, 0f));
            Assert.AreEqual(HoldPhase.Spent, g2.Phase);
        }

        [Test]
        public void Elapsed_time_and_start_time_are_exposed_for_the_shake()
        {
            _g.TryStart(1, 1f, 5f);
            Assert.AreEqual(5f, _g.StartTime);
            _g.Tick(5.05f);
            Assert.AreEqual(0.05f, _g.Elapsed, 1e-4f);
        }
    }
}
