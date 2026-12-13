using System;
using PromptUGUI.Controls.Internal;
using R3;

namespace PromptUGUI.Controls
{
    /// <summary>
    /// A <see cref="Trigger"/> whose own subtree is <b>visible only while the source
    /// <c>&lt;Btn&gt;</c>/<c>&lt;Tab&gt;</c>/<c>&lt;Toggle&gt;</c> is in the <c>on=</c> state</b>
    /// (and hidden otherwise) — a state-conditional view switch.
    /// Give several <c>&lt;Show&gt;</c> siblings different <c>on="state-*"</c> values to swap between
    /// alternative subtrees (e.g. swap an icon on press).
    /// </summary>
    /// <remarks>
    /// Coordination owner is the <see cref="IStateSource"/> (see <see cref="IStateSource.RegisterShow"/>):
    /// each Show only registers a state claim + a re-evaluation callback and never subscribes to
    /// <c>OnState</c> itself. Visibility uses <c>GameObject.SetActive</c> only (Strategy C — never
    /// destroyed), so a hidden alternative and its R3 subscriptions survive.
    /// <para>
    /// Normal fallback: the <c>state-normal</c> block also covers any state that has no explicit
    /// <c>&lt;Show&gt;</c> claim (e.g. Hover when no <c>state-hover</c> sibling exists). An explicit
    /// block for a state always wins for that state.
    /// </para>
    /// </remarks>
    public sealed class Show : Trigger
    {
        private InteractState _myState;
        private IStateSource _src;

        protected override void InitTriggerSubscription()
        {
            // Persistent on/off state — a second, independent claim family alongside state-*, with
            // no Normal fallback: "checked" and "unchecked" are complementary on their own, and a
            // control being hovered is still checked (FND §4.4).
            if (_spec.Kind is TriggerKind.Checked or TriggerKind.Unchecked)
            {
                var want = _spec.Kind == TriggerKind.Checked;
                var toggle = TriggerSourceResolver.FindToggleSource(this, _spec.SourceId);
                toggle.RegisterCheckedShow(want, () => GameObject.SetActive(toggle.IsOn == want));
                return;
            }

            // A table <Column>'s sort direction (spec 2026-12-09-scrolllist-table §5.10) — registration style like
            // checked, no Normal fallback: sort-none / sort-asc / sort-desc are exclusive on their own. Any of them
            // replaces the column's default caret.
            if (_spec.Kind is TriggerKind.SortNone or TriggerKind.SortAsc or TriggerKind.SortDesc)
            {
                var want = Column.SortShowStateOf(_spec.Kind);
                var column = TriggerSourceResolver.FindColumn(this, _spec.SourceId);
                column.RegisterSortShow(want, () => GameObject.SetActive(column.SortShowState == want));
                return;
            }

            // "Lifted" is a state a row is in from lift to drop (spec 2026-09-16 §4.2) — registration
            // style like checked, no Normal fallback. drop is a moment, not a state: nothing to show.
            if (_spec.Kind == TriggerKind.Lift)
            {
                var lifted = TriggerSourceResolver.FindLiftSource(this, _spec.SourceId);
                lifted.NoteLiftHook();
                lifted.RegisterLiftShow(() => GameObject.SetActive(lifted.IsLifted));
                return;
            }
            // A drop= target's states (spec 2026-11-16-drag-drop §5.3) — registration style like checked, no
            // Normal fallback, several blocks may show at once (armed and over).
            if (_spec.Kind is TriggerKind.DropArmed or TriggerKind.DropDisarmed or TriggerKind.DropOver
                or TriggerKind.DropDeny or TriggerKind.DropOut or TriggerKind.DropPending)
            {
                var target = TriggerSourceResolver.FindDropTarget(this, _spec.SourceId);
                var kind = _spec.Kind;
                target.RegisterShow(() => GameObject.SetActive(target.InState(kind)));
                return;
            }
            if (_spec.Kind == TriggerKind.Receive)
                throw new InvalidOperationException(
                    $"<Show on=\"{OnRaw()}\">: receive is the moment something lands in a drop target, not a state a " +
                    "<Show> can track. Use <Animation on=\"receive\"> for a landing effect, or <Show on=\"drop-over\"> " +
                    "for what shows while something hovers.");
            // "Cooling" / "ready" are states a <Cooldown> is in (spec 2026-10-13 §4.3) — registration
            // style like checked, no Normal fallback, resolved to the nearest Cooldown (§5.8).
            if (_spec.Kind is TriggerKind.Ready or TriggerKind.Cooling)
            {
                var wantCooling = _spec.Kind == TriggerKind.Cooling;
                var cooldown = TriggerSourceResolver.FindCooldown(this, _spec.SourceId);
                void Reevaluate() => GameObject.SetActive(cooldown.IsCooling == wantCooling);
                Reevaluate();
                _sourceSub = Observable.Merge(cooldown.OnReady, cooldown.OnCooling)
                    .Subscribe(_ => Reevaluate());
                return;
            }
            // "Expanded" is a state a <TabMenu> / <Collapsible> / <Popover> is in (spec 2026-10-19 §4.10):
            // registration style like checked — the source re-evaluates on every change, silent ones too.
            if (_spec.Kind is TriggerKind.Expand or TriggerKind.Collapse)
            {
                var wantExpanded = _spec.Kind == TriggerKind.Expand;
                var source = TriggerSourceResolver.FindExpandable(this, _spec.SourceId);
                source.RegisterExpandShow(wantExpanded, () => GameObject.SetActive(source.IsExpanded == wantExpanded));
                return;
            }
            // A <Btn hold>'s round (spec 2026-12-13-btn-hold §9): registration style like ready / cooling, no Normal
            // fallback, independent of the button's state-* blocks. hold-idle shows from the first frame.
            if (_spec.Kind is TriggerKind.Holding or TriggerKind.HoldIdle)
            {
                var wantHolding = _spec.Kind == TriggerKind.Holding;
                var btn = TriggerSourceResolver.FindHoldSource(this, _spec.SourceId);
                void Reevaluate() => GameObject.SetActive(btn.IsHolding == wantHolding);
                Reevaluate();
                _sourceSub = btn.OnHoldingChanged.Subscribe(_ => Reevaluate());
                return;
            }
            if (_spec.Kind is TriggerKind.HoldDone or TriggerKind.HoldCancel or TriggerKind.HoldShort)
                throw new InvalidOperationException(
                    $"<Show on=\"{OnRaw()}\">: {_spec.Raw?.Split('@')[0]} is a moment in a hold, not a state a <Show> can " +
                    "track. Use <Show on=\"holding\"> / <Show on=\"hold-idle\"> for what is visible while it charges or " +
                    "rests, and <Animation> or <Trigger> for the moment.");
            if (_spec.Kind == TriggerKind.Close)
                throw new InvalidOperationException(
                    $"<Show on=\"{OnRaw()}\">: close is the moment a Screen begins closing, not a state a <Show> " +
                    "can track. For an exit use <Animation on=\"close\"> or reverse-on=\"close\".");
            if (_spec.Kind == TriggerKind.Drop)
                throw new InvalidOperationException(
                    $"<Show on=\"{OnRaw()}\">: drop is the moment a row is released, not a state a <Show> can " +
                    "track. Use <Show on=\"lift\"> for what is visible while the row is lifted — it hides " +
                    "itself again on drop.");

            _myState = _spec.Kind switch
            {
                TriggerKind.StateNormal => InteractState.Normal,
                TriggerKind.StateHover => InteractState.Hover,
                TriggerKind.StatePressed => InteractState.Pressed,
                TriggerKind.StateSelected => InteractState.Selected,
                TriggerKind.StateDisabled => InteractState.Disabled,
                _ => throw new InvalidOperationException(
                    "<Show> only accepts state-* events (state-normal / state-hover / " +
                    "state-pressed / state-selected / state-disabled), the persistent " +
                    "checked / unchecked, expand / collapse or ready / cooling, lift, a drop target's drop-armed / " +
                    "drop-disarmed / drop-over / drop-deny / drop-out / drop-pending, a <Column>'s sort-asc / " +
                    $"sort-desc / sort-none, or a <Btn>'s holding / hold-idle, got 'on=\"{OnRaw()}\"'."),
            };

            _src = TriggerSourceResolver.FindStateSource(this, _spec.SourceId);
            _src.RegisterShow(_myState, ReevaluateVisibility);
        }

        // Best-effort echo of the author's literal on= value for the error message.
        private string OnRaw() => _spec.Kind switch
        {
            TriggerKind.Open => "open",
            TriggerKind.Loop => "loop",
            TriggerKind.Manual => "manual",
            TriggerKind.Click => _spec.SourceId == null ? "click" : "click@" + _spec.SourceId,
            TriggerKind.HoverEnter => _spec.SourceId == null ? "hover-enter" : "hover-enter@" + _spec.SourceId,
            TriggerKind.HoverExit => _spec.SourceId == null ? "hover-exit" : "hover-exit@" + _spec.SourceId,
            TriggerKind.Press => _spec.SourceId == null ? "press" : "press@" + _spec.SourceId,
            TriggerKind.Expand => _spec.SourceId == null ? "expand" : "expand@" + _spec.SourceId,
            TriggerKind.Collapse => _spec.SourceId == null ? "collapse" : "collapse@" + _spec.SourceId,
            TriggerKind.Checked => _spec.SourceId == null ? "checked" : "checked@" + _spec.SourceId,
            TriggerKind.Unchecked => _spec.SourceId == null ? "unchecked" : "unchecked@" + _spec.SourceId,
            TriggerKind.Lift => _spec.SourceId == null ? "lift" : "lift@" + _spec.SourceId,
            TriggerKind.Drop => _spec.SourceId == null ? "drop" : "drop@" + _spec.SourceId,
            TriggerKind.Close => "close",
            TriggerKind.Ready => _spec.SourceId == null ? "ready" : "ready@" + _spec.SourceId,
            TriggerKind.Cooling => _spec.SourceId == null ? "cooling" : "cooling@" + _spec.SourceId,
            TriggerKind.Receive => _spec.SourceId == null ? "receive" : "receive@" + _spec.SourceId,
            _ => _spec.Raw ?? _spec.Kind.ToString(),
        };

        // active when: the source is in my state, OR I am the Normal block and the source's current
        // state has no explicit Show claim (Normal fallback). If neither an exact nor a Normal block
        // exists for the current state, that group shows nothing.
        private void ReevaluateVisibility()
        {
            var current = _src.Current;
            var active = current == _myState
                         || (_myState == InteractState.Normal && !_src.IsShowStateClaimed(current));
            GameObject.SetActive(active);
        }
    }
}
