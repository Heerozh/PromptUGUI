using System.Collections.Generic;
using PromptUGUI.IR;
using PromptUGUI.Layout;
using PromptUGUI.Registry;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace PromptUGUI.Controls
{
    [NoAutoStaticsCleanup]
    public abstract class Control : IControl
    {
        public string Id { get; internal set; }
        public GameObject GameObject { get; private set; }
        public RectTransform RectTransform { get; private set; }
        private CanvasGroup _canvasGroup;
        private RectTransform _layoutHost;

        /// <summary>
        /// LayoutGroup 量算用的宿主 RectTransform，默认 = 自身 RectTransform。
        /// V/HStack 直下声明了 scale 的 &lt;Text&gt; 由 ScreenInstantiator 指向自动插入的
        /// wrapper（spec STW-D4）：ApplyCommon 的父级判断、LayoutElement 落点、Hidden 的
        /// SetActive、Dispose 的销毁对象都以它为准；内层 RectTransform 只承载视觉与
        /// box-preserving 膨胀。
        /// </summary>
        internal RectTransform LayoutHost
        {
            get => _layoutHost != null ? _layoutHost : RectTransform;
            set => _layoutHost = value;
        }

        /// <summary>包装时 = wrapper GO（SetActive / Destroy 的作用对象），否则 = 自身 GameObject。</summary>
        internal GameObject HostGameObject
            => _layoutHost != null ? _layoutHost.gameObject : GameObject;

        /// <summary>wrapper 存在时返回它（scale 变更脏标用），否则 null。仅 Screen 读。</summary>
        internal RectTransform _layoutHostForScaleDirty => _layoutHost;

        /// <summary>
        /// Whether this control's <see cref="UnityEngine.UI.Graphic"/> participates in a parent
        /// Btn / Tab / Toggle's state-driven <c>*Modulate</c> tint fan-out. Set
        /// <c>stateReact="false"</c> to opt this control (and its subtree) out — the installer then
        /// skips it (no modulate tint on hover / press / select / disable). Has no effect on the
        /// absolute <c>*Color</c> attributes (those apply to the source's bg only). Default <c>true</c>.
        /// </summary>
        [UIAttr, Preserve]
        public bool StateReact { get; set; } = true;

        /// <summary>
        /// The IR node this control was instantiated from — which src the author wrote it in and on
        /// which line (<see cref="ElementNode.OriginSrc"/> / <see cref="ElementNode.Line"/>), so a
        /// warning or error raised long after instantiation can still point at the markup (see
        /// <c>UILog</c>). Set by <c>ScreenInstantiator</c> before <see cref="OnAttached"/>; null on a
        /// control built outside it (a host's own default Scrollbar, tests).
        /// </summary>
        internal ElementNode SourceNode { get; set; }

        private readonly List<IControl> _children = new();
        private System.Collections.Generic.List<System.IDisposable> _subscriptions;

        // Virtual for a control whose visibility is a state of its own rather than SetActive — a
        // <Popover>, which is shown by opening it (spec 2026-10-19 §4.11).
        public virtual bool Hidden
        {
            get => !HostGameObject.activeSelf;
            set => HostGameObject.SetActive(!value);
        }

        public virtual bool Interactable
        {
            get => PeekInteractable;
            // Only flips interactable, NOT blocksRaycasts: a disabled control must still SWALLOW the
            // pointer (standard Unity disabled-Selectable behaviour), else the click leaks through to
            // whatever sits behind it — e.g. a modal backdrop whose OnPointerDown cancels (clicking a
            // disabled CenteredSlideBox button used to close the window). Toast-style click-through
            // overlays set blocksRaycasts=false directly on their own CanvasGroup instead.
            //
            // No group reads as interactable, so `true` on a control without one adds nothing. The
            // undeclared attribute is written as true on every pass and most controls are never
            // disabled: a group on each would be a component per control and one more raycast filter
            // per level of every hit test (spec 2026-09-17-common-attr-runtime-state-design §14).
            // Once there it stays — enabling again writes true on it.
            set
            {
                var group = FindGroup();
                if (group == null)
                {
                    if (value) return;
                    group = _canvasGroup = GameObject.AddComponent<CanvasGroup>();
                }
                group.interactable = value;
            }
        }

        // The group the state lives on: this control's, or one another part already put on the
        // GameObject (a <Suggestions> panel's, which its popup core fades; an <Animation>'s fade
        // group) — never a second one. Looked up again while there is none, so a group added after
        // the first pass is still the one disabling uses. TryGetComponent, not GetComponent: in the
        // Editor a missing component comes back as an allocated fake null, on every read of a control
        // that has none.
        private CanvasGroup FindGroup()
        {
            if (_canvasGroup == null && GameObject != null) GameObject.TryGetComponent(out _canvasGroup);
            return _canvasGroup;
        }

        /// <summary>
        /// The base <see cref="Interactable"/>, without virtual dispatch — what the last pass or code
        /// wrote. No group means nobody ever disabled it. Never adds a group.
        /// </summary>
        internal bool PeekInteractable
        {
            get
            {
                var group = FindGroup();
                return group == null || group.interactable;
            }
        }

        internal void AttachTo(GameObject go)
        {
            GameObject = go;
            RectTransform = go.GetComponent<RectTransform>()
                            ?? go.AddComponent<RectTransform>();
            // So a component anywhere in this tree (FxImage, a TMP label) can find the control that
            // owns it when it has something to warn about. Before OnAttached, which may already have.
            PromptUGUI.Application.UILog.Register(this);
            OnAttached();
        }

        public virtual void OnAttached() { }

        /// <summary>
        /// 实例化子节点时 ScreenInstantiator 用作 parent 的 Transform。
        /// 默认 = 自身 RectTransform；Animation 等需要"在 transform 树里多塞一层"的控件 override 它，
        /// 这样子节点 parent 到那一层，而不是自身根 GameObject。
        /// </summary>
        /// <remarks>必须返回一个 RectTransform — uGUI 子节点要求父也是 RectTransform。</remarks>
        protected internal virtual Transform ChildHostTransform => RectTransform;

        /// <summary>
        /// 在 <see cref="ControlAttributeApplier"/> 调用 <see cref="ApplyCommon"/> 之后再触发一次，
        /// 让一些控件在 Variant ReSolve / 初始 Apply 完成后做"恢复其它逻辑写入的 RectTransform / 组件状态"
        /// 这类收尾。默认实现为空；目前只有 SafeArea 重写。
        /// </summary>
        /// <summary>
        /// Called once at the start of every attribute-application pass, before any setter runs.
        ///
        /// <para>Needed because a setter firing is the only signal a control gets that an attribute
        /// exists — <c>ControlAttributeApplier</c> skips an attribute whose value does not resolve
        /// (<c>if (v == null) continue;</c>), so "the author stopped declaring this" arrives as
        /// silence. A control that has to react to absence — the procedural surface turning off when
        /// a variant-only <c>radius.mobile</c> goes inactive — clears its per-pass state here and
        /// reconciles in <see cref="OnAfterApply"/>. That is spec §8's "compute, don't latch".</para>
        /// </summary>
        internal virtual void OnBeforeApply() { }

        internal virtual void OnAfterApply() { }

        /// <summary>
        /// Called once a ReSolve has re-applied the whole Screen, this control's children included. A ReSolve
        /// applies a parent before its children — the build applies them the other way round — so a control that
        /// places its own children in <see cref="OnAfterApply"/> sees each of them re-applied, and moved back to
        /// its declared anchor, after it did; it places them again here. Default: nothing.
        /// </summary>
        internal virtual void OnScreenReSolved() { }

        /// <summary>
        /// True while <see cref="ControlAttributeApplier"/> is applying THIS control's attributes — from before
        /// <see cref="OnBeforeApply"/> to after <see cref="OnAfterApply"/>. A setter reads it to tell an XML
        /// replay (the pass will finish the job in <see cref="OnAfterApply"/>) from a write by code.
        /// </summary>
        internal bool InApplyPass { get; set; }

        /// <summary>
        /// Whether the last <see cref="ApplyCommon"/> left any axis of this control's size to
        /// <see cref="GetNativeSize"/> (or, in a stack, to the Graphic's own layout size): <c>size="native"</c>,
        /// or an unwritten axis that neither stretches, fills the stack's cross axis, nor sits in a Grid cell.
        /// Follows the declaration and the parent type only — never what the native size happened to be.
        /// An async sprite cannot size such an element (spec 2026-10-01-runtime-sprite-sets-design §7.5).
        /// </summary>
        internal bool SizeFromNative { get; private set; }

        /// <summary>
        /// Whether the last <see cref="ApplyCommon"/> sized either axis of this control by its content —
        /// <c>hug</c> / <c>clamp(min, hug, max)</c>, authored or injected (<see cref="ForcesHugHeight"/>).
        /// A control whose content sits below a node with no layout component reads it to decide whether
        /// that node has to pass the layout chain through (<c>&lt;ScrollList&gt;</c>'s Viewport).
        /// </summary>
        internal bool HugsContent => _hugsWidth || _hugsHeight;

        // The hug axes the last ApplyCommon wrote, with their clamp bounds (an open one is ±∞).
        private bool _hugsWidth, _hugsHeight;
        private Vector2 _hugMin, _hugMax;

        /// <summary>
        /// The size a hug <paramref name="axis"/> resolves to for <paramref name="content"/> — what the
        /// ClampFitter / HugElement will make of it. False when that axis does not hug.
        /// </summary>
        internal bool TryResolveHug(int axis, float content, out float size)
        {
            if (!(axis == 0 ? _hugsWidth : _hugsHeight))
            {
                size = 0f;
                return false;
            }
            size = Mathf.Max(0f, Mathf.Clamp(content, _hugMin[axis], _hugMax[axis]));
            return true;
        }

        /// <summary>
        /// 上次 <see cref="ControlAttributeApplier"/> 通过 DefaultTextAttr 写入的字符串。
        /// ReSolve 阶段拿来跟 <see cref="PeekDefaultText"/> 的当前值对比 —— 若当前值已被
        /// 调用方通过 setter 改掉(如 MessageBoxRequest.Bind 改 TextValue), 就不再被 XML
        /// 声明值覆盖；i18n locale 切换场景 (control 当前 text 还是上次 Apply 自己写的)
        /// 则正常重 Apply 翻译结果。仅 ControlAttributeApplier 读写。
        /// </summary>
        internal string _lastAppliedDefaultText;

        /// <summary>
        /// 返回 control 当前渲染的 default-text 字符串 (e.g. TMP_Text.text)。控件没有
        /// DefaultTextAttr 或文本未初始化时返回 null。仅 <see cref="ControlAttributeApplier"/>
        /// 用于检测 runtime 覆写。
        /// </summary>
        internal virtual string PeekDefaultText() => null;

        /// <summary>
        /// 上次 <see cref="ControlAttributeApplier"/> 通过 RuntimeStateAttr 应用并回读的归一化
        /// 字符串 (e.g. Tab.isOn / Slider.value)。ReSolve 阶段跟 <see cref="PeekRuntimeState"/>
        /// 当前值对比：相等 → runtime 没动过, Variant 覆盖正常重 Apply；不等 → 用户/代码改过,
        /// 不被 XML 声明值打回。仅 ControlAttributeApplier 读写。
        /// </summary>
        internal string _lastAppliedRuntimeState;

        /// <summary>
        /// The two runtime-owned COMMON attributes, same contract as <see cref="_lastAppliedRuntimeState"/>
        /// (spec 2026-09-17-common-attr-runtime-state-design): the value <see cref="ApplyCommon"/> last
        /// wrote, read back. Null until the attribute was first applied. A ReSolve compares the live
        /// value against it — different means code (or Tab.bind, Pages, a bind callback…) took the
        /// attribute over, and the declared value is not replayed; a locked pass leaves the baseline
        /// alone so the lock holds. 仅 ControlAttributeApplier 读写。
        /// </summary>
        internal bool? _lastAppliedHidden;
        internal bool? _lastAppliedInteractable;

        /// <summary>
        /// 动态子树（BindItems / Markdown 经 ScreenInstantiator.InstantiateNode 实例化）里
        /// 声明了 scale 的节点的几何基线。静态节点每次 ReSolve 先经 ApplyCommon 重置
        /// RectTransform 再做 box-preserving 补偿；动态节点属性只在实例化时 Apply 一次,
        /// 所以 Screen.ApplyScales 首次应用前捕获基线、之后每次先还原, 保证补偿不跨
        /// resize / Variant 切换累积。仅 <see cref="PromptUGUI.Application.Screen"/> 读写。
        /// </summary>
        internal (UnityEngine.Vector2 AnchorMin, UnityEngine.Vector2 AnchorMax,
                  UnityEngine.Vector2 SizeDelta, UnityEngine.Vector2 AnchoredPosition)?
            _dynamicScaleBaseline;

        /// <summary>
        /// 返回 control 当前运行时独占状态值的归一化字符串 (e.g. Tab.isOn → "true"/"false",
        /// Slider.value → invariant float)。没有 RuntimeStateAttr 的控件返回 null。
        /// 仅 <see cref="ControlAttributeApplier"/> 用于检测 runtime 覆写。
        /// </summary>
        internal virtual string PeekRuntimeState() => null;

        /// <summary>
        /// Applies the current locale's font to the text this control draws. A control that draws text joins
        /// <see cref="Internal.LocaleFonts"/> when it is attached and leaves it in <see cref="Dispose"/>; a locale
        /// switch calls this on every member.
        /// </summary>
        internal virtual void ApplyLocaleFont() { }

        internal void AddChild(IControl child)
        {
            _children.Add(child);
            if (child is Control c) c.Parent = this;
        }

        /// <summary>
        /// The control that owns this one in the description tree (null for a Screen root or a
        /// dynamically instantiated subtree root). Walked by <c>TriggerSourceResolver</c> to resolve
        /// an <c>@id</c> lexically — subtree, then each enclosing scope, then the Screen.
        /// </summary>
        internal Control Parent { get; private set; }

        public IReadOnlyList<IControl> Children => _children;

        private static readonly IReadOnlyDictionary<string, IControl> EmptyDict =
            new Dictionary<string, IControl>();

        private Dictionary<string, IControl> _scopedIds;

        public IReadOnlyDictionary<string, IControl> ScopedIds => _scopedIds ?? EmptyDict;

        public T Get<T>(string idPath) where T : class, IControl
        {
            var c = Get(idPath);
            return c as T ?? throw new System.InvalidCastException(
                $"control at '{idPath}' is {c?.GetType().Name ?? "null"}, not {typeof(T).Name}");
        }

        public IControl Get(string idPath)
        {
            if (string.IsNullOrEmpty(idPath))
                throw new System.ArgumentException("idPath is empty");
            var segs = idPath.Split('/');
            IControl current = this;
            foreach (var seg in segs)
            {
                if (!current.ScopedIds.TryGetValue(seg, out var next))
                    throw new System.Collections.Generic.KeyNotFoundException(
                        $"id '{seg}' not found under '{current.Id ?? current.GameObject?.name}'");
                current = next;
            }
            return current;
        }

        // 由 ScreenInstantiator 在 InsantiateRecursive 中调用：把模板内 id 累加到本 Control 的局部作用域
        internal void AddScopedId(string id, IControl c)
        {
            _scopedIds ??= new Dictionary<string, IControl>();
            _scopedIds[id] = c;
        }

        // 由 ScreenInstantiator 在遇到 IsTemplateInstanceRoot 节点时一次性挂载共享字典
        internal void ReplaceScopedIds(Dictionary<string, IControl> dict)
        {
            _scopedIds = dict;
        }

        public virtual UnityEngine.Vector2? GetNativeSize() => null;

        // BCS-D7 follow-up: when true, this control already carries a component that is itself a live
        // UnityEngine.UI.ILayoutElement (e.g. TMP on <Text>) and reports its preferred size dynamically
        // as the LayoutGroup pass constrains the cross axis. For such controls the one-time GetNativeSize
        // snapshot is not just redundant but harmful — pinned onto an explicit LayoutElement (priority 1)
        // it OUTRANKS the component's own intrinsic report (priority 0) and freezes the axis at its
        // instantiation-time measurement, so e.g. a wrap="true" <Text> can never grow past one line.
        // Controls that report this leave any author-omitted axis at the -1 sentinel inside a V/HStack,
        // letting the intrinsic ILayoutElement drive it. Default false: composite controls like <Btn>,
        // whose GetNativeSize computes "label width + padding" that no intrinsic ILayoutElement reports,
        // still need the snapshot. Only affects the LayoutGroup path (ApplyLayoutElement); free-positioning
        // still uses GetNativeSize so an omitted-size <Text> doesn't collapse to an invisible (0,0).
        protected internal virtual bool UsesIntrinsicLayoutSize => false;

        // DSS-D14: 作者省略 anchor= 时的默认 preset。基类返回 top-left（沿用既有行为）；
        // 容器类（Frame）覆写按 sizeSpec.HasWidth/HasHeight 决定每轴 stretch 还是 top/left。
        protected virtual AnchorPreset GetDefaultAnchor(SizeSpec sizeSpec)
            => new(AnchorVertical.Top, AnchorHorizontal.Left);

        /// <summary>
        /// Whether this control can take part in a parent LayoutGroup's flow at all. False makes
        /// every <c>flow</c> branch below behave as if the author had written <c>flow="false"</c> —
        /// for <c>&lt;Decor&gt;</c>, whose instances hang off the host's edges and have no business
        /// claiming a slot or contributing a preferred size.
        /// </summary>
        protected internal virtual bool ParticipatesInLayout => true;

        /// <summary>
        /// True when this control's own GameObject already publishes its content size to a parent
        /// LayoutGroup as an <c>ILayoutElement</c> — every layout-group container does, through the
        /// group component itself. A bare <c>hug</c> on such a control inside a stack is then exactly
        /// the "author omitted this axis" path and needs no extra component; only a bounded
        /// <c>clamp(min, hug, max)</c> does. False (the default) means hug has to be published by
        /// <c>HugElement</c> — a <c>&lt;ScrollList&gt;</c>, whose root is a fixed viewport with no
        /// layout element on it at all. Spec 2026-08-31-hug-reveal-flip-checked-design §1.4.3.
        /// </summary>
        protected internal virtual bool SelfReportsContentSize => false;

        /// <summary>
        /// True for a control whose vertical size is not the author's to give — today only
        /// <c>&lt;Collapsible&gt;</c>, whose height IS its header plus its body. The hug is injected
        /// in <see cref="ApplyCommon"/> rather than written by the author, so there is one source of
        /// truth for the panel's height and <c>PUI-COLLAPSIBLE-HEIGHT</c> can reject the other one.
        /// Skipped when the author anchor-stretches that axis: that is an explicit "the layout owns
        /// my height", and the fold then simply lives inside whatever height it was given.
        /// </summary>
        protected internal virtual bool ForcesHugHeight => false;

        /// <summary>
        /// True for a control that places and sizes itself — a <c>&lt;Popover&gt;</c>, which its popup
        /// core positions beside an anchor and its own fitter sizes (spec 2026-10-19 §5.8). Then
        /// <see cref="ApplyCommon"/> parses the size and hands it to <see cref="ApplyOwnSize"/>, writes
        /// <c>interactable</c>, and writes nothing else: anchor / pivot / margin are not even parsed (an
        /// ignored attribute must not fail the open), <c>hidden</c> is not applied (a
        /// <c>hidden.portrait</c> with no base would close it on rotation), no hug or clamp component is
        /// attached, and in a layout group it only opts out of the flow. <c>Screen</c> skips its
        /// <c>scale</c> as well.
        /// </summary>
        internal virtual bool OwnsGeometry => false;

        /// <summary>The parsed <c>size</c> / <c>width</c> / <c>height</c> of an <see cref="OwnsGeometry"/> control.</summary>
        internal virtual void ApplyOwnSize(SizeSpec sizeSpec) { }

        /// <summary>
        /// The <c>size</c> / <c>width</c> / <c>height</c> as declared, on every pass, before anything is resolved
        /// against the parent. For a control whose box another control writes but which still declares a size of its
        /// own — a table's <c>&lt;Column width&gt;</c> (spec 2026-12-09-scrolllist-table §4.1), whose list grows it past
        /// the declared width and needs that width back on the next layout.
        /// </summary>
        internal virtual void OnDeclaredSize(SizeSpec sizeSpec) { }

        // 通用属性应用（由 ScreenInstantiator 在子类自身属性应用之后调用）。
        // hidden / interactable 为 null = 本 pass 不写：未声明（hidden），或已被运行期接管
        // （ControlAttributeApplier 判定，spec 2026-09-17-common-attr-runtime-state-design）。
        public void ApplyCommon(string anchor, string size, string width, string height,
                                string margin, string pivot,
                                bool? hidden, bool? interactable, bool flow = true)
        {
            // Folded in once, up front, so the LayoutElement / fractional / preferred-size branches
            // below all read one answer rather than each remembering to ask twice.
            flow &= ParticipatesInLayout;

            var sizeSpec = SizeSpec.Parse(size, width, height);
            OnDeclaredSize(sizeSpec);

            if (OwnsGeometry)
            {
                ApplyOwnGeometry(sizeSpec, interactable);
                return;
            }

            SizeFromNative = false;
            if (sizeSpec.IsNativeWidth || sizeSpec.IsNativeHeight)
            {
                SizeFromNative = true;
                var native = GetNativeSize();
                if (native.HasValue)
                    sizeSpec = sizeSpec.WithNativeResolved(native.Value);
            }

            var preset = string.IsNullOrEmpty(anchor)
                ? GetDefaultAnchor(sizeSpec)
                : AnchorPreset.Parse(anchor);

            if (ForcesHugHeight && !preset.StretchY)
                sizeSpec = sizeSpec.WithHugHeight();

            sizeSpec.ValidateAgainst(preset);
            _hugsWidth = sizeSpec.IsHugWidth;
            _hugsHeight = sizeSpec.IsHugHeight;
            _hugMin = new Vector2(sizeSpec.MinWidth, sizeSpec.MinHeight);
            _hugMax = new Vector2(sizeSpec.MaxWidth, sizeSpec.MaxHeight);

            // spec §6.5: 父级是 VStack/HStack 时走 LayoutElement 通道；
            // GridLayoutGroup 例外（它直接用 cellSize，LayoutElement 在它下面被忽略）。
            var parentLg = LayoutHost.parent != null
                ? LayoutHost.parent.GetComponent<UnityEngine.UI.LayoutGroup>()
                : null;
            var parentIsGrid = parentLg is UnityEngine.UI.GridLayoutGroup;
            var parentIsAutoLayout = parentLg != null && !parentIsGrid;

            // flow="false"：子节点退出排版流。LayoutGroup（含 Grid）收集 rectChildren 时跳过
            // ignoreLayout 的子节点 → 它既不占排版空间也不贡献 preferred，anchor / margin /
            // size 走下面的自由定位分支，恢复完整语义（典型：Stack 里铺满的背景层 / 角标）。
            // 回流时清回 false（不摘组件），保 Variant 切换 / ReSolve 幂等。
            if (parentLg != null)
            {
                var flowLe = LayoutHost.gameObject.GetComponent<UnityEngine.UI.LayoutElement>();
                if (!flow)
                {
                    flowLe ??= LayoutHost.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
                    flowLe.ignoreLayout = true;
                }
                else if (flowLe != null)
                {
                    flowLe.ignoreLayout = false;
                }
            }

            // 百分比 ('%') 在任何 LayoutGroup 容器（V/HStack 或 Grid）里都无法表达：
            // - V/HStack 用的是 flex 权重，不是父尺寸百分比；
            // - Grid 用的是 cellSize，子节点的 anchor 直接被 GridLayoutGroup 覆写。
            // 给出可操作的提示：用加权 stretch + spacer 兄弟，或者移到自由定位父级。
            if ((parentIsAutoLayout || parentIsGrid) && flow
                && (sizeSpec.IsFractionalWidth || sizeSpec.IsFractionalHeight))
            {
                throw new System.ArgumentException(
                    "'%' (fractional) width/height cannot be used inside <VStack>/<HStack>/<Grid> — " +
                    "Unity LayoutGroup distributes by flex weight (or fixed cellSize for Grid), not parent percentage. " +
                    "Use a weighted stretch + spacer pattern instead: " +
                    "<Frame width=\"stretch\"/> <Btn width=\"stretch*2\"/> <Frame width=\"stretch\"/> " +
                    "gives a 25/50/25 split. " +
                    "Or move the child to a free-positioning parent (Frame/Screen) where '%' maps to anchor fractions. " +
                    "For a bounded range inside a stack write clamp(min, stretch, max), not clamp(min, N%, max).");
            }

            if (parentIsAutoLayout && flow)
            {
                ApplyLayoutElement(sizeSpec, preset);
                SyncClampFitter(sizeSpec, preset, margin, freePositioning: false);
                SyncHugElement(sizeSpec, inLayoutGroup: true);
                // anchor / pivot / sizeDelta / anchoredPosition: LayoutGroup 接管几何。
                // 作者写 anchor/margin 已经被 ScreenInstantiator 警告（spec §6.5）；这里静默跳过。
                // STW-D4: wrapper 模式下内层 RT 重置为全 stretch 基线——这是 ApplyScales
                // box-preserving 膨胀的输入（"ApplyCommon 先重置、ApplyScales 再膨胀"契约；
                // wrapper 本身的几何由 LayoutGroup 驱动）。
                if (_layoutHost != null)
                {
                    RectTransform.anchorMin = Vector2.zero;
                    RectTransform.anchorMax = Vector2.one;
                    RectTransform.pivot = new Vector2(0.5f, 0.5f);
                    RectTransform.sizeDelta = Vector2.zero;
                    RectTransform.anchoredPosition = Vector2.zero;
                }
            }
            else
            {
                // 'stretch' 关键字只在 V/HStack 子节点上有意义（映射到 LayoutElement.flexibleX=1）。
                // 自由布局父级（Frame/Screen/Grid）下没有 flex weight 概念，作者真要拉伸应改用 anchor="stretch"。
                // 静默忽略会让作者以为生效了，所以显式抛错。
                if (sizeSpec.IsFlexibleWidth || sizeSpec.IsFlexibleHeight)
                    throw new System.ArgumentException(
                        "'stretch' on width/height is only valid inside <VStack>/<HStack>; " +
                        "use anchor=\"stretch\" (or anchor=\"X-stretch\") + margin for free-positioning containers " +
                        "— for a bounded range here write clamp(min, N%, max), not clamp(min, stretch, max)");

                // BCS-D7: 自由定位 + anchor 两轴都不 stretch + 至少一轴没写 →
                // 若控件能提供 native size (GetNativeSize)，缺失的轴用 native 填，已写的轴保留作者值。
                // 避免 sizeDelta=(0,0) 不可见，并支持 CSS 直觉：写 height、width 仍按内容自适应。
                // size="native" 关键字处理在前 (IsNativeWidth/Height)，两条互斥。
                if (!preset.StretchX && !preset.StretchY
                    && (!sizeSpec.HasWidth || !sizeSpec.HasHeight))
                {
                    // A Grid cell's size is GridLayoutGroup's cellSize, whatever the fallback writes here.
                    if (!(parentIsGrid && flow)) SizeFromNative = true;
                    var nativeFallback = GetNativeSize();
                    if (nativeFallback.HasValue)
                    {
                        sizeSpec = sizeSpec.WithFallbackForMissing(nativeFallback.Value);
                    }
                }

                AnchorResolver.Resolve(preset,
                    out var aMin, out var aMax, out var p);

                // 分数尺寸 (e.g. width="50%") 把 anchor 改成父容器的子区间。
                // 对应轴的 pivot 强制 0.5，让 MarginResolver 的 stretch 路径（对称偏移公式）直接复用；
                // sizeDelta 由 margin 之差驱动，0 margin 时为 0（完全 anchor 驱动）。
                if (sizeSpec.IsFractionalWidth)
                {
                    ComputeFractionalAnchor(preset.H, sizeSpec.WidthFraction,
                        out var min, out var max);
                    aMin.x = min; aMax.x = max;
                    p.x = 0.5f;
                }
                if (sizeSpec.IsFractionalHeight)
                {
                    ComputeFractionalAnchor(preset.V, sizeSpec.HeightFraction,
                        out var min, out var max);
                    aMin.y = min; aMax.y = max;
                    p.y = 0.5f;
                }

                RectTransform.anchorMin = aMin;
                RectTransform.anchorMax = aMax;

                if (!string.IsNullOrEmpty(pivot))
                {
                    var parts = pivot.Split(',');
                    if (parts.Length != 2)
                        throw new System.ArgumentException(
                            $"pivot '{pivot}' must be 'x,y' (two comma-separated numbers in 0..1, e.g. '0.5,0.5')");
                    RectTransform.pivot = new Vector2(
                        ParsePivotComponent(parts[0], pivot, "x"),
                        ParsePivotComponent(parts[1], pivot, "y"));
                }
                else
                {
                    RectTransform.pivot = p;
                }

                // 分数轴行为上等同 stretch（在子区间内由 margin 收缩），MarginResolver 的 stretch 分支
                // 公式刚好满足：sizeDelta = -(l+r)（无 margin 则 0），anchoredPosition = (l-r)/2（对称居中）。
                // 这里合成一个"有效 preset"——把分数轴标记为 stretch——让 MarginResolver 走那条分支。
                var effectivePreset = new AnchorPreset(
                    sizeSpec.IsFractionalHeight ? AnchorVertical.Stretch : preset.V,
                    sizeSpec.IsFractionalWidth ? AnchorHorizontal.Stretch : preset.H);

                var lr = MarginResolver.Resolve(effectivePreset, sizeSpec, margin);

                // A hug axis has no baseline to write: MarginResolver would put a 0-sized rect there
                // (hug carries no number), and the fitter would then have to undo it on the next
                // layout pass — so every ReSolve would dirty the layout even when nothing changed,
                // breaking LGC-D18. Leave the axis exactly as the fitter last left it; anything that
                // really changes it (anchor / pivot / margin / content) resizes the rect and dirties
                // the fitter through OnRectTransformDimensionsChange anyway.
                var anchoredPosition = lr.AnchoredPosition;
                var sizeDelta = lr.SizeDelta;
                if (sizeSpec.IsHugWidth)
                {
                    anchoredPosition.x = RectTransform.anchoredPosition.x;
                    sizeDelta.x = RectTransform.sizeDelta.x;
                }
                if (sizeSpec.IsHugHeight)
                {
                    anchoredPosition.y = RectTransform.anchoredPosition.y;
                    sizeDelta.y = RectTransform.sizeDelta.y;
                }
                RectTransform.anchoredPosition = anchoredPosition;
                RectTransform.sizeDelta = sizeDelta;

                // clamp(min, N%, max): the baseline above is the plain % geometry; the fitter owns the
                // clamped axis from here on (spec 2026-08-30-clamp-size-design §5.1 / §6.3).
                // hug / clamp(min, hug, max): same component, Hug mode — the baseline it replaces is
                // the 0-sized point-anchor rect MarginResolver just wrote (FND §1.4.2).
                //
                // A Grid child is excluded: GridLayoutGroup owns its children's rects outright
                // (cellSize), so a fitter there would only fight it — the same reason '%' is rejected
                // above. Out-of-flow children (flow="false") ARE free-positioning and keep the fitter.
                var gridDriven = parentIsGrid && flow;
                SyncClampFitter(sizeSpec, preset, margin, freePositioning: !gridDriven);
                SyncHugElement(sizeSpec, inLayoutGroup: false);
            }

            if (hidden.HasValue) Hidden = hidden.Value;
            if (interactable.HasValue) Interactable = interactable.Value;
        }

        // The OwnsGeometry branch of ApplyCommon: the size goes to the control, the rest stays untouched.
        private void ApplyOwnGeometry(SizeSpec sizeSpec, bool? interactable)
        {
            SizeFromNative = false;
            _hugsWidth = sizeSpec.IsHugWidth;
            _hugsHeight = sizeSpec.IsHugHeight;
            _hugMin = new Vector2(sizeSpec.MinWidth, sizeSpec.MinHeight);
            _hugMax = new Vector2(sizeSpec.MaxWidth, sizeSpec.MaxHeight);

            // A layout group would give it a slot and count its size: it never takes part in a flow.
            // Explicit null check — in the Editor a missing component is a fake null that `??` keeps.
            var parent = LayoutHost.parent;
            if (parent != null && parent.GetComponent<UnityEngine.UI.LayoutGroup>() != null)
            {
                var le = LayoutHost.gameObject.GetComponent<UnityEngine.UI.LayoutElement>();
                if (le == null) le = LayoutHost.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
                le.ignoreLayout = true;
            }

            ApplyOwnSize(sizeSpec);
            if (interactable.HasValue) Interactable = interactable.Value;
        }

        private static float ParsePivotComponent(string component, string pivot, string axis)
        {
            if (!float.TryParse(component.Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var v))
                throw new System.ArgumentException(
                    $"pivot '{pivot}': {axis} component '{component.Trim()}' is not a number " +
                    "(expected 'x,y' in 0..1, e.g. '0.5,0.5')");
            return v;
        }

        private void ApplyLayoutElement(SizeSpec sizeSpec, AnchorPreset preset)
        {
            // DSS-D16: 父级 V/HStack 的 cross 轴上，作者没写 size 且 preset 默认 stretch（来自 GetDefaultAnchor）
            // → LE 在该轴 preferred=0, flexible=1（CSS flex `align-items: stretch` 直译）。
            // 只 Frame 默认 anchor 会让 preset.Stretch* 在没 size 时为 true；其他控件保持 (Top, Left)，不触发。
            var parentHv = LayoutHost.parent != null
                ? LayoutHost.parent.GetComponent<UnityEngine.UI.HorizontalOrVerticalLayoutGroup>()
                : null;
            // FND §1.4.3: a hug axis is authored but carries no number — it is published by
            // HugElement (or, on a self-reporting container, by the node's own LayoutGroup), never
            // by the LayoutElement written here. Treat it as "not written" throughout this method so
            // it neither pins a 0 preferred size nor swallows the other axis's native fallback.
            var hasW = sizeSpec.HasWidth && !sizeSpec.IsHugWidth;
            var hasH = sizeSpec.HasHeight && !sizeSpec.IsHugHeight;

            var fillCrossX = parentHv is UnityEngine.UI.VerticalLayoutGroup && preset.StretchX && !hasW;
            var fillCrossY = parentHv is UnityEngine.UI.HorizontalLayoutGroup && preset.StretchY && !hasH;

            // An unwritten axis that neither hugs nor fills the cross axis is sized by the content: the native
            // snapshot below, or — native null — the Graphic's own ILayoutElement (LGC-D9). Either way the sprite.
            if ((!hasW && !sizeSpec.IsHugWidth && !fillCrossX) || (!hasH && !sizeSpec.IsHugHeight && !fillCrossY))
                SizeFromNative = true;

            // 决策 LGC-D8 + BCS-D6 + BCS-D7 partial-write:
            // 任一轴没写 → 询问 GetNativeSize 作为该轴 fallback；写了的轴保留作者值。
            // 决策 LGC-D9: 没 native 时该轴留在 -1 哨兵值，让 Image/TMP 自带 ILayoutElement 主导。
            // UsesIntrinsicLayoutSize controls (e.g. <Text>) skip the native snapshot on any omitted
            // axis and leave it at the -1 sentinel so their own live ILayoutElement drives that axis.
            var needNativeFallback = (!hasW || !hasH) && !UsesIntrinsicLayoutSize;
            var native = needNativeFallback ? GetNativeSize() : null;
            var hasNative = native.HasValue;

            // 是否需要 LE：作者写了 size、或 native fallback 命中、或需要 cross 轴 fill。
            // 都不需要时若有残留 LE（Variant 切换可能挂过）→ 清回 -1。
            // hug 轴不算（HugElement 负责），否则纯 hug 的节点会挂一个全 -1 的空 LE。
            var needLE = hasW || hasH
                         || (hasNative && !(sizeSpec.IsHugWidth && sizeSpec.IsHugHeight))
                         || fillCrossX || fillCrossY;

            var le = LayoutHost.gameObject.GetComponent<UnityEngine.UI.LayoutElement>();
            if (!needLE)
            {
                if (le != null) WriteLayoutElement(le, -1f, -1f, -1f, -1f, -1f, -1f);
                return;
            }

            // 决策 LGC-D10: 两轴都从 -1 基线起算，清掉前一次 Variant 的残留约束。
            // 决策 LGC-D17: 显式、非 flexible 的尺寸要钉 min = preferred，否则 LayoutGroup 空间
            // 紧张时会用共享插值系数把固定尺寸子节点一起压缩（min 默认 -1=0 → 有收缩余地），
            // 违背"strictly NxN"契约。stretch/native fallback/cross-fill 轴保持 -1（可收缩）。
            var prefW = -1f;
            var prefH = -1f;
            var flexW = -1f;
            var flexH = -1f;
            var minW = -1f;
            var minH = -1f;

            if (hasW)
            {
                if (sizeSpec.IsFlexibleWidth)
                {
                    // stretch / stretch*N: 让 LayoutGroup 把剩余空间按权重分给该子节点（VerticalLayoutGroup 跨轴
                    // 在 flexible>0 时把 requiredSpace 抬到容器内宽，HorizontalLayoutGroup 主轴则按
                    // flexible 权重分配剩余空间）。preferred=0 让 base 部分不抢权重。
                    //
                    // clamp(min, stretch, max)（spec 2026-08-30-clamp-size-design §5.2）：uGUI 主轴按
                    // lerp(min, preferred, t) 分配、交叉轴取 clamp(内宽, min, preferred)，所以
                    // min/preferred 就是 clamp 本身；有限上限时 flexible 必须为 0（否则越过 preferred），
                    // 上限开放时保留权重 —— 那是"带下限的 stretch"。这是 LGC-D17 之外唯一受支持的
                    // 可收缩区间。
                    ClampedFlexible(sizeSpec.IsClampedWidth, sizeSpec.MinWidth, sizeSpec.MaxWidth,
                        sizeSpec.WeightWidth, out prefW, out flexW, out minW);
                }
                else
                {
                    prefW = sizeSpec.Width;
                    flexW = 0f;
                    minW = sizeSpec.Width;
                }
            }
            else if (hasNative && !sizeSpec.IsHugWidth)
            {
                prefW = native.Value.x;
                // flexW 保持 -1（"无意见"），与历史 both-missing native 路径一致
            }

            if (hasH)
            {
                if (sizeSpec.IsFlexibleHeight)
                {
                    ClampedFlexible(sizeSpec.IsClampedHeight, sizeSpec.MinHeight, sizeSpec.MaxHeight,
                        sizeSpec.WeightHeight, out prefH, out flexH, out minH);
                }
                else
                {
                    prefH = sizeSpec.Height;
                    flexH = 0f;
                    minH = sizeSpec.Height;
                }
            }
            else if (hasNative && !sizeSpec.IsHugHeight)
            {
                prefH = native.Value.y;
            }

            // DSS-D16: cross 轴 fill — 必须在 HasWidth/HasHeight 与 native 分支之后，
            // 因为它要把 preferred/-1 覆写成 0+flex=1。
            if (fillCrossX) { prefW = 0f; flexW = 1f; }
            if (fillCrossY) { prefH = 0f; flexH = 1f; }

            le ??= LayoutHost.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
            WriteLayoutElement(le, prefW, prefH, flexW, flexH, minW, minH);
        }

        // stretch / stretch*N → (0, weight, -1); clamp(min, stretch, max) → (max, 0, min);
        // clamp(min, stretch*N, _) → (0, N, min). Open bounds map back to the LayoutElement sentinels.
        private static void ClampedFlexible(bool clamped, float min, float max, float weight,
            out float preferred, out float flexible, out float minimum)
        {
            if (!clamped)
            {
                preferred = 0f;
                flexible = weight;
                minimum = -1f;
                return;
            }
            var capped = !float.IsPositiveInfinity(max);
            preferred = capped ? max : 0f;
            flexible = capped ? 0f : weight;
            minimum = float.IsNegativeInfinity(min) ? -1f : min;
        }

        // 六个值一次算完再写。
        //
        // 决策 LGC-D18: LayoutElement 的 setter 自带 change guard —— 只有值真的变了才 SetDirty()
        // → LayoutRebuilder.MarkLayoutForRebuild：沿父链上溯到最外层布局根，每层
        // GetComponents(ILayoutGroup)，末尾还要 GetComponents(ILayoutElement) 验证自己。
        // 之前的写法是"先把六个全置 -1、再写真值"，稳态 ReSolve 里每个属性照样变两次 ——
        // 一个值没变，却每节点白脏 6 次。先算后写让那个 guard 真正生效：值没变的一遍完全免费。
        // 契约由 LayoutRebuildDirtyTests 钉住。
        private static void WriteLayoutElement(UnityEngine.UI.LayoutElement le,
            float preferredWidth, float preferredHeight,
            float flexibleWidth, float flexibleHeight,
            float minWidth, float minHeight)
        {
            le.preferredWidth = preferredWidth;
            le.preferredHeight = preferredHeight;
            le.flexibleWidth = flexibleWidth;
            le.flexibleHeight = flexibleHeight;
            le.minWidth = minWidth;
            le.minHeight = minHeight;
        }

        // Attaches / updates / retires the ClampFitter for width="clamp(min, N%, max)" (free-positioning
        // only — inside a LayoutGroup the clamp lives in LayoutElement min/preferred, see
        // ApplyLayoutElement). The component stays attached once created and is only enabled/disabled,
        // so a Variant flip between clamp and numeric keeps ReSolve idempotent (same rule as the
        // residual LayoutElement reset above). ClampFitter.SetAxis dirties only on a real spec change.
        private void SyncClampFitter(SizeSpec sizeSpec, AnchorPreset preset, string margin, bool freePositioning)
        {
            var fitter = RectTransform.GetComponent<Internal.ClampFitter>();
            var wantX = freePositioning && (sizeSpec.IsClampedWidth || sizeSpec.IsHugWidth);
            var wantY = freePositioning && (sizeSpec.IsClampedHeight || sizeSpec.IsHugHeight);
            if (!wantX && !wantY)
            {
                if (fitter == null) return;
                fitter.ClearAxis(0);
                fitter.ClearAxis(1);
                fitter.enabled = false;
                return;
            }

            MarginResolver.Parse(margin, out var mt, out var mr, out var mb, out var ml);
            fitter ??= RectTransform.gameObject.AddComponent<Internal.ClampFitter>();
            fitter.enabled = true;
            fitter.ContentSize = HugContent();
            if (wantX)
                fitter.SetAxis(0, true,
                    sizeSpec.IsHugWidth ? Internal.ClampMode.Hug : Internal.ClampMode.Fraction,
                    sizeSpec.WidthFraction,
                    sizeSpec.MinWidth, sizeSpec.MaxWidth, ml, mr, ToClampAlign(preset.H));
            else
                fitter.ClearAxis(0);
            if (wantY)
                fitter.SetAxis(1, true,
                    sizeSpec.IsHugHeight ? Internal.ClampMode.Hug : Internal.ClampMode.Fraction,
                    sizeSpec.HeightFraction,
                    sizeSpec.MinHeight, sizeSpec.MaxHeight, mb, mt, ToClampAlign(preset.V));
            else
                fitter.ClearAxis(1);
        }

        // Cached so replaying ApplyCommon doesn't allocate a delegate per pass. Null for controls
        // that cannot hug — the fitter then falls back to this node's own preferred size, which is
        // what a layout-group container would have answered anyway.
        private System.Func<int, float> _hugContent;

        private System.Func<int, float> HugContent()
            => _hugContent ??= this is Internal.IHugContent h ? h.ContentSize : null;

        /// <summary>
        /// Attaches / updates / retires the <see cref="Internal.HugElement"/> that publishes a hug
        /// axis to a parent LayoutGroup (FND §1.4.3). Only needed where the node does not already
        /// report its own content size (<see cref="SelfReportsContentSize"/>), or where bounds have
        /// to be applied (<c>clamp(min, hug, max)</c>). Like the ClampFitter it is disabled rather
        /// than destroyed, so a Variant flip between hug and a number stays idempotent.
        /// </summary>
        private void SyncHugElement(SizeSpec sizeSpec, bool inLayoutGroup)
        {
            var selfReports = SelfReportsContentSize;
            var wantX = inLayoutGroup && sizeSpec.IsHugWidth
                        && (sizeSpec.IsClampedWidth || !selfReports);
            var wantY = inLayoutGroup && sizeSpec.IsHugHeight
                        && (sizeSpec.IsClampedHeight || !selfReports);

            var element = LayoutHost.GetComponent<Internal.HugElement>();
            if (!wantX && !wantY)
            {
                if (element == null) return;
                element.ClearAxis(0);
                element.ClearAxis(1);
                element.enabled = false;
                return;
            }

            var content = HugContent();
            element ??= LayoutHost.gameObject.AddComponent<Internal.HugElement>();
            element.enabled = true;
            if (wantX)
                element.SetAxis(0, true, sizeSpec.MinWidth, sizeSpec.MaxWidth, content);
            else
                element.ClearAxis(0);
            if (wantY)
                element.SetAxis(1, true, sizeSpec.MinHeight, sizeSpec.MaxHeight, content);
            else
                element.ClearAxis(1);
        }

        private static Internal.ClampAlign ToClampAlign(AnchorHorizontal h) => h switch
        {
            AnchorHorizontal.Left => Internal.ClampAlign.Low,
            AnchorHorizontal.Right => Internal.ClampAlign.High,
            _ => Internal.ClampAlign.Center,   // Stretch is rejected by ValidateAgainst before we get here
        };

        private static Internal.ClampAlign ToClampAlign(AnchorVertical v) => v switch
        {
            AnchorVertical.Bottom => Internal.ClampAlign.Low,
            AnchorVertical.Top => Internal.ClampAlign.High,
            _ => Internal.ClampAlign.Center,
        };

        // 把 anchor 预设里的"端点"对齐方式 + 分数 转成具体的 anchorMin/Max 子区间。
        // 入参：H/V 的端点（Left/Right/Top/Bottom/Center/Stretch），分数 0..1
        // 出参：父空间的 [min, max] 子区间
        //   left/bottom  → [0, f]
        //   right/top    → [1-f, 1]
        //   center       → [(1-f)/2, (1+f)/2]
        //   stretch      → 由 ValidateAgainst 提前拒掉（HasX + StretchX 冲突），这里走不到
        private static void ComputeFractionalAnchor(AnchorHorizontal h, float fraction,
            out float min, out float max)
        {
            switch (h)
            {
                case AnchorHorizontal.Left:
                    min = 0f;
                    max = fraction;
                    break;
                case AnchorHorizontal.Right:
                    min = 1f - fraction;
                    max = 1f;
                    break;
                case AnchorHorizontal.Center:
                    min = (1f - fraction) * 0.5f;
                    max = (1f + fraction) * 0.5f;
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(
                        nameof(h), "fractional + stretch on same axis is rejected by ValidateAgainst");
            }
        }

        private static void ComputeFractionalAnchor(AnchorVertical v, float fraction,
            out float min, out float max)
        {
            switch (v)
            {
                case AnchorVertical.Bottom:
                    min = 0f;
                    max = fraction;
                    break;
                case AnchorVertical.Top:
                    min = 1f - fraction;
                    max = 1f;
                    break;
                case AnchorVertical.Center:
                    min = (1f - fraction) * 0.5f;
                    max = (1f + fraction) * 0.5f;
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(
                        nameof(v), "fractional + stretch on same axis is rejected by ValidateAgainst");
            }
        }

        // ───── UI sound cues (spec 2026-11-23-ui-sfx-cues) ─────

        /// <summary>
        /// This element's <c>sfx=</c> as the last attribute pass resolved it — written on every pass, so a cleared variant
        /// or theme falls back to <see cref="PromptUGUI.Lint.SfxSpec.Empty"/> (the default sound).
        /// </summary>
        internal PromptUGUI.Lint.SfxSpec Sfx { get; private set; } = PromptUGUI.Lint.SfxSpec.Empty;

        // The last malformed value warned about: one warning per node and value, not one per pass or per row.
        private string _sfxWarned;
        private string _sfxKind;

        /// <summary>Called by <c>ControlAttributeApplier</c> on every pass with the resolved value (null = not written).</summary>
        internal void ApplySfx(string value)
        {
            if (PromptUGUI.Lint.SfxRules.TryParse(value, out var spec, out var error))
            {
                Sfx = spec;
                return;
            }
            Sfx = PromptUGUI.Lint.SfxSpec.Empty;
            if (_sfxWarned == value) return;
            _sfxWarned = value;
            PromptUGUI.Application.UILog.Warn(this,
                $"[{PromptUGUI.Lint.SfxRules.ValueCode}] sfx=\"{value}\" {error}; playing the default sounds.");
        }

        /// <summary>The <c>kind</c> of this control's cues and default keys: its tag in lower case (<c>Btn</c> → <c>btn</c>).</summary>
        internal string SfxKind => _sfxKind ??= (SourceNode?.Tag ?? GetType().Name).ToLowerInvariant();

        /// <summary>
        /// Raises a cue for <paramref name="action"/> on this control, its key looked up on this element and then on
        /// <paramref name="next"/> (spec §5.3). Nothing while its Screen is closing (§7.14). False when muted or gated.
        /// </summary>
        internal bool RaiseSfx(string action, Control next = null, string kind = null)
        {
            var screen = PromptUGUI.Application.UI.OwnerScreenOf(this);
            if (screen != null && screen.IsClosing) return false;
            return PromptUGUI.Application.UI.Sfx.Raise(kind ?? SfxKind, action, this, null, screen, Sfx, next?.Sfx);
        }

        /// <summary>
        /// A cue that closes a pair a user action opened — a hold's <c>hold-cancel</c> after its <c>hold</c> (spec 2026-12-13-btn-hold
        /// HOLD-D17): raised also while the Screen closes and from teardown, so a charge sound is always told to stop.
        /// </summary>
        internal bool RaiseSfxEvenWhileClosing(string action)
        {
            var screen = PromptUGUI.Application.UI.OwnerScreenOf(this);
            return PromptUGUI.Application.UI.Sfx.Raise(SfxKind, action, this, null, screen, Sfx, null);
        }

        /// <summary>
        /// For a custom control: raise a sound cue for a user action of its own, resolved against its <c>sfx=</c> like a
        /// built-in control's (spec §6.1). The kind is the registered tag in lower case. Call it for real user input only —
        /// never from code paths, attribute passes or initial state.
        /// </summary>
        protected void RaiseSfxCue(string action) => RaiseSfx(action);

        // ───── drag and drop (spec 2026-11-16-drag-drop §5–§7) ─────

        /// <summary>
        /// What this control stands for in a drag and drop — the item a source carries, the slot a target is.
        /// C# only; read into <see cref="DragInfo.Data"/> / <see cref="DragInfo.TargetData"/>.
        /// </summary>
        public object DragData { get; set; }

        /// <summary>
        /// As a target: whether it takes the drag in <see cref="DragInfo"/> (its <see cref="DragInfo.Target"/> is this
        /// control), on top of the <c>drop=</c> kinds. Asked once per drag, when it is lifted; null = yes. A refusal
        /// shows as <c>drop-deny</c> while the drag hovers here.
        /// </summary>
        public System.Func<DragInfo, bool> CanDrop { get; set; }

        private R3.Subject<DropEvent> _drop;

        /// <summary>
        /// As a target: an accepted drop landed here. Raised before <c>UI.Drag.OnDrop</c>, with the structure already
        /// back to normal — push the new data right there, or <see cref="DropEvent.Defer"/>.
        /// </summary>
        public R3.Observable<DropEvent> OnDrop => _drop ??= new R3.Subject<DropEvent>();

        internal void RaiseDrop(DropEvent e) => _drop?.OnNext(e);

        internal const float DefaultDragDuration = 0.18f;

        private string _dragKind;
        private string _dropKinds;
        private Internal.DragSource _dragSource;
        private Internal.DropTargetMarker _dropTarget;

        /// <summary>
        /// <c>drag</c>: this control can be picked up and dragged; the kind decides which <c>drop</c> targets take it.
        /// null / <c>"none"</c> = not draggable. A bad value is reported (<c>PUI-DRAG-VALUE</c>) and the previous one kept.
        /// </summary>
        [UIAttr("drag"), Preserve]
        public string DragKind
        {
            get => _dragKind;
            set
            {
                if (!PromptUGUI.Lint.DragDropRules.TryParseKind(value, out var kind, out var error))
                {
                    PromptUGUI.Application.UILog.Warn(this,
                        $"[{PromptUGUI.Lint.DragDropRules.ValueCode}] drag='{value}' {error}; keeping " +
                        (_dragKind == null ? "none." : $"'{_dragKind}'."));
                    return;
                }
                if (kind == _dragKind) return;
                _dragKind = kind;
                if (kind != null) EnsureDragSource();
                SetDragHit(persistent: kind != null);
                if (kind == null) Internal.DragSession.OnSourceTurnedOff(this);
            }
        }

        /// <summary>
        /// <c>drop</c>: the kinds this control takes, separated by spaces or commas; <c>*</c> = any kind; null /
        /// <c>"none"</c> = none.
        /// </summary>
        [UIAttr("drop"), Preserve]
        public string DropKinds
        {
            get => _dropKinds;
            set
            {
                if (!PromptUGUI.Lint.DragDropRules.TryParseDropKinds(value, out var kinds, out var any, out var error))
                {
                    PromptUGUI.Application.UILog.Warn(this,
                        $"[{PromptUGUI.Lint.DragDropRules.ValueCode}] drop='{value}': {error}; keeping " +
                        (_dropKinds == null ? "none." : $"'{_dropKinds}'."));
                    return;
                }
                var on = kinds != null || any;
                _dropKinds = on ? value.Trim() : null;
                if (on) EnsureDropTarget().SetKinds(kinds, any);
                else if (_dropTarget != null) _dropTarget.SetKinds(null, false);
            }
        }

        /// <summary>Seconds the pointer must stay down before a lift; &lt; 0 = <c>auto</c> (spec §5.1).</summary>
        internal float DragHold { get; private set; } = -1f;

        /// <summary>Id of the node a lift has to start on; null = anywhere on the source.</summary>
        internal string DragHandle { get; private set; }

        /// <summary>Length of the landing / going-home flight.</summary>
        internal float DragDuration { get; private set; } = DefaultDragDuration;

        /// <summary>
        /// Id of the picture inside the source (or the source itself) that follows the pointer while the source stays
        /// where it is; null = the source itself is carried (spec 2026-12-12-drag-ghost §4).
        /// </summary>
        internal string DragGhost { get; private set; }

        /// <summary>The box that picture is fitted into, in canvas units; null = the node's own size on screen.</summary>
        internal Vector2? DragGhostSize { get; private set; }

        /// <summary><c>dragHold</c>: <c>auto</c> (mouse 0, a finger in a scroller 0.4s) or a duration.</summary>
        [UIAttr("dragHold"), Preserve]
        public string DragHoldAttr
        {
            set
            {
                if (string.IsNullOrEmpty(value) || value.Trim() == "auto")
                {
                    DragHold = -1f;
                    return;
                }
                if (TryParseDragSeconds(value, out var s)) DragHold = s;
                else
                    PromptUGUI.Application.UILog.Warn(this,
                        $"[{PromptUGUI.Lint.DragDropRules.ValueCode}] dragHold='{value}' is not 'auto' or a duration " +
                        "(0.4s / 400ms / 0.4); keeping the previous value.");
            }
        }

        /// <summary><c>dragHandle</c>: id of the node inside the source a lift has to start on.</summary>
        [UIAttr("dragHandle"), Preserve]
        public string DragHandleAttr
        {
            set => DragHandle = string.IsNullOrEmpty(value) ? null : value.Trim();
        }

        /// <summary><c>dragDuration</c>: the landing / going-home flight; <c>0</c> = instant.</summary>
        [UIAttr("dragDuration"), Preserve]
        public string DragDurationAttr
        {
            set
            {
                if (TryParseDragSeconds(value, out var s)) DragDuration = s;
                else
                    PromptUGUI.Application.UILog.Warn(this,
                        $"[{PromptUGUI.Lint.DragDropRules.ValueCode}] dragDuration='{value}' is not a duration " +
                        "(0.18s / 180ms / 0.18); keeping the previous value.");
            }
        }

        /// <summary>
        /// <c>dragGhost</c>: id of an <c>&lt;Image&gt;</c> / <c>&lt;Icon&gt;</c> / <c>&lt;RawImage&gt;</c> inside the source — a copy
        /// of it follows the pointer and the source stays put; <c>none</c> = off.
        /// </summary>
        [UIAttr("dragGhost"), Preserve]
        public string DragGhostAttr
        {
            set => DragGhost = PromptUGUI.Lint.DragDropRules.ParseGhost(value);
        }

        /// <summary><c>dragGhostSize</c>: <c>WxH</c> the picture is fitted into (uniformly); <c>auto</c> = its size on screen.</summary>
        [UIAttr("dragGhostSize"), Preserve]
        public string DragGhostSizeAttr
        {
            set
            {
                if (PromptUGUI.Lint.DragDropRules.TryParseGhostSize(value, out var size, out var error))
                    DragGhostSize = size.HasValue ? new Vector2(size.Value.W, size.Value.H) : null;
                else
                    PromptUGUI.Application.UILog.Warn(this,
                        $"[{PromptUGUI.Lint.DragDropRules.ValueCode}] dragGhostSize='{value}' {error}; keeping the previous value.");
            }
        }

        private static bool TryParseDragSeconds(string value, out float seconds)
        {
            seconds = 0f;
            if (value == null || !PromptUGUI.Lint.DragDropRules.IsDuration(value, allowAuto: false)) return false;
            seconds = Mathf.Max(0f, Internal.AnimationSpec.ParseSeconds(value));
            return true;
        }

        /// <summary>The target marker, once this control declared <c>drop</c>.</summary>
        internal Internal.DropTargetMarker DropTarget => _dropTarget;

        /// <summary>
        /// The gesture component of a drag source — installed when the XML declares <c>drag</c> in any variant
        /// (<c>ScreenInstantiator</c>, before the hooks inside resolve) or when the kind is set.
        /// </summary>
        internal Internal.DragSource EnsureDragSource()
        {
            if (_dragSource != null) return _dragSource;
            if (GameObject == null) return null;
            _dragSource = GameObject.GetComponent<Internal.DragSource>();
            if (_dragSource == null) _dragSource = GameObject.AddComponent<Internal.DragSource>();
            _dragSource.Owner = this;
            return _dragSource;
        }

        /// <summary>The marker of a drop target — installed like <see cref="EnsureDragSource"/>.</summary>
        internal Internal.DropTargetMarker EnsureDropTarget()
        {
            if (_dropTarget != null) return _dropTarget;
            if (GameObject == null) return null;
            _dropTarget = GameObject.GetComponent<Internal.DropTargetMarker>();
            if (_dropTarget == null) _dropTarget = GameObject.AddComponent<Internal.DropTargetMarker>();
            _dropTarget.Owner = this;
            Internal.DragSession.Register(_dropTarget);
            return _dropTarget;
        }

        private bool _dragHitPersistent;
        private bool _dragHitSession;
        private Internal.HitCatcher _dragCatcher;
        private UnityEngine.UI.Graphic _dragForced;
        private bool _dragForcedPrev;

        /// <summary>
        /// The two reasons drag and drop needs this node hit-testable (spec §7.3): <paramref name="persistent"/> — it is
        /// a source and has to catch its press; <paramref name="session"/> — it is a target armed for (or refusing) the
        /// current drag. A session hit overrides an authored <c>raycastTarget="false"</c>; a source's does not.
        /// </summary>
        internal void SetDragHit(bool? persistent = null, bool? session = null)
        {
            if (persistent.HasValue) _dragHitPersistent = persistent.Value;
            if (session.HasValue) _dragHitSession = session.Value;
            ApplyDragHit(_dragHitPersistent, _dragHitSession);
        }

        /// <summary>Re-asserted after every attribute pass: the pass may have rewritten the graphic's raycastTarget.</summary>
        internal void ReapplyDragHit()
        {
            if (_dragHitPersistent || _dragHitSession || _dragCatcher != null || _dragForced != null)
                ApplyDragHit(_dragHitPersistent, _dragHitSession);
        }

        /// <summary>
        /// Makes this node hit-testable for drag and drop, or hands hit testing back. The default: a node with no
        /// Graphic of its own gets a geometry-less <see cref="Internal.HitCatcher"/> (disabled, not removed, when not
        /// wanted — the controls using this default never grow a Graphic later); one with a Graphic has its
        /// <c>raycastTarget</c> forced on and put back. <c>Frame</c> / <c>Image</c> / <c>RawImage</c> / <c>Text</c>
        /// fold the request into their own <c>raycastTarget</c> decision instead.
        /// </summary>
        private protected virtual void ApplyDragHit(bool persistent, bool session)
        {
            var want = persistent || session;
            var go = GameObject;
            if (go == null) return;
            if (want)
            {
                if (_dragCatcher != null)
                {
                    _dragCatcher.enabled = true;
                    return;
                }
                var g = go.GetComponent<UnityEngine.UI.Graphic>();
                if (g == null)
                {
                    _dragCatcher = go.AddComponent<Internal.HitCatcher>();
                    _dragCatcher.raycastTarget = true;
                    return;
                }
                if (_dragForced != null) return;
                _dragForced = g;
                _dragForcedPrev = g.raycastTarget;
                g.raycastTarget = true;
                return;
            }
            if (_dragCatcher != null) _dragCatcher.enabled = false;
            if (_dragForced != null)
            {
                _dragForced.raycastTarget = _dragForcedPrev;
                _dragForced = null;
            }
        }

        /// <summary>把 R3 订阅绑到本 Control 生命周期（卡片重建 / 关窗时随 Dispose 释放）。对称 Screen.Track。</summary>
        public void Track(System.IDisposable d)
            => (_subscriptions ??= new System.Collections.Generic.List<System.IDisposable>()).Add(d);

        /// <summary>
        /// 释放自身订阅袋 + 递归子树兜底：动态卡子树的内层 Control 不会被单独 Dispose（只销毁根 GO 级联），
        /// 故 <c>.AddTo(innerControl)</c> 必须靠这条递归，否则泄漏。只碰订阅袋，不额外销毁 GO（GO 由根 Destroy 级联）。
        /// <see cref="Dispose"/> 之外的另一个调用方是 <c>ScrollList.Rebuild</c>：复用的行不 Dispose，
        /// 再次 bind 之前在这里把上一次 bind 挂的订阅放掉（2026-09-14 scrolllist-row-reuse spec §4.2）。
        /// </summary>
        internal void ReleaseSubscriptions()
        {
            // About to be re-bound to another item, or destroyed: a drag carrying it ends first (spec 2026-11-16 §7.7).
            Internal.DragSession.OnReleased(this);
            if (_subscriptions != null)
            {
                for (int i = _subscriptions.Count - 1; i >= 0; i--) _subscriptions[i]?.Dispose();
                _subscriptions.Clear();
                _subscriptions = null;
            }
            foreach (var c in _children)
                if (c is Control cc) cc.ReleaseSubscriptions();
        }

        // Dispose has run its base part. What tells a cascade, a closing Screen and a list not to dispose a control twice.
        private bool _disposed;

        // Set by the ancestor whose Dispose is reaching this one (DisposeChildren). Its ReleaseSubscriptions already
        // covered this subtree; its host — when ours sits under it — is destroyed with everything under it.
        private bool _inCascade;
        private Transform _destroyedWith;

        internal bool IsDisposed => _disposed;

        /// <summary>
        /// Releases this control and every control under it, then destroys its GameObject. Each control under it
        /// runs its own <see cref="Dispose"/> once — a list row retired, the placeholders a first push replaces, an
        /// instance disposed through its root and a closing Screen all go through here, so what a control releases in
        /// its override (its slot in <see cref="Internal.LocaleFonts"/>, its subjects, its clocks) is released with
        /// whatever disposed its ancestor. An override runs its own cleanup first and calls this last.
        /// </summary>
        public virtual void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            // 先退订（自身 + 子树）——teardown 可能读 GO；避免往半销毁 GO fire。An ancestor reaching this one in a
            // cascade has already done it for the whole subtree.
            if (!_inCascade) ReleaseSubscriptions();
            _drop?.Dispose();
            _drop = null;
            var host = HostGameObject;
            DisposeChildren(host != null ? host.transform : null);
            if (host == null) return;
            // Inside the host of the ancestor that disposed us: its destroy takes ours with it. A control moved out from
            // under it (a popup panel parked on the root canvas) destroys its own.
            if (_destroyedWith != null && host.transform.IsChildOf(_destroyedWith)) return;
            // 与 Screen.Close 一致：EditMode 用 DestroyImmediate。
            if (UnityEngine.Application.isPlaying) Object.Destroy(host);
            else Object.DestroyImmediate(host);
        }

        // Every child runs its own Dispose — once, and before our host goes, so it still finds its GameObject. One that
        // throws is reported and the rest still go: a teardown must not leave half a subtree behind.
        private void DisposeChildren(Transform host)
        {
            for (var i = 0; i < _children.Count; i++)
            {
                if (_children[i] is not Control child || child._disposed) continue;
                child._inCascade = true;
                child._destroyedWith = host;
                try { child.Dispose(); }
                catch (System.Exception e)
                {
                    Application.UILog.Error(child, $"[PromptUGUI] {child.GetType().Name}.Dispose threw: {e}");
                }
            }
        }
    }
}
