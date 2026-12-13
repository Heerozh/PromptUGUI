using System;
using Unity.Scripting.LifecycleManagement;

namespace PromptUGUI.Controls.Internal
{
    internal enum TriggerKind
    {
        Open, Loop, Click, Manual, HoverEnter, HoverExit, Press,
        StateNormal, StateHover, StatePressed, StateSelected, StateDisabled,
        Expand, Collapse,
        Checked, Unchecked,
        Lift, Drop,
        // The Screen begins closing (spec 2026-09-16-close-transition §4.1). Like Open, no @id form.
        Close,
        // A <Cooldown> runs out / begins (spec 2026-10-13 §4.3). A persistent pair like checked /
        // unchecked, except that a plain <Trigger> is never fired for the state found at open.
        Ready, Cooling,
        // A drop= target (spec 2026-11-16-drag-drop §5.3): persistent pairs armed / disarmed and over | deny / out,
        // the pending state, and the receive edge.
        DropArmed, DropDisarmed, DropOver, DropDeny, DropOut, DropPending, Receive,
        // A table <Column>'s sort direction (spec 2026-12-09-scrolllist-table §5.10): three exclusive persistent states.
        SortAsc, SortDesc, SortNone,
        // A <Btn hold> (spec 2026-12-13-btn-hold §9): the persistent pair holding / hold-idle, then three edges — full,
        // ended before full for any reason, and the subset of those that would have been a click on a plain button.
        Holding, HoldIdle, HoldDone, HoldCancel, HoldShort,
    }

    [NoAutoStaticsCleanup]
    internal sealed class TriggerSpec
    {
        public TriggerKind Kind;
        public string SourceId;  // non-null for Click / HoverEnter / HoverExit / Press / state-* / expand / collapse with @id

        /// <summary>The literal <c>on=</c> / <c>reverse-on=</c> value, kept for error messages and
        /// for the ReSolve snapshot (two specs are the same iff they were written the same).</summary>
        public string Raw;

        private static readonly (string prefix, TriggerKind kind)[] s_prefixedKinds = {
            ("click@",          TriggerKind.Click),
            ("hover-enter@",    TriggerKind.HoverEnter),
            ("hover-exit@",     TriggerKind.HoverExit),
            ("press@",          TriggerKind.Press),
            ("state-normal@",   TriggerKind.StateNormal),
            ("state-hover@",    TriggerKind.StateHover),
            ("state-pressed@",  TriggerKind.StatePressed),
            ("state-selected@", TriggerKind.StateSelected),
            ("state-disabled@", TriggerKind.StateDisabled),
            // Not "open@" / "close@": on="open" already means "the Screen opened".
            ("expand@",         TriggerKind.Expand),
            ("collapse@",       TriggerKind.Collapse),
            ("checked@",        TriggerKind.Checked),
            ("unchecked@",      TriggerKind.Unchecked),
            // A ScrollList row being picked up / put down (spec 2026-09-16 §4.2).
            ("lift@",           TriggerKind.Lift),
            ("drop@",           TriggerKind.Drop),
            // A <Cooldown> going ready / starting (spec 2026-10-13 §4.3).
            ("ready@",          TriggerKind.Ready),
            ("cooling@",        TriggerKind.Cooling),
            // A drop= target (spec 2026-11-16-drag-drop §5.3). Not "drop@": that is the source put down.
            ("drop-armed@",     TriggerKind.DropArmed),
            ("drop-disarmed@",  TriggerKind.DropDisarmed),
            ("drop-over@",      TriggerKind.DropOver),
            ("drop-deny@",      TriggerKind.DropDeny),
            ("drop-out@",       TriggerKind.DropOut),
            ("drop-pending@",   TriggerKind.DropPending),
            ("receive@",        TriggerKind.Receive),
            // A table <Column>'s sort direction (spec 2026-12-09-scrolllist-table §5.10).
            ("sort-asc@",       TriggerKind.SortAsc),
            ("sort-desc@",      TriggerKind.SortDesc),
            ("sort-none@",      TriggerKind.SortNone),
            // A <Btn hold> (spec 2026-12-13-btn-hold §9).
            ("holding@",        TriggerKind.Holding),
            ("hold-idle@",      TriggerKind.HoldIdle),
            ("hold-done@",      TriggerKind.HoldDone),
            ("hold-cancel@",    TriggerKind.HoldCancel),
            ("hold-short@",     TriggerKind.HoldShort),
        };

        /// <summary>
        /// <c>reverse-on=</c> (spec 2026-08-31-hug-reveal-flip-checked-design §2.3): the same event
        /// grammar as <c>on=</c>, minus the two that describe a beginning rather than an event.
        /// </summary>
        public static TriggerSpec ParseReverseOn(string value)
        {
            var spec = Parse(value);
            if (spec.Kind == TriggerKind.Open || spec.Kind == TriggerKind.Loop)
                throw new ArgumentException(
                    $"<Animation reverse-on=\"{value}\">: cannot be 'open' or 'loop' — reverse-on names the " +
                    "event that plays the animation backwards, and a Screen opens (or a loop starts) only " +
                    "once, forwards. Use a real event: click / state-* / checked / collapse / drop / cooling / " +
                    "manual (each also with @<id>).");
            return spec;
        }

        public static TriggerSpec Parse(string value)
        {
            if (string.IsNullOrEmpty(value)) return new TriggerSpec { Kind = TriggerKind.Open, Raw = value };
            switch (value)
            {
                case "open": return new TriggerSpec { Kind = TriggerKind.Open, Raw = value };
                case "close": return new TriggerSpec { Kind = TriggerKind.Close, Raw = value };
                case "loop": return new TriggerSpec { Kind = TriggerKind.Loop, Raw = value };
                case "manual": return new TriggerSpec { Kind = TriggerKind.Manual, Raw = value };
                case "click": return new TriggerSpec { Kind = TriggerKind.Click, Raw = value };
                case "hover-enter": return new TriggerSpec { Kind = TriggerKind.HoverEnter, Raw = value };
                case "hover-exit": return new TriggerSpec { Kind = TriggerKind.HoverExit, Raw = value };
                case "press": return new TriggerSpec { Kind = TriggerKind.Press, Raw = value };
                case "state-normal": return new TriggerSpec { Kind = TriggerKind.StateNormal, Raw = value };
                case "state-hover": return new TriggerSpec { Kind = TriggerKind.StateHover, Raw = value };
                case "state-pressed": return new TriggerSpec { Kind = TriggerKind.StatePressed, Raw = value };
                case "state-selected": return new TriggerSpec { Kind = TriggerKind.StateSelected, Raw = value };
                case "state-disabled": return new TriggerSpec { Kind = TriggerKind.StateDisabled, Raw = value };
                case "expand": return new TriggerSpec { Kind = TriggerKind.Expand, Raw = value };
                case "collapse": return new TriggerSpec { Kind = TriggerKind.Collapse, Raw = value };
                case "checked": return new TriggerSpec { Kind = TriggerKind.Checked, Raw = value };
                case "unchecked": return new TriggerSpec { Kind = TriggerKind.Unchecked, Raw = value };
                case "lift": return new TriggerSpec { Kind = TriggerKind.Lift, Raw = value };
                case "drop": return new TriggerSpec { Kind = TriggerKind.Drop, Raw = value };
                case "ready": return new TriggerSpec { Kind = TriggerKind.Ready, Raw = value };
                case "cooling": return new TriggerSpec { Kind = TriggerKind.Cooling, Raw = value };
                case "drop-armed": return new TriggerSpec { Kind = TriggerKind.DropArmed, Raw = value };
                case "drop-disarmed": return new TriggerSpec { Kind = TriggerKind.DropDisarmed, Raw = value };
                case "drop-over": return new TriggerSpec { Kind = TriggerKind.DropOver, Raw = value };
                case "drop-deny": return new TriggerSpec { Kind = TriggerKind.DropDeny, Raw = value };
                case "drop-out": return new TriggerSpec { Kind = TriggerKind.DropOut, Raw = value };
                case "drop-pending": return new TriggerSpec { Kind = TriggerKind.DropPending, Raw = value };
                case "receive": return new TriggerSpec { Kind = TriggerKind.Receive, Raw = value };
                case "sort-asc": return new TriggerSpec { Kind = TriggerKind.SortAsc, Raw = value };
                case "sort-desc": return new TriggerSpec { Kind = TriggerKind.SortDesc, Raw = value };
                case "sort-none": return new TriggerSpec { Kind = TriggerKind.SortNone, Raw = value };
                case "holding": return new TriggerSpec { Kind = TriggerKind.Holding, Raw = value };
                case "hold-idle": return new TriggerSpec { Kind = TriggerKind.HoldIdle, Raw = value };
                case "hold-done": return new TriggerSpec { Kind = TriggerKind.HoldDone, Raw = value };
                case "hold-cancel": return new TriggerSpec { Kind = TriggerKind.HoldCancel, Raw = value };
                case "hold-short": return new TriggerSpec { Kind = TriggerKind.HoldShort, Raw = value };
            }
            foreach (var (prefix, kind) in s_prefixedKinds)
            {
                if (value.StartsWith(prefix))
                {
                    var id = value.Substring(prefix.Length);
                    if (string.IsNullOrEmpty(id) || id.Contains('@'))
                        throw new ArgumentException(
                            $"Invalid trigger source id in 'on=\"{value}\"' — expected '<prefix>@<id>' with non-empty single id");
                    return new TriggerSpec { Kind = kind, SourceId = id, Raw = value };
                }
            }
            throw new ArgumentException(
                $"Invalid trigger 'on=\"{value}\"' — expected one of: open / close / loop / click / click@<id> / " +
                "hover-enter / hover-enter@<id> / hover-exit / hover-exit@<id> / press / press@<id> / " +
                "state-normal / state-hover / state-pressed / state-selected / state-disabled (each also with @<id>) / " +
                "expand / expand@<id> / collapse / collapse@<id> / " +
                "checked / checked@<id> / unchecked / unchecked@<id> / " +
                "lift / lift@<id> / drop / drop@<id> / ready / ready@<id> / cooling / cooling@<id> / " +
                "drop-armed / drop-disarmed / drop-over / drop-deny / drop-out / drop-pending / receive (each also with @<id>) / " +
                "sort-asc / sort-desc / sort-none (each also with @<id>) / " +
                "holding / hold-idle / hold-done / hold-cancel / hold-short (each also with @<id>) / manual");
        }
    }
}
