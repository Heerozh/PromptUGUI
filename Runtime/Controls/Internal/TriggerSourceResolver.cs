using System;
using System.Collections.Generic;

namespace PromptUGUI.Controls.Internal
{
    internal static class TriggerSourceResolver
    {
        /// <summary>
        /// Resolves an <c>@id</c> reference lexically, nearest scope first (spec
        /// 2026-08-31-hug-reveal-flip-checked-design §4.3): the trigger's own scope, then each
        /// enclosing control's scope walking outward — which is where a Template instance's shared
        /// id table lives, so two invocations of one template never see each other's ids — and
        /// finally the Screen's top-level ids.
        ///
        /// <para>This is what lets a trigger point at a SIBLING (<c>&lt;Toggle id='hdr'/&gt;</c> next
        /// to a <c>&lt;Show on="checked@hdr"&gt;</c>), which the old subtree-only lookup could not
        /// express at all. Every reference that resolved before still resolves to the same control:
        /// the subtree is still consulted first.</para>
        /// </summary>
        public static IControl ResolveId(Control trigger, string id, string onLabel, string tag = "Trigger")
        {
            if (id.IndexOf('/') < 0) return ResolveLexical(trigger, id, id, onLabel, tag);

            // A path (spec 2026-10-19-id-path §4.1): the first segment lexically, each further one in the id
            // table of the control before it — what Get("a/b") and <Add into="#a/b"> do.
            var segs = id.Split('/');
            var current = ResolveLexical(trigger, segs[0], id, onLabel, tag);
            for (var i = 1; i < segs.Length; i++)
            {
                if (!current.ScopedIds.TryGetValue(segs[i], out var next))
                    throw new InvalidOperationException(
                        $"<{tag} on=\"{onLabel}@{id}\"> in '{trigger.Id ?? trigger.GameObject.name}': '{segs[i]}' is " +
                        $"not an id in '{string.Join("/", segs, 0, i)}' ({IdsOf(current)}).");
                current = next;
            }
            return current;
        }

        // What a path segment could have been: the ids a template instance holds.
        private static string IdsOf(IControl scope)
        {
            const int Max = 8;
            var names = new List<string>();
            foreach (var key in scope.ScopedIds.Keys)
            {
                if (names.Count == Max)
                {
                    names.Add("…");
                    break;
                }
                names.Add(key);
            }
            return names.Count == 0
                ? "it holds no ids — only a template instance does"
                : "its ids: " + string.Join(", ", names);
        }

        private static IControl ResolveLexical(Control trigger, string id, string fullId, string onLabel, string tag)
        {
            if (trigger.ScopedIds.TryGetValue(id, out var found)) return found;

            for (var scope = trigger.Parent; scope != null; scope = scope.Parent)
            {
                // An enclosing element's OWN id is in scope for everything inside it. It is not in
                // any table reachable from here while a dynamic row (itemTemplate / Instantiate) is
                // still being built — the root's scope is attached only after its subtree applied —
                // so a `lift@row` written on the row's root has to be found by name on the way up.
                if (scope.Id == id) return scope;
                if (scope.ScopedIds.TryGetValue(id, out found)) return found;
            }

            var screen = PromptUGUI.Application.UI.OwnerScreenOf(trigger);
            if (screen != null && screen.TryGet(id, out found)) return found;

            throw new InvalidOperationException(
                $"<{tag} on=\"{onLabel}@{fullId}\"> in '{trigger.Id ?? trigger.GameObject.name}': id '{id}' not " +
                "found in the trigger's subtree, its enclosing template instance, or screen " +
                $"'{screen?.Name ?? "?"}'.");
        }

        /// <summary>
        /// What a <c>&lt;Popover on="click@id"&gt;</c> hangs from and toggles on (spec 2026-10-19 §4.3,
        /// 2026-10-19-id-path §4.3): the control the id names — its anchor — and the <c>&lt;Btn&gt;</c> that clicks,
        /// the same control or the one inside it. Refused when either sits inside the popover itself: a popover's
        /// children share its enclosing id scope, so the lookup alone would find one there.
        /// </summary>
        public static (IControl Named, Btn Btn) FindClickSource(Control popover, string id, string tag)
        {
            var named = ResolveId(popover, id, "click", tag);
            RefuseInside(popover, named, id, tag);
            var btn = ClickBtnOf(named, id, tag);
            RefuseInside(popover, btn, id, tag);
            return (named, btn);
        }

        private static void RefuseInside(Control popover, IControl ctrl, string id, string tag)
        {
            if (ctrl.GameObject != null && popover.GameObject != null
                && ctrl.GameObject.transform.IsChildOf(popover.GameObject.transform))
                throw new InvalidOperationException(
                    $"<{tag} on=\"click@{id}\"> in '{popover.Id ?? popover.GameObject.name}': '{id}' is inside the " +
                    "popover itself — the trigger has to be outside the panel it opens.");
        }

        /// <summary>
        /// The <c>&lt;Btn&gt;</c> a <c>click@id</c> listens to (spec 2026-10-19-id-path §4.2): the control itself, or —
        /// a template instance whose root is a <c>&lt;Frame&gt;</c> — the one <c>&lt;Btn&gt;</c> in its subtree, what a
        /// bare <c>on="click"</c> means. None or several is an error naming the way out.
        /// </summary>
        internal static Btn ClickBtnOf(IControl named, string id, string tag)
        {
            if (named is Btn btn) return btn;
            var found = new List<Btn>();
            if (named is Control c) CollectBtns(c, null, found);
            if (found.Count == 1) return found[0];

            var kind = named.GetType().Name;
            if (found.Count == 0)
                throw new InvalidOperationException(
                    $"<{tag} on=\"click@{id}\">: '{id}' is a {kind} with no <Btn> inside. click requires a <Btn>, " +
                    "or a control holding exactly one.");
            var ids = new List<string>();
            foreach (var b in found) ids.Add(b.Id ?? "<Btn>");
            throw new InvalidOperationException(
                $"<{tag} on=\"click@{id}\">: '{id}' is a {kind} holding {found.Count} <Btn>s ({string.Join(", ", ids)}). " +
                $"Name one: click@{id}/<id>.");
        }

        /// <summary>
        /// 在 trigger 子树里查找一个 Btn 作为点击事件源。
        /// 必须在子树完全实例化之后调用（即 ControlAttributeApplier.Apply 已放到子树递归之后）。
        /// </summary>
        /// <param name="trigger">触发器控件</param>
        /// <param name="sourceId">非空 → 按 id（GameObject name）精确查找；空 → 子树里 unique Btn</param>
        public static Btn FindBtn(Trigger trigger, string sourceId)
        {
            var found = new List<Btn>();
            CollectBtns(trigger, sourceId, found);

            if (!string.IsNullOrEmpty(sourceId))
            {
                // The subtree walk stays first (it reaches a Btn at any depth, which the scope
                // tables do not), then the lexical lookup takes over for siblings / screen ids — and
                // for a path, which is never one id.
                if (found.Count > 0) return found[0];
                return ClickBtnOf(ResolveId(trigger, sourceId, "click"), sourceId, "Trigger");
            }

            if (found.Count == 0)
                throw new InvalidOperationException(
                    $"<Trigger on=\"click\"> in '{trigger.Id ?? trigger.GameObject.name}': " +
                    "no Btn found in subtree. Add a Btn or use on=\"manual\".");
            if (found.Count > 1)
                throw new InvalidOperationException(
                    $"<Trigger on=\"click\"> in '{trigger.Id ?? trigger.GameObject.name}': " +
                    $"ambiguous — found {found.Count} Btn descendants. " +
                    "Use on=\"click@<id>\" to disambiguate.");
            return found[0];
        }

        private static void CollectBtns(Control c, string idFilter, List<Btn> outList)
        {
            foreach (var child in c.Children)
            {
                if (child is Btn b)
                {
                    if (string.IsNullOrEmpty(idFilter) || b.Id == idFilter)
                        outList.Add(b);
                    // Btns are leaves — do not descend into their children
                }
                else if (child is Control childCtrl)
                    CollectBtns(childCtrl, idFilter, outList);
            }
        }

        /// <summary>
        /// 在 trigger 子树里查找 IPointerEventSource (Btn 或 Image) 用作 hover/press 事件源。
        /// </summary>
        /// <param name="trigger">触发器控件</param>
        /// <param name="sourceId">非空 → 走 ScopedIds 精确查找 + 类型校验；空 → 子树里 unique source</param>
        public static IPointerEventSource FindPointerSource(Trigger trigger, string sourceId)
        {
            if (!string.IsNullOrEmpty(sourceId))
            {
                var ctrl = ResolveId(trigger, sourceId, "hover-enter/hover-exit/press");
                return ctrl as IPointerEventSource ?? throw new InvalidOperationException(
                    $"<Trigger on=\"...@{sourceId}\">: id '{sourceId}' is a " +
                    $"{ctrl.GetType().Name}, not supported as pointer event source. Use <Btn> or <Image>.");
            }

            var found = new List<IPointerEventSource>();
            CollectPointerSources(trigger, found);
            if (found.Count == 0)
                throw new InvalidOperationException(
                    $"<Trigger> in '{trigger.Id ?? trigger.GameObject.name}': " +
                    "no <Btn> or <Image> found in subtree. Add one or use ...@<id>.");
            if (found.Count > 1)
                throw new InvalidOperationException(
                    $"<Trigger> in '{trigger.Id ?? trigger.GameObject.name}': " +
                    $"ambiguous — found {found.Count} pointer-event-source descendants. " +
                    "Use on=\"...@<id>\" to disambiguate.");
            return found[0];
        }

        private static void CollectPointerSources(Control c, List<IPointerEventSource> outList)
        {
            foreach (var child in c.Children)
            {
                if (child is IPointerEventSource src)
                {
                    outList.Add(src);
                    // Source nodes (Btn / Image) are leaves for traversal — same rule as CollectBtns.
                }
                else if (child is Control childCtrl)
                    CollectPointerSources(childCtrl, outList);
            }
        }

        /// <summary>
        /// 为 state-* 触发器查找作为状态源的 <see cref="IStateSource"/>。
        /// 与 click / hover / press 向下搜子树相反，state-* 默认向 <b>上</b> 找最近的 IStateSource 祖先
        /// （把 Trigger 当作"贴在 Btn / Tab / Toggle 上的反应器"）。
        /// </summary>
        /// <param name="trigger">触发器控件</param>
        /// <param name="sourceId">空 → 走 GameObject 树向上找最近的 IStateSource；非空 → 走 ScopedIds 精确查找 + 类型校验</param>
        public static IStateSource FindStateSource(Trigger trigger, string sourceId)
        {
            if (string.IsNullOrEmpty(sourceId))
            {
                // includeInactive: the source ancestor exists regardless of whether its subtree is
                // currently shown — a state-* Show/Trigger on a TabBar-bound page that isn't the
                // initially-selected tab is SetActive(false) at Open, and the default active-only
                // walk would otherwise miss the Btn/Tab/Toggle ancestor and throw.
                var ancestor = trigger.GameObject.GetComponentInParent<IStateSource>(true);
                if (ancestor == null)
                    throw new InvalidOperationException(
                        $"<Trigger on=\"state-...\"> in '{trigger.Id ?? trigger.GameObject.name}': " +
                        "no <Btn>/<Tab>/<Toggle> ancestor (or <Suggestions> row) found. Place it inside one, " +
                        "or use state-...@<id>.");
                return ancestor;
            }

            var ctrl = ResolveId(trigger, sourceId, "state-...");
            var src = ctrl.GameObject.GetComponent<IStateSource>();
            if (src == null)
                throw new InvalidOperationException(
                    $"<Trigger on=\"state-...@{sourceId}\">: id '{sourceId}' is a " +
                    $"{ctrl.GetType().Name}, not a state source. state-* triggers require a <Btn>/<Tab>/<Toggle> " +
                    "(or sit inside a <Suggestions> row).");
            return src;
        }

        /// <summary>
        /// Finds the <see cref="IToggleSource"/> a <c>checked</c> / <c>unchecked</c> trigger listens
        /// to. Resolves <b>upward</b> like <see cref="FindStateSource"/> — the natural place for one
        /// is inside the Toggle / Tab it reacts to — but along the control tree rather than the
        /// GameObject tree, because the state lives on the Control, not on a component.
        /// </summary>
        public static IToggleSource FindToggleSource(Trigger trigger, string sourceId)
        {
            if (string.IsNullOrEmpty(sourceId))
            {
                for (var scope = trigger.Parent; scope != null; scope = scope.Parent)
                    if (scope is IToggleSource source) return source;

                throw new InvalidOperationException(
                    $"<Trigger on=\"checked\"/\"unchecked\"> in '{trigger.Id ?? trigger.GameObject.name}': " +
                    "no <Toggle>/<Tab> ancestor found. Place it inside one, or use checked@<id>.");
            }

            var ctrl = ResolveId(trigger, sourceId, "checked/unchecked");
            return ctrl as IToggleSource ?? throw new InvalidOperationException(
                $"<Trigger on=\"checked@{sourceId}\">: id '{sourceId}' is a " +
                $"{ctrl.GetType().Name}, not a toggle source. checked / unchecked require a <Toggle> or <Tab>.");
        }

        /// <summary>
        /// Finds the <see cref="Column"/> a <c>sort-asc</c> / <c>sort-desc</c> / <c>sort-none</c> trigger listens to (spec
        /// 2026-12-09-scrolllist-table §5.10). Resolves <b>upward</b> along the control tree, like
        /// <see cref="FindToggleSource"/>: the natural place for one is inside the header cell whose direction it draws.
        /// </summary>
        public static Column FindColumn(Trigger trigger, string sourceId)
        {
            if (string.IsNullOrEmpty(sourceId))
            {
                for (var scope = trigger.Parent; scope != null; scope = scope.Parent)
                    if (scope is Column column) return column;

                throw new InvalidOperationException(
                    $"<Trigger on=\"sort-*\"> in '{trigger.Id ?? trigger.GameObject.name}': no <Column> ancestor " +
                    "found. Place it inside one, or use sort-asc@<id> / sort-desc@<id> / sort-none@<id>.");
            }

            var ctrl = ResolveId(trigger, sourceId, "sort-asc/sort-desc/sort-none");
            return ctrl as Column ?? throw new InvalidOperationException(
                $"<Trigger on=\"sort-*@{sourceId}\">: id '{sourceId}' is a {ctrl.GetType().Name}, not a <Column>. " +
                "sort-asc / sort-desc / sort-none require a <Column>.");
        }

        /// <summary>
        /// Finds the <see cref="Btn"/> a <c>holding</c> / <c>hold-idle</c> / <c>hold-done</c> / <c>hold-cancel</c> /
        /// <c>hold-short</c> trigger listens to (spec 2026-12-13-btn-hold §9). Resolves <b>upward</b> along the control tree, like
        /// <see cref="FindToggleSource"/>: the natural place for one is inside the button being held. Any <c>&lt;Btn&gt;</c> is a
        /// source, with or without a hold — code may turn one on later.
        /// </summary>
        public static Btn FindHoldSource(Trigger trigger, string sourceId)
        {
            if (string.IsNullOrEmpty(sourceId))
            {
                for (var scope = trigger.Parent; scope != null; scope = scope.Parent)
                    if (scope is Btn btn) return btn;

                throw new InvalidOperationException(
                    $"<{trigger.GetType().Name} on=\"holding\"/\"hold-…\"> in '{trigger.Id ?? trigger.GameObject.name}': " +
                    "no <Btn> ancestor found. holding / hold-idle / hold-done / hold-cancel / hold-short follow the button " +
                    "being held — place it inside that <Btn>, or use holding@<id> (and so on).");
            }

            var ctrl = ResolveId(trigger, sourceId, "holding/hold-…");
            return ctrl as Btn ?? throw new InvalidOperationException(
                $"<{trigger.GetType().Name} on=\"…@{sourceId}\">: id '{sourceId}' is a {ctrl.GetType().Name}, not a " +
                "<Btn>. holding / hold-idle / hold-done / hold-cancel / hold-short follow a <Btn>.");
        }

        /// <summary>
        /// Finds the <see cref="IExpandable"/> an <c>expand</c> / <c>collapse</c> trigger listens to
        /// — a <see cref="TabMenu"/>'s popup or a <see cref="Collapsible"/>'s fold. Resolves
        /// <b>upward</b>, like <see cref="FindStateSource"/> and for the same reason: the natural
        /// place for one is on a row inside the thing that opens.
        /// </summary>
        /// <param name="trigger">触发器控件</param>
        /// <param name="sourceId">空 → 沿 GameObject 树向上找最近的可展开控件；非空 → 走词法作用域精确查找 + 类型校验</param>
        public static IExpandable FindExpandable(Trigger trigger, string sourceId)
        {
            if (string.IsNullOrEmpty(sourceId))
            {
                // includeInactive: a collapsed menu's popup / a collapsed body — where these
                // triggers live — is switched off, and the default active-only walk would never
                // reach the marker.
                var marker = trigger.GameObject.GetComponentInParent<ExpandableMarker>(true);
                if (marker == null || marker.Owner == null)
                    throw new InvalidOperationException(
                        $"<Trigger on=\"expand\"/\"collapse\"> in '{trigger.Id ?? trigger.GameObject.name}': " +
                        "no <TabMenu>/<Collapsible>/<Popover> ancestor found. Place it inside one, or use expand@<id>.");
                return marker.Owner;
            }

            var ctrl = ResolveId(trigger, sourceId, "expand/collapse");
            return ctrl as IExpandable ?? throw new InvalidOperationException(
                $"<Trigger on=\"expand@{sourceId}\">: id '{sourceId}' is a " +
                $"{ctrl.GetType().Name}, not a <TabMenu>/<Collapsible>/<Popover>. " +
                "expand / collapse require one of those.");
        }

        /// <summary>
        /// Finds the <see cref="Cooldown"/> a <c>ready</c> / <c>cooling</c> trigger listens to (spec
        /// 2026-10-13 §5.8). A Cooldown is a leaf that usually sits BESIDE what it decorates — an
        /// icon, a highlight inside the same <c>&lt;Btn&gt;</c> — so neither existing direction works:
        /// a subtree search (<c>click</c>) never sees a sibling, an ancestor search (<c>checked</c>)
        /// never reaches a leaf. A bare trigger resolves to the NEAREST one instead: its own subtree
        /// first, then each enclosing control's whole subtree, stopping at the first level that has
        /// any — exactly one binds, more than one asks for <c>@id</c>.
        /// </summary>
        /// <param name="trigger">触发器控件</param>
        /// <param name="sourceId">空 → 由近及远逐层找唯一的 Cooldown；非空 → 词法作用域精确查找 + 类型校验</param>
        public static Cooldown FindCooldown(Trigger trigger, string sourceId)
        {
            if (!string.IsNullOrEmpty(sourceId))
            {
                var ctrl = ResolveId(trigger, sourceId, "ready/cooling");
                return ctrl as Cooldown ?? throw new InvalidOperationException(
                    $"<Trigger on=\"ready@{sourceId}\">: id '{sourceId}' is a {ctrl.GetType().Name}, " +
                    "not a <Cooldown>. ready / cooling require a <Cooldown>.");
            }

            var found = new List<Cooldown>();
            for (Control scope = trigger; scope != null; scope = scope.Parent)
            {
                found.Clear();
                CollectCooldowns(scope, found);
                if (found.Count == 1) return found[0];
                if (found.Count > 1)
                    throw new InvalidOperationException(
                        $"<Trigger on=\"ready\"/\"cooling\"> in '{trigger.Id ?? trigger.GameObject.name}': " +
                        $"ambiguous — the nearest level holds {found.Count} <Cooldown>s. " +
                        "Use on=\"ready@<id>\" / \"cooling@<id>\" to pick one.");
            }

            throw new InvalidOperationException(
                $"<Trigger on=\"ready\"/\"cooling\"> in '{trigger.Id ?? trigger.GameObject.name}': " +
                "no <Cooldown> found in its subtree or around it. Add one or use ready@<id>.");
        }

        private static void CollectCooldowns(Control c, List<Cooldown> outList)
        {
            foreach (var child in c.Children)
            {
                if (child is Cooldown cooldown) outList.Add(cooldown);   // a leaf
                else if (child is Control childCtrl) CollectCooldowns(childCtrl, outList);
            }
        }

        /// <summary>
        /// Finds the <see cref="LiftMarker"/> of what a <c>lift</c> / <c>drop</c> trigger belongs to: the nearest,
        /// walking up from the trigger itself, of a <c>drag=</c> source (spec 2026-11-16-drag-drop §5.2) or a
        /// <c>&lt;ScrollList&gt;</c> row (spec 2026-09-16 §4.2). Resolves <b>upward</b> like
        /// <see cref="FindExpandable"/>. A drag source carries its <c>DragSource</c> from the moment it is
        /// attached and a row is the child of the list's Content (marked from the moment the list exists), so
        /// both are recognisable while the subtree is still being applied. The marker is created here on first
        /// use — one without hooks never gets one, which is how the drivers know to apply their own lift look.
        /// </summary>
        /// <param name="trigger">触发器控件</param>
        /// <param name="sourceId">空 → 从触发器自身向上找；非空 → 词法作用域找到该控件，再从它向上找</param>
        public static LiftMarker FindLiftSource(Trigger trigger, string sourceId)
        {
            var start = string.IsNullOrEmpty(sourceId)
                ? trigger.GameObject.transform
                : ResolveId(trigger, sourceId, "lift/drop").GameObject.transform;

            for (var t = start; t != null; t = t.parent)
            {
                var isSource = t.GetComponent<DragSource>() != null;
                var isRow = t.parent != null && t.parent.GetComponent<ScrollListContentMarker>() != null;
                if (!isSource && !isRow) continue;
                // Explicit null check, not `??`: in the Editor a missing component is a fake null that `??` keeps.
                var marker = t.gameObject.GetComponent<LiftMarker>();
                if (marker == null) marker = t.gameObject.AddComponent<LiftMarker>();
                return marker;
            }

            var label = string.IsNullOrEmpty(sourceId) ? "lift\"/\"drop" : $"lift@{sourceId}";
            throw new InvalidOperationException(
                $"<Trigger on=\"{label}\"> in '{trigger.Id ?? trigger.GameObject.name}': no drag source (drag=) or " +
                "<ScrollList> row around it. lift / drop are the events of something being picked up — place the " +
                "trigger on or inside a drag= control or a list row, or point lift@<id> at a node in one.");
        }

        /// <summary>
        /// Finds the <c>drop=</c> target a <c>drop-armed</c> / <c>drop-disarmed</c> / <c>drop-over</c> / <c>drop-deny</c> /
        /// <c>drop-out</c> / <c>drop-pending</c> / <c>receive</c> trigger listens to (spec 2026-11-16-drag-drop §5.3):
        /// the nearest one up from the trigger itself, or the one <c>@id</c> names.
        /// </summary>
        public static DropTargetMarker FindDropTarget(Trigger trigger, string sourceId)
        {
            if (string.IsNullOrEmpty(sourceId))
            {
                // includeInactive: a target's state blocks may sit in a subtree that is switched off.
                var found = trigger.GameObject.GetComponentInParent<DropTargetMarker>(true);
                if (found == null)
                    throw new InvalidOperationException(
                        $"<Trigger on=\"drop-…\"/\"receive\"> in '{trigger.Id ?? trigger.GameObject.name}': no drop= " +
                        "target around it. These are the states of a drop target — place the trigger on or inside a " +
                        "control with drop=, or point it at one with @<id>.");
                return found;
            }

            var ctrl = ResolveId(trigger, sourceId, "drop-…");
            var marker = ctrl is Control c ? c.DropTarget : null;
            if (marker == null && ctrl.GameObject != null) marker = ctrl.GameObject.GetComponent<DropTargetMarker>();
            if (marker == null)
                throw new InvalidOperationException(
                    $"<Trigger on=\"…@{sourceId}\">: id '{sourceId}' is a {ctrl.GetType().Name} with no drop=. " +
                    "drop-… / receive need a drop target.");
            return marker;
        }
    }
}
