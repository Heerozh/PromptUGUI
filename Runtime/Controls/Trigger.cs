using System;
using PromptUGUI.Controls.Internal;
using PromptUGUI.Registry;
using R3;
using UnityEngine;

namespace PromptUGUI.Controls
{
    public class Trigger : Control
    {
        private readonly Subject<Unit> _fire = new();
        public Observable<Unit> OnFire => _fire;

        // Trigger / Animation 是装饰器型 wrapper，自身无视觉。当作者没在 wrapper 上写 size 时，
        // 把唯一直接子节点的 resolved size 当作自身 native size 暴露出来——这样父
        // V/HStack 看到的是「内容尺寸」而不是 0×0 槽位 (loading-dots 类布局)。Web 端 CSS
        // 默认 box model 就是 fit-content，这里复刻同一约定。歧义场景 (0/多子节点、子节点
        // 自己也未定尺寸) 返回 null，回退到「无 LayoutElement / sizeDelta=0」的原行为。
        // ScreenInstantiator 把 ControlAttributeApplier.Apply (含 ApplyCommon → GetNativeSize)
        // 放在子树递归之后，所以这里读到的 child.sizeDelta 已是子节点 ApplyCommon 算出的最终值。
        public override Vector2? GetNativeSize()
        {
            if (Children.Count != 1) return null;
            var child = Children[0] as Control;
            if (child == null) return null;

            var native = child.GetNativeSize();
            if (native.HasValue) return native;

            var sd = child.RectTransform.sizeDelta;
            if (sd.x <= 0f || sd.y <= 0f) return null;
            return sd;
        }

        private protected TriggerSpec _spec;
        private protected IDisposable _sourceSub;
        private bool _subscribed;

        [UIAttr("on"), Preserve]
        public string On { set => _spec = TriggerSpec.Parse(value); }

        internal Internal.TriggerKind TriggerKind => _spec?.Kind ?? Internal.TriggerKind.Open;

        internal override void OnAfterApply()
        {
            if (_subscribed) return;
            _subscribed = true;
            _spec ??= new TriggerSpec { Kind = TriggerKind.Open };
            // In a subtree built at runtime, an @id may name a sibling that does not exist yet: wait for
            // the build to finish (spec 2026-10-19 §5.6). Errors still surface from that same build.
            if (ReferencesById && PromptUGUI.Application.ScreenInstantiator.IsBuilding)
            {
                var node = SourceNode;
                PromptUGUI.Application.ScreenInstantiator.DeferAfterBuild(() =>
                {
                    try
                    {
                        InitTriggerSubscription();
                    }
                    catch (Exception ex) when (!(ex is PromptUGUI.Parser.ParseException))
                    {
                        throw PromptUGUI.Application.ControlAttributeApplier.WrapForNode(node, ex);
                    }
                });
                return;
            }
            InitTriggerSubscription();
        }

        /// <summary>Whether this trigger names its source by id (<c>on="…@id"</c>, or a reverse-on that does).</summary>
        private protected virtual bool ReferencesById => _spec?.SourceId != null;

        protected virtual void InitTriggerSubscription()
        {
            _sourceSub = SubscribeSpec(_spec, Fire, OnTriggerFiredInitial, () => OnStateEstablished(reverse: false));
        }

        /// <summary>
        /// What a <c>ready</c> / <c>cooling</c> trigger does for the state its <c>&lt;Cooldown&gt;</c>
        /// is found in as the Screen opens (spec 2026-10-13 §4.3). Unlike <c>checked</c>, a plain
        /// <c>&lt;Trigger&gt;</c> stays SILENT: what hangs on a ready trigger's <c>OnFire</c> is a
        /// "skill ready" sound or burst, and replaying it would sound every time the skill bar opens —
        /// and disagree with <c>Cooldown.OnReady</c>, which only reports real flips.
        /// <c>&lt;Animation&gt;</c> overrides it to land on its end state, so a
        /// <c>reverse-on="cooling"</c> pair still rests on the right side.
        /// </summary>
        private protected virtual void OnStateEstablished(bool reverse) { }

        /// <summary>
        /// What a <c>checked</c> / <c>unchecked</c> trigger does when the control is ALREADY in that
        /// state as the Screen opens. Firing normally is right for a <c>&lt;Trigger&gt;</c>;
        /// <c>&lt;Animation&gt;</c> overrides it to establish the end state without animating —
        /// a header authored <c>isOn="true"</c> must not spin its chevron on frame 1 (FND-D10).
        /// </summary>
        protected virtual void OnTriggerFiredInitial() => Fire();

        /// <summary>Raises <see cref="OnFire"/> without running <see cref="OnTriggerFired"/>.</summary>
        private protected void RaiseFireOnly() => _fire.OnNext(Unit.Default);

        /// <summary>
        /// Wires one <see cref="TriggerSpec"/> to one callback and hands back the subscription.
        /// Factored out of <see cref="InitTriggerSubscription"/> so <c>&lt;Animation&gt;</c> can
        /// subscribe a second spec — its <c>reverse-on=</c> — through exactly the same resolution
        /// rules (spec 2026-08-31-hug-reveal-flip-checked-design §2.4.6).
        /// </summary>
        private protected IDisposable SubscribeSpec(TriggerSpec spec, Action onFire, Action onInitial = null,
                                                    Action onEstablish = null)
        {
            onInitial ??= onFire;
            switch (spec.Kind)
            {
                case TriggerKind.Ready:
                case TriggerKind.Cooling:
                    {
                        // Persistent like checked, resolved to the nearest <Cooldown> (§5.8). The state
                        // found at open — or reached while the Screen is still opening, since a value=
                        // attribute is applied after this subscribes — is established, never fired.
                        var cooling = spec.Kind == TriggerKind.Cooling;
                        var cooldown = Internal.TriggerSourceResolver.FindCooldown(this, spec.SourceId);
                        if (cooldown.IsCooling == cooling) onEstablish?.Invoke();
                        var stream = cooling ? cooldown.OnCooling : cooldown.OnReady;
                        return stream.Subscribe(_ =>
                        {
                            if (PromptUGUI.Application.UI.OwnerScreenOf(this)?.IsOpening == true) onEstablish?.Invoke();
                            else onFire();
                        });
                    }
                case TriggerKind.Checked:
                case TriggerKind.Unchecked:
                    {
                        // Persistent state, not the transient state-* machine: hovering a checked
                        // Toggle must not take the block away (FND §4.4).
                        var want = spec.Kind == TriggerKind.Checked;
                        var toggle = Internal.TriggerSourceResolver.FindToggleSource(this, spec.SourceId);
                        if (toggle.IsOn == want) onInitial();
                        return toggle.OnValueChanged.Subscribe(v =>
                        {
                            if (v != want) return;
                            // A control's isOn= attribute is applied AFTER its children have
                            // subscribed (attributes go bottom-up), so an authored isOn="true"
                            // arrives here as an edge, not as the subscribe-time state. Anything
                            // that lands while the Screen is still opening is still "how it
                            // starts" and must establish, not animate — and so must a change code
                            // asked to make without animation (SetIsOn(on, animate: false)).
                            if (Internal.InstantState.Active
                                || PromptUGUI.Application.UI.OwnerScreenOf(this)?.IsOpening == true) onInitial();
                            else onFire();
                        });
                    }
                case TriggerKind.SortAsc:
                case TriggerKind.SortDesc:
                case TriggerKind.SortNone:
                    {
                        // A table <Column>'s sort direction (spec 2026-12-09-scrolllist-table §5.10): persistent like
                        // checked. The list's sortBy= is applied after this subscribes (attributes go bottom-up), so a
                        // change while the Screen is still opening is how it starts: established, not fired.
                        var want = Column.SortShowStateOf(spec.Kind);
                        var column = Internal.TriggerSourceResolver.FindColumn(this, spec.SourceId);
                        if (column.SortShowState == want) onInitial();
                        return column.OnSortShowState.Subscribe(s =>
                        {
                            if (s != want) return;
                            if (Internal.InstantState.Active
                                || PromptUGUI.Application.UI.OwnerScreenOf(this)?.IsOpening == true) onInitial();
                            else onFire();
                        });
                    }
                case TriggerKind.Holding:
                case TriggerKind.HoldIdle:
                    {
                        // A <Btn hold>'s round (spec 2026-12-13-btn-hold §9): persistent like ready / cooling. Idle as the
                        // Screen opens is established, never fired — no "idle" sound each time it opens.
                        var want = spec.Kind == TriggerKind.Holding;
                        var btn = Internal.TriggerSourceResolver.FindHoldSource(this, spec.SourceId);
                        if (btn.IsHolding == want) onEstablish?.Invoke();
                        return btn.OnHoldingChanged.Subscribe(holding =>
                        {
                            if (holding == want) onFire();
                        });
                    }
                case TriggerKind.HoldDone:
                case TriggerKind.HoldCancel:
                case TriggerKind.HoldShort:
                    {
                        var btn = Internal.TriggerSourceResolver.FindHoldSource(this, spec.SourceId);
                        var stream = spec.Kind switch
                        {
                            TriggerKind.HoldDone => btn.OnHoldDone,
                            TriggerKind.HoldCancel => btn.OnHoldCancel,
                            _ => btn.OnHoldShort,
                        };
                        return stream.Subscribe(_ => onFire());
                    }
                case TriggerKind.Open:
                case TriggerKind.Loop:
                    onFire();
                    return null;
                case TriggerKind.Click:
                    {
                        var btn = Internal.TriggerSourceResolver.FindBtn(this, spec.SourceId);
                        return btn.OnClick.Subscribe(_ => onFire());
                    }
                case TriggerKind.HoverEnter:
                case TriggerKind.HoverExit:
                case TriggerKind.Press:
                    {
                        var src = Internal.TriggerSourceResolver.FindPointerSource(this, spec.SourceId);
                        var stream = spec.Kind switch
                        {
                            TriggerKind.HoverEnter => src.OnPointerEnter,
                            TriggerKind.HoverExit => src.OnPointerExit,
                            _ => src.OnPointerDown,
                        };
                        return stream.Subscribe(_ => onFire());
                    }
                case TriggerKind.StateNormal:
                case TriggerKind.StateHover:
                case TriggerKind.StatePressed:
                case TriggerKind.StateSelected:
                case TriggerKind.StateDisabled:
                    {
                        var pui = Internal.TriggerSourceResolver.FindStateSource(this, spec.SourceId);
                        var target = spec.Kind switch
                        {
                            TriggerKind.StateNormal => InteractState.Normal,
                            TriggerKind.StateHover => InteractState.Hover,
                            TriggerKind.StatePressed => InteractState.Pressed,
                            TriggerKind.StateSelected => InteractState.Selected,
                            _ => InteractState.Disabled,
                        };
                        // OnState replays the current value on subscribe, so a trigger whose target
                        // matches the control's current state fires once at open.
                        return pui.OnState.Subscribe(s =>
                        {
                            if (s == target) onFire();
                        });
                    }
                case TriggerKind.Expand:
                case TriggerKind.Collapse:
                    {
                        var menu = Internal.TriggerSourceResolver.FindExpandable(this, spec.SourceId);
                        var stream = spec.Kind == TriggerKind.Expand ? menu.OnExpanded : menu.OnCollapsed;
                        return stream.Subscribe(_ => onFire());
                    }
                case TriggerKind.Lift:
                case TriggerKind.Drop:
                    {
                        // The nearest drag= source or <ScrollList> row, resolved upward. Inert while nothing
                        // lifts it — a list without reorder, a source with drag="none". A lift hook is also the
                        // author taking the lifted look over from the driver (spec 2026-09-16 §4.3).
                        var lifted = Internal.TriggerSourceResolver.FindLiftSource(this, spec.SourceId);
                        if (spec.Kind == TriggerKind.Lift) lifted.NoteLiftHook();
                        var stream = spec.Kind == TriggerKind.Lift ? lifted.OnLifted : lifted.OnDropped;
                        return stream.Subscribe(_ => onFire());
                    }
                case TriggerKind.DropArmed:
                case TriggerKind.DropDisarmed:
                case TriggerKind.DropOver:
                case TriggerKind.DropDeny:
                case TriggerKind.DropOut:
                case TriggerKind.DropPending:
                case TriggerKind.Receive:
                    {
                        // A drop= target, resolved upward (spec 2026-11-16-drag-drop §5.3). The state found at open
                        // (disarmed, out) is established like ready / cooling: an <Animation> lands on its end, a
                        // plain <Trigger> stays silent.
                        var target = Internal.TriggerSourceResolver.FindDropTarget(this, spec.SourceId);
                        if (spec.Kind != TriggerKind.Receive && target.InState(spec.Kind)) onEstablish?.Invoke();
                        return target.StreamFor(spec.Kind).Subscribe(_ => onFire());
                    }
                case TriggerKind.Close:
                    {
                        // The Screen begins closing (spec 2026-09-16-close-transition §4.1). Fires
                        // synchronously inside Screen.Close(), before it returns; an <Animation> that
                        // schedules a motion here is what the Screen then waits for.
                        var owner = PromptUGUI.Application.UI.OwnerScreenOf(this)
                            ?? throw new InvalidOperationException(
                                $"<{GetType().Name} on=\"close\">: owner Screen not found — close is a Screen " +
                                "event and this node is not inside one.");
                        return owner.OnClosing.Subscribe(_ => onFire());
                    }
                default:
                    // Manual: no auto-subscribe; awaiting Fire()
                    return null;
            }
        }

        public void Fire()
        {
            OnTriggerFired();
            _fire.OnNext(Unit.Default);
        }

        protected virtual void OnTriggerFired() { }

        public override void Dispose()
        {
            _sourceSub?.Dispose();
            _fire.Dispose();
            base.Dispose();
        }
    }
}
