using System;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>Where a hold is (spec 2026-12-13-btn-hold §5.2).</summary>
    internal enum HoldPhase
    {
        /// <summary>No tracked press.</summary>
        Idle,

        /// <summary>A tracked press, the timer running.</summary>
        Charging,

        /// <summary>Full: the click went out; waits for the real release.</summary>
        Done,

        /// <summary>Ended before full (slid off, voided); waits for the real release.</summary>
        Spent,
    }

    /// <summary>How a round ended before it was full (spec §5.6).</summary>
    internal enum HoldEnd
    {
        /// <summary>Released where a plain button would have clicked.</summary>
        Short,

        /// <summary>Released any other way: a scroll took the press, outside the button, a system-cancelled touch.</summary>
        Released,

        /// <summary>The pointer left the button.</summary>
        Exited,

        /// <summary>Something outside the gesture ended it (spec §6).</summary>
        Voided,
    }

    /// <summary>
    /// The hold state machine (spec 2026-12-13-btn-hold §5), free of Unity: the caller feeds it presses, releases, exits,
    /// voids and the time, and reacts to its events. One tracked pointer at a time — <see cref="SubmitPointer"/> for the
    /// Submit key. Every end latches until that pointer really lifts (HOLD-D5): a round that is done, slid off or voided
    /// cannot be restarted by uGUI re-reporting a press it still remembers.
    ///
    /// <para>The phase and progress are updated <b>before</b> an event is raised, so a handler sees the new state, and a
    /// handler may call back in (a click handler that destroys the button voids it from inside
    /// <see cref="Completed"/>).</para>
    /// </summary>
    internal sealed class HoldGesture
    {
        /// <summary>The most one tick advances (HOLD-D10): a hitch or a return from the background never completes a hold.</summary>
        internal const float MaxStep = 0.1f;

        /// <summary>The pointer id the Submit key is tracked under.</summary>
        internal const int SubmitPointer = int.MinValue;

        private float _last;

        public HoldPhase Phase { get; private set; }

        /// <summary>0..1: the share of <see cref="Duration"/> held so far; 1 once done; 0 otherwise.</summary>
        public float Progress { get; private set; }

        /// <summary>The tracked pointer while not idle.</summary>
        public int PointerId { get; private set; }

        /// <summary>The duration the round started with.</summary>
        public float Duration { get; private set; }

        /// <summary>When the round started, on the caller's clock.</summary>
        public float StartTime { get; private set; }

        /// <summary>Seconds held so far, counted with the per-tick cap.</summary>
        public float Elapsed { get; private set; }

        /// <summary>A round started.</summary>
        public event Action Started;

        /// <summary>A tick moved the progress, still below 1.</summary>
        public event Action<float> Advanced;

        /// <summary>The round is full (phase <see cref="HoldPhase.Done"/>, progress 1).</summary>
        public event Action Completed;

        /// <summary>The round ended before it was full.</summary>
        public event Action<HoldEnd> Ended;

        /// <summary>A latched round (done or spent) went back to idle: the real release, or the pointer is gone.</summary>
        public event Action Relaxed;

        /// <summary>Starts a round for <paramref name="pointerId"/>; false unless idle and <paramref name="duration"/> &gt; 0.</summary>
        public bool TryStart(int pointerId, float duration, float now)
        {
            if (Phase != HoldPhase.Idle || !(duration > 0f)) return false;
            Phase = HoldPhase.Charging;
            PointerId = pointerId;
            Duration = duration;
            StartTime = now;
            Elapsed = 0f;
            Progress = 0f;
            _last = now;
            Started?.Invoke();
            return true;
        }

        /// <summary>Advances a charging round to <paramref name="now"/>, at most <see cref="MaxStep"/> per call.</summary>
        public void Tick(float now)
        {
            if (Phase != HoldPhase.Charging) return;
            var dt = now - _last;
            _last = now;
            if (!(dt > 0f)) return;
            Elapsed += Math.Min(dt, MaxStep);
            var p = Elapsed / Duration;
            if (p >= 1f)
            {
                Phase = HoldPhase.Done;
                Progress = 1f;
                Completed?.Invoke();
                return;
            }
            if (p == Progress) return;
            Progress = p;
            Advanced?.Invoke(p);
        }

        /// <summary>
        /// The tracked pointer (or the Submit key) lifted. While charging it ends the round — <see cref="HoldEnd.Short"/>
        /// when <paramref name="asShort"/> (it would have clicked a plain button), else <see cref="HoldEnd.Released"/>; a
        /// latched round goes idle. Another pointer's release is ignored.
        /// </summary>
        public void Release(int pointerId, bool asShort)
        {
            if (Phase == HoldPhase.Idle || pointerId != PointerId) return;
            if (Phase == HoldPhase.Charging)
            {
                EndAs(asShort ? HoldEnd.Short : HoldEnd.Released, HoldPhase.Idle);
                return;
            }
            Relax();
        }

        /// <summary>The tracked pointer left the button: a charging round ends and latches (sliding back does not restart it).</summary>
        public void Exit(int pointerId)
        {
            if (Phase != HoldPhase.Charging || pointerId != PointerId) return;
            EndAs(HoldEnd.Exited, HoldPhase.Spent);
        }

        /// <summary>
        /// Something outside the gesture ended it (spec §6). A charging round ends — latched, or idle when
        /// <paramref name="pointerGone"/> (the button went inactive or away, the touch was taken, the app lost focus). A
        /// latched round stays latched unless the pointer is gone: greying a button out after it fired is not a release.
        /// </summary>
        public void Void(bool pointerGone)
        {
            switch (Phase)
            {
                case HoldPhase.Charging:
                    EndAs(HoldEnd.Voided, pointerGone ? HoldPhase.Idle : HoldPhase.Spent);
                    break;
                case HoldPhase.Done:
                case HoldPhase.Spent:
                    if (pointerGone) Relax();
                    break;
            }
        }

        /// <summary>Back to idle without a word (test isolation).</summary>
        public void Clear()
        {
            Phase = HoldPhase.Idle;
            Progress = 0f;
            Elapsed = 0f;
        }

        private void EndAs(HoldEnd reason, HoldPhase next)
        {
            Phase = next;
            Progress = 0f;
            Ended?.Invoke(reason);
        }

        private void Relax()
        {
            Phase = HoldPhase.Idle;
            Progress = 0f;
            Relaxed?.Invoke();
        }
    }
}
