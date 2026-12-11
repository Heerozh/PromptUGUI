using System;
using System.Collections.Generic;
using LitMotion;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// The default "picked up" look — a 1.03 scale eased in over 0.12s and eased back out on release —
    /// for a lifted thing that has no <c>on="lift"</c> hook of its own (spec 2026-09-16 §4.3, shared with
    /// drag-and-drop 2026-11-16 §5.4). Relative to the scale the thing had when it was lifted, so an
    /// authored <c>scale</c> is never flattened to 1.
    ///
    /// <para>One instance per driver, reused across sessions. A new lift while the previous one is still
    /// easing back first lands that tween on its destination — its target's base must not be read
    /// mid-way, and a tween left behind on another row would stop wherever it was cut off.</para>
    /// </summary>
    [NoAutoStaticsCleanup]
    internal sealed class LiftLook
    {
        internal const float Scale = 1.03f;
        internal const float Duration = 0.12f;

        // The looks easing right now, so that a virtual list recycling a row can land the one in it first
        // (spec 2026-12-12-virtual-list-drag §5.6). A handful at most: a look eases for 0.12s.
        private static readonly List<LiftLook> s_easing = new();

        private RectTransform _rt;
        private Vector3 _base;
        private bool _on;
        private MotionHandle _tween;
        private Vector3 _tweenTo;
        private Action _eased;

        internal bool IsOn => _on;

        internal static int EasingCount => s_easing.Count;

        /// <summary>Every look easing inside <paramref name="root"/> ends on its destination now.</summary>
        internal static void SettleUnder(Transform root)
        {
            if (root == null) return;
            for (var i = s_easing.Count - 1; i >= 0; i--)
            {
                if (i >= s_easing.Count) continue;
                var look = s_easing[i];
                if (look._rt == null)
                {
                    s_easing.RemoveAt(i);
                    continue;
                }
                if (look._rt.IsChildOf(root)) look.Settle();
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => s_easing.Clear();

        internal void Apply(RectTransform rt)
        {
            Settle();
            _rt = rt;
            _base = rt.localScale;
            _on = true;
            TweenTo(new Vector3(_base.x * Scale, _base.y * Scale, _base.z));
        }

        /// <summary>Back to the scale it was lifted at — eased, or at once (a cancel restores instantly).</summary>
        internal void Undo(bool instant)
        {
            if (!_on) return;
            _on = false;
            if (_rt == null) return;
            if (instant)
            {
                Kill();
                _rt.localScale = _base;
                return;
            }
            TweenTo(_base);
        }

        /// <summary>A running tween ends on its destination now.</summary>
        internal void Settle()
        {
            s_easing.Remove(this);
            if (!_tween.IsActive()) return;
            _tween.TryCancel();
            if (_rt != null) _rt.localScale = _tweenTo;
        }

        internal void Kill()
        {
            s_easing.Remove(this);
            if (_tween.IsActive()) _tween.TryCancel();
        }

        private void TweenTo(Vector3 target)
        {
            Kill();
            _tweenTo = target;
            if (!UnityEngine.Application.isPlaying)
            {
                _rt.localScale = target;
                return;
            }
            _eased ??= () => s_easing.Remove(this);
            _tween = LMotion.Create(_rt.localScale, target, Duration)
                .WithEase(Ease.OutCubic)
                .WithScheduler(MotionScheduler.UpdateIgnoreTimeScale)
                .WithOnComplete(_eased)
                .Bind(_rt, static (v, r) => { if (r != null) r.localScale = v; });
            s_easing.Add(this);
        }
    }
}
