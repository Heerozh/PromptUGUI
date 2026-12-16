using System.Collections.Generic;
using System.Reflection;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using PromptUGUI.IR;
using PromptUGUI.Lint;
using PromptUGUI.Registry;
using PromptUGUI.Variants;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace PromptUGUI.Application
{
    public sealed class InstantiationResult
    {
        public GameObject Root;
        public Dictionary<string, IControl> Controls;
        public Dictionary<ElementNode, Control> NodeToControl;
        // DFS 后序排列的待 Apply 节点，仅在 InstantiateInto(deferApply:true) 时填充。
        public List<ElementNode> ApplyOrder;
    }

    [NoAutoStaticsCleanup]
    public sealed class ScreenInstantiator
    {
        private readonly ControlRegistry _registry;
        private readonly VariantStore _variants;

        // A subtree built at runtime (an itemTemplate row, Instantiate, an <Add> block a ReSolve switches
        // on) applies each node as soon as it exists, so an @id naming a LATER sibling would find nothing.
        // Such work waits here until the outermost build of that kind is done (spec 2026-10-19 §5.6). A
        // Screen being opened needs none of it: it is built whole before anything is applied.
        private static int s_buildDepth;
        private static readonly List<System.Action> s_afterBuild = new();

        /// <summary>True while a runtime subtree is being built and applied.</summary>
        internal static bool IsBuilding => s_buildDepth > 0;

        /// <summary>Runs <paramref name="action"/> once the runtime subtree being built is complete, or now.</summary>
        internal static void DeferAfterBuild(System.Action action)
        {
            if (s_buildDepth > 0) s_afterBuild.Add(action);
            else action();
        }

        private static void EnterBuild() => s_buildDepth++;

        // The outermost build ends: run what waited for it — unless the build itself failed, in which case
        // the half-built subtree's waiting work is dropped with it.
        private static void ExitBuild(bool completed)
        {
            if (--s_buildDepth > 0) return;
            if (!completed)
            {
                s_afterBuild.Clear();
                return;
            }
            while (s_afterBuild.Count > 0)
            {
                var batch = s_afterBuild.ToArray();
                s_afterBuild.Clear();
                foreach (var action in batch) action();
            }
        }

        internal static void ResetBuildForTests()
        {
            s_buildDepth = 0;
            s_afterBuild.Clear();
        }

        public ScreenInstantiator(ControlRegistry registry, VariantStore variants)
        {
            _registry = registry;
            _variants = variants;
        }

        public InstantiationResult Instantiate(ScreenDef def)
        {
            return InstantiateInto(new GameObject(def.Name, typeof(RectTransform)), def);
        }

        /// <summary>
        /// 单节点子树实例化（用于 ScrollList 这类需要按数据动态实例化模板的控件）。
        /// 节点内的 id 写入新建的局部 scope；该 scope 同时挂在返回的根 IControl 的 ScopedIds，
        /// 让调用方能用 root.Get&lt;T&gt;("childId") 访问子节点。不污染 Screen._byId。
        /// </summary>
        public IControl InstantiateNode(ElementNode node, RectTransform parent, Screen owner)
        {
            EnterBuild();
            var completed = false;
            try
            {
                var root = InstantiateNodeCore(node, parent, owner);
                completed = true;
                return root;
            }
            finally
            {
                ExitBuild(completed);
            }
        }

        // DFS post-order of the runtime build in progress, reused: a build is never re-entered before its apply loop has
        // taken its own copy of the range it added (nested builds run from inside that loop, after the range is read).
        private readonly List<ElementNode> _applyOrder = new();

        private IControl InstantiateNodeCore(ElementNode node, RectTransform parent, Screen owner)
        {
            var scope = new Dictionary<string, IControl>();
            var nodeMap = new Dictionary<ElementNode, Control>();
            var parentIsLayoutGroup = parent.GetComponent<UnityEngine.UI.LayoutGroup>() != null;

            int prevChildCount = parent.childCount;
            var held = new HeldInactive();
            var from = _applyOrder.Count;
            try
            {
                // 1. The structure (spec 2026-12-16-virtual-list-rows §3.3): the root in place, its descendants with the
                //    root taken off the screen's hierarchy — a node built into a small, canvas-less tree costs less to add
                //    and to write. No attribute is applied yet.
                InstantiateRecursive(node, parent, parentIsLayoutGroup, scope, nodeMap,
                                     applyOrder: _applyOrder, held: held);
                // 2. The attributes, back in place, in the DFS post-order the interleaved build used: every look-up a setter
                //    makes (its Screen, the Canvas, a list's Content, a state source) walks the real hierarchy.
                var count = _applyOrder.Count - from;
                var order = count <= 0 ? System.Array.Empty<ElementNode>() : new ElementNode[count];
                _applyOrder.CopyTo(from, order, 0, count);
                _applyOrder.RemoveRange(from, count);
                foreach (var n in order)
                    ControlAttributeApplier.Apply(n, nodeMap[n], _registry.Resolve(n.Tag), _variants);

                // InstantiateRecursive 把子树根追加到 parent 末尾；取它对应的 Control。
                if (parent.childCount <= prevChildCount) return null;
                var rootGo = parent.GetChild(prevChildCount).gameObject;
                Control rootControl = null;
                foreach (var kv in nodeMap)
                    if (kv.Value.HostGameObject == rootGo) { rootControl = kv.Value; break; }
                if (rootControl == null) return null;

                // 无论节点是否标了 IsTemplateInstanceRoot，对外把整个 scope 接到根；
                // 让 caller (ScrollList BindItems 回调) 能 root.Get<T>("id") 命中子节点。
                // 若根本身的 id 出现在 scope 中（与自己同名场景），不影响——ScopedIds 是 IControl 的查询面。
                rootControl.ReplaceScopedIds(scope);
                // 动态子树登记到 owner Screen：scale（尤其 Nx / <r>r 依赖 canvasFactor）由
                // Screen.ApplyScales 统一应用，并参与 resize / Variant ReSolve 重算。
                // owner 为 null（裸用 instantiator 的调用方）时跳过，scale 不生效。
                owner?.RegisterDynamicSubtree(rootControl, nodeMap);
                return rootControl;
            }
            finally
            {
                // A build that threw part-way: its nodes are not applied, and the next build must not apply them.
                if (_applyOrder.Count > from) _applyOrder.RemoveRange(from, _applyOrder.Count - from);
                // Before the caller sees the subtree, and before ExitBuild runs what waited for the build (a Trigger's
                // @id, a Popover's anchor) — both see it as they always did. Also when the build threw: a half-built
                // subtree stays where it is, active, as before.
                held.Reattach();
                held.Release();
            }
        }

        /// <summary>
        /// The root of a runtime subtree, held inactive while the subtree is built and its attributes applied, and
        /// activated once at the end (spec 2026-11-30 template-instance-build-cost §3.1): no component gets its Awake /
        /// OnEnable, or marks its layout dirty, while the rest of the subtree is still being written. What a row bound
        /// into a hidden page already goes through — TmpPrimer measures text without the Awake.
        /// </summary>
        internal sealed class HeldInactive
        {
            internal GameObject Root;
            internal Control Control;

            // Where the root was taken from while its descendants are built (spec 2026-12-16-virtual-list-rows §3.3).
            private Transform _from;
            private int _index;

            /// <summary>
            /// Takes the root off its parent for the rest of the structure pass. Only a held root (inactive, so taking it
            /// away and back wakes nothing) that is its own layout host (a scale wrapper stays where it is) and has
            /// descendants to build.
            /// </summary>
            internal void Detach(ElementNode node)
            {
                if (Root == null || Control == null || node.Children.Count == 0) return;
                if (!ReferenceEquals(Control.LayoutHost, Control.RectTransform)) return;
                var t = Root.transform;
                _from = t.parent;
                if (_from == null) return;
                _index = t.GetSiblingIndex();
                t.SetParent(null, worldPositionStays: false);
            }

            /// <summary>Puts the root back where <see cref="Detach"/> took it from; a no-op when it was not taken.</summary>
            internal void Reattach()
            {
                if (_from == null) return;
                var from = _from;
                _from = null;
                if (Root == null || from == null) return;
                var t = Root.transform;
                t.SetParent(from, worldPositionStays: false);
                t.SetSiblingIndex(_index);
            }

            internal void Release()
            {
                if (Root == null) return;
                // The root's own hidden= wins: the pass that applied it set activeSelf through Control.Hidden. Judged by
                // what the pass wrote, not by activeSelf, which is ours at this point. A wrapper host takes hidden
                // itself, and the node inside it is simply let go.
                if (Control != null && ReferenceEquals(Control.HostGameObject, Root) && Control._lastAppliedHidden == true)
                    return;
                Root.SetActive(true);
            }
        }

        /// <param name="deferApply">
        /// true：递归里不就地 Apply 属性，而是把节点按 DFS 后序收进
        /// <see cref="InstantiationResult.ApplyOrder"/>，由调用方在 SetActive(true) 之后统一
        /// Apply —— 这样 ApplyCommon / GetNativeSize 的 TMP 文本测量发生在组件 Awake 之后。
        /// </param>
        public InstantiationResult InstantiateInto(GameObject root, ScreenDef def,
                                                   bool deferApply = false)
        {
            var result = new InstantiationResult
            {
                Root = root,
                Controls = new Dictionary<string, IControl>(),
                NodeToControl = new Dictionary<ElementNode, Control>(),
                ApplyOrder = new List<ElementNode>(),
            };

            foreach (var childNode in def.Root.Children)
                InstantiateRecursive(childNode, result.Root.transform,
                                     parentIsLayoutGroup: false,
                                     result.Controls, result.NodeToControl,
                                     applyOrder: deferApply ? result.ApplyOrder : null);

            return result;
        }

        internal List<GameObject> ApplyAddBlock(VariantBlock block, InstantiationResult result,
                                                List<ElementNode> applyOrder = null)
        {
            // Applied inline (a ReSolve switching the block on): a runtime build, like a template row.
            // With an applyOrder the Screen applies it later, after everything exists.
            if (applyOrder != null) return ApplyAddBlockCore(block, result, applyOrder);
            EnterBuild();
            var completed = false;
            try
            {
                var roots = ApplyAddBlockCore(block, result, null);
                completed = true;
                return roots;
            }
            finally
            {
                ExitBuild(completed);
            }
        }

        private List<GameObject> ApplyAddBlockCore(VariantBlock block, InstantiationResult result,
                                                   List<ElementNode> applyOrder)
        {
            var roots = new List<GameObject>();
            foreach (var add in block.Adds)
            {
                var parent = ResolveAddTarget(result.Root, result.Controls, add.IntoPath);
                var parentIsLayoutGroup = parent.GetComponent<UnityEngine.UI.LayoutGroup>() != null;

                // 实例化前：记下当前 child 数；新增 N 个 child 此时都被追加到末尾
                int prevCount = parent.childCount;
                foreach (var child in add.Children)
                    InstantiateRecursive(child, parent, parentIsLayoutGroup,
                                         result.Controls, result.NodeToControl,
                                         applyOrder: applyOrder);
                int addedN = parent.childCount - prevCount;

                // 计算目标基准索引（at='end' 时等于 prevCount，保持新增项原位在末尾）
                int targetBase;
                if (add.At == "start") targetBase = 0;
                else if (add.At == "end") targetBase = prevCount;
                else if (int.TryParse(add.At, out var k))
                {
                    if (k < 0) k = 0;
                    if (k > prevCount) k = prevCount;  // OOB clamp
                    targetBase = k;
                }
                else
                {
                    throw new System.InvalidOperationException(
                        $"<Add at='{add.At}'>: must be 'start' / 'end' / integer index " +
                        $"(values out of range are clamped: <0 -> 0, >prevCount -> end)");
                }

                // 把刚加进来的 N 个 child 从末尾移到 targetBase..targetBase+N-1
                if (targetBase != prevCount)
                {
                    for (var i = 0; i < addedN; i++)
                    {
                        var c = parent.GetChild(prevCount + i);  // 它们仍在末尾
                        c.SetSiblingIndex(targetBase + i);
                    }
                }

                for (var i = 0; i < addedN; i++)
                    roots.Add(parent.GetChild(targetBase + i).gameObject);
            }
            return roots;
        }

        private static Transform ResolveAddTarget(GameObject screenRoot,
                                          IReadOnlyDictionary<string, IControl> controls,
                                          string intoPath)
        {
            if (intoPath == "@root") return screenRoot.transform;
            if (intoPath.StartsWith("#"))
            {
                var path = intoPath.Substring(1);
                if (string.IsNullOrEmpty(path))
                    throw new System.InvalidOperationException(
                        $"<Add into='{intoPath}'>: id is empty after '#'");

                // 与 Screen.Get(idPath) 同义：首段查 top-level controls，后续段下钻 ScopedIds
                var segs = path.Split('/');
                if (!controls.TryGetValue(segs[0], out var current))
                    throw new System.InvalidOperationException(
                        $"<Add into='{intoPath}'>: id '{segs[0]}' not found in screen");
                for (var i = 1; i < segs.Length; i++)
                {
                    if (!current.ScopedIds.TryGetValue(segs[i], out var next))
                        throw new System.InvalidOperationException(
                            $"<Add into='{intoPath}'>: '{segs[i]}' not found under " +
                            $"'{string.Join("/", segs, 0, i)}'");
                    current = next;
                }
                return current.GameObject.transform;
            }
            throw new System.InvalidOperationException(
                $"<Add into='{intoPath}'>: must be '@root' or '#id' / '#id/path/...'");
        }

        internal void InstantiateRecursive(ElementNode node, Transform parent,
                                           bool parentIsLayoutGroup,
                                           Dictionary<string, IControl> controls,
                                           Dictionary<ElementNode, Control> nodeMap,
                                           Control parentControl = null,
                                           List<ElementNode> applyOrder = null,
                                           HeldInactive held = null)
        {
            if (SkipsPreview(node)) return;

            // Runtime lint runs once per node (spec 2026-11-30 template-instance-build-cost §3.3): every instance of a
            // template is built from the same expanded nodes and gets the same answers. Only the layout-group rule
            // depends on where the node is put, so it is recorded per kind of parent.
            var placed = parentIsLayoutGroup ? RuntimeLintPass.AsLayoutChild : RuntimeLintPass.AsFreeChild;
            if (node.Tag == PromptUGUI.Lint.PopoverRules.Tag)
            {
                // In no flow: the parent's layout checks do not apply (spec 2026-10-19 §7).
            }
            else if ((node.RuntimeLint & placed) != 0)
            {
                // Checked in this kind of parent already.
            }
            else if (parentIsLayoutGroup)
            {
                foreach (var issue in LayoutGroupChildRules.CheckChild(node))
                    UILog.Warn(node, issue);
            }
            else
            {
                // 运行时父级已确凿（按组件判断）：非 layout-group 下的 'flow' 是 inert 属性。
                foreach (var issue in LayoutGroupChildRules.CheckNonLayoutChild(node))
                    UILog.Warn(node, issue);
            }
            node.RuntimeLint |= placed;

            if ((node.RuntimeLint & RuntimeLintPass.Self) == 0)
            {
                LintSelf(node);
                node.RuntimeLint |= RuntimeLintPass.Self;
            }

            var entry = _registry.Resolve(node.Tag);

            GameObject go;
            Control control;

            if (entry.Prefab != null)
            {
                go = Object.Instantiate(entry.Prefab, parent);
                control = (Control)System.Activator.CreateInstance(entry.ControlType);
            }
            else
            {
                go = new GameObject(node.Id ?? node.Tag, typeof(RectTransform));
                go.transform.SetParent(parent, worldPositionStays: false);
                control = (Control)System.Activator.CreateInstance(entry.ControlType);
            }

            if (!string.IsNullOrEmpty(node.Id))
                go.name = node.Id;

            control.Id = node.Id;
            control.SourceNode = node;
            if (entry.Prefab != null)
                BindFields(control, go);
            // The root of a runtime subtree: inactive until the whole subtree is built (see HeldInactive) — before
            // AttachTo, so even its own components wait. Not a root that shows and hides itself: a <Popover> (open or
            // closed is its own state) and a <Show> (its state source decides); activating either at the end would
            // override it.
            if (held != null && !(control is Controls.Popover) && !(control is Controls.Show))
            {
                go.SetActive(false);
                held.Root = go;
                held.Control = control;
            }
            control.AttachTo(go);
            // STW-D8: V/HStack 直下声明了 scale 的 <Text> → 插 wrapper + 布局桥，让
            // LayoutGroup 量到 "TMP preferred × s"（半密度渲染 + 整行宽换行 + 行高随内容）。
            // 条件 3 看 base 或任意 variant 覆盖——variant 运行期才激活而 GO 永不重建，
            // 创建期必须备好；scale 未解析时桥 ×1 透传（≡ 裸 TMP）。Grid 不在内
            // （GetComponent<HorizontalOrVerticalLayoutGroup> 对 GridLayoutGroup 返回 null）。
            // flow="false"（且没有 variant 能翻回流内）的 Text 不被 LayoutGroup 量算，
            // wrapper 反而会变成一个没人定位的中间层（自由定位写的是内层 RT）—— 跳过。
            if (control is Text textControl
                && parent.GetComponent<UnityEngine.UI.HorizontalOrVerticalLayoutGroup>() != null
                && !LayoutGroupChildRules.AlwaysOutOfFlow(node)
                && (node.Attributes.ContainsKey("scale")
                    || node.VariantOverrides.ContainsKey("scale")))
            {
                var wrapperGo = new GameObject(
                    (node.Id ?? node.Tag) + " [scale-host]", typeof(RectTransform));
                var wrapperRt = (RectTransform)wrapperGo.transform;
                wrapperRt.SetParent(parent, worldPositionStays: false);
                // go 此前是 parent 的末位 child；移入 wrapper 后 wrapper 顶上同一末位，
                // 兄弟顺序不变（ApplyAddBlock 的 SetSiblingIndex 流程因此无需感知 wrapper）。
                go.transform.SetParent(wrapperRt, worldPositionStays: false);
                wrapperGo.AddComponent<ScaledTextLayoutBridge>()
                         .Configure(textControl.TmpComponent, control.RectTransform);
                control.LayoutHost = wrapperRt;
            }
            // Drag and drop (spec 2026-11-16-drag-drop §7.3): a declared source / target gets its component now, in
            // ANY variant — the hooks inside it resolve during this build's DFS post-order apply, before its own
            // setters have run, and walk up the GameObjects to find it.
            if (DragDropRules.Declares(node, "drag")) control.EnsureDragSource();
            if (DragDropRules.Declares(node, "drop")) control.EnsureDropTarget();
            parentControl?.AddChild(control);

            if (!string.IsNullOrEmpty(node.Id))
            {
                controls[node.Id] = control;
                parentControl?.AddScopedId(node.Id, control);
            }
            nodeMap[node] = control;

            // 子节点的 id 作用域（在递归之前建好，让子节点能把自身 id 注入正确的 scope）
            Dictionary<string, IControl> childScope = controls;
            if (node.IsTemplateInstanceRoot)
            {
                childScope = new Dictionary<string, IControl>();
                control.ReplaceScopedIds(childScope);
            }

            // A <ScrollList> hosts its children in Content, whose layout group depends on the list's
            // OWN attributes — and this apply pass is DFS post-order, so those attributes have not
            // been applied yet. Push the structural ones (direction, columns, virtualize) down now so a
            // child measures against the group it will actually live under (see ScrollList.PreConfigureContent).
            if (control is Controls.ScrollList scrollList)
                scrollList.PreConfigureContent(
                    VariantResolver.ResolveAttribute(node, "direction", _variants),
                    VariantResolver.ResolveAttribute(node, "columns", _variants),
                    VariantResolver.ResolveAttribute(node, "virtualize", _variants),
                    table: HasChild(node, Controls.Column.TagName));

            // Same reason for a tab group's allowSwitchOff: the tabs apply isOn before the group's own
            // attributes, and a group that still forbids switch-off makes uGUI force a tab on underneath them.
            if (control is Controls.TabBar tabBar)
                tabBar.PreConfigureGroup(VariantResolver.ResolveAttribute(node, "allowSwitchOff", _variants));
            else if (control is Controls.TabMenu tabMenu)
                tabMenu.PreConfigureGroup(VariantResolver.ResolveAttribute(node, "allowSwitchOff", _variants));

            // A press / select offset moves the content in a holder (StateOffsetInstaller). Made now, before the children
            // exist, so they are built straight into it instead of being moved there one by one after the pass (spec
            // 2026-11-30 template-instance-build-cost §3.2). Declared, not resolved, like drag= / drop= above.
            // A hold shake moves the content in the same holder (spec 2026-12-13-btn-hold §8.3).
            if (control is Controls.Internal.IStateOffsetHost offsetHost
                && (Declares(node, "pressedOffset") || Declares(node, "selectedOffset") || Declares(node, "holdShake")))
                offsetHost.EnsureOffsetHolder();

            // The root of a runtime subtree is complete in place (its OnAttached saw its real ancestors: a Tab's group, the
            // scale wrapper's parent group): its descendants are built with it off the screen's hierarchy, and it goes
            // back before any attribute is applied (spec 2026-12-16-virtual-list-rows §3.3).
            held?.Detach(node);

            var selfIsLayoutGroup = node.Tag is "VStack" or "HStack" or "Grid" or "TabBar" or "TabMenu"
                                             or "Carousel" or "Collapsible" or "ScrollList" or "Popover";
            // The node / child rules below look only at the template's own structure: once per node, like the rest.
            var lintChildren = (node.RuntimeLint & RuntimeLintPass.Children) == 0;
            foreach (var c in node.Children)
            {
                // Before the special cases below: some of them build a child's children without passing the child
                // itself through InstantiateRecursive (<Header>).
                if (SkipsPreview(c)) continue;
                // <Header> is not a control: it names which children make up the header bar. Its
                // subtree goes to the bar's own host (free-positioning — the bar is not the body
                // column), and the <Header> node itself never becomes a GameObject.
                if (c.Tag == "Header" && control is Controls.Collapsible collapsible)
                {
                    foreach (var hc in c.Children)
                        InstantiateRecursive(hc, collapsible.HeaderHost, parentIsLayoutGroup: false,
                                             childScope, nodeMap,
                                             parentControl: control, applyOrder: applyOrder);
                    continue;
                }
                // <Suggestions> is a part element of <InputField>: it is built under the field like any
                // child (a press in the panel then walks up to the field), and the field adopts it.
                if (c.Tag == PromptUGUI.Lint.SuggestionsRules.Tag)
                {
                    if (control is Controls.InputField field)
                    {
                        InstantiateRecursive(c, control.ChildHostTransform, parentIsLayoutGroup: false,
                                             childScope, nodeMap,
                                             parentControl: control, applyOrder: applyOrder);
                        if (nodeMap.TryGetValue(c, out var made) && made is Controls.Suggestions list)
                            field.AdoptSuggestions(list);
                        continue;
                    }
                    if (lintChildren)
                        foreach (var issue in PromptUGUI.Lint.SuggestionsRules.CheckOutside(node, c))
                            UILog.Warn(c, issue);
                }
                // <Column> is a part element of a table <ScrollList> (spec 2026-12-09-scrolllist-table §5.2): it is built in
                // the list's header row, never in Content, and the list adopts it as its next column. Anywhere else it is
                // reported and built in place, a lone header cell that sorts nothing.
                if (lintChildren)
                    foreach (var issue in PromptUGUI.Lint.TableRules.CheckOutside(node, c))
                        UILog.Warn(c, issue);
                if (c.Tag == Controls.Column.TagName && control is Controls.ScrollList { IsTable: true } table)
                {
                    InstantiateRecursive(c, table.ColumnHost, parentIsLayoutGroup: false,
                                         childScope, nodeMap,
                                         parentControl: control, applyOrder: applyOrder);
                    if (nodeMap.TryGetValue(c, out var madeColumn) && madeColumn is Controls.Column column)
                        table.AdoptColumn(column);
                    continue;
                }
                // <Scrollbar> is chrome, not content: it goes next to the host's ScrollRect (uGUI's
                // expand mode needs it to be a DIRECT child of that transform), never into Content,
                // and the host wires it up the moment it exists. Same shape as <Header> above.
                if (c.Tag == PromptUGUI.Lint.ScrollbarRules.Tag)
                {
                    if (control is Controls.Internal.IScrollbarHost scrollHost)
                    {
                        InstantiateRecursive(c, scrollHost.ScrollbarHost, parentIsLayoutGroup: false,
                                             childScope, nodeMap,
                                             parentControl: control, applyOrder: applyOrder);
                        if (nodeMap.TryGetValue(c, out var adopted) && adopted is Controls.Scrollbar bar)
                            scrollHost.AdoptScrollbar(bar);
                        continue;
                    }
                    if (lintChildren)
                        foreach (var issue in PromptUGUI.Lint.ScrollbarRules.CheckOutside(node, c))
                            UILog.Warn(c, issue);
                }
                if (lintChildren && selfIsLayoutGroup && c.Tag != PromptUGUI.Lint.PopoverRules.Tag)
                    foreach (var issue in PromptUGUI.Lint.HugRules.CheckHugStretchChild(node, c))
                        UILog.Warn(c, issue);
                if (lintChildren && node.Tag == "Carousel")
                    foreach (var issue in PromptUGUI.Lint.CarouselRules.CheckCard(node, c))
                        UILog.Warn(c, issue);
                InstantiateRecursive(c, control.ChildHostTransform, selfIsLayoutGroup, childScope, nodeMap,
                                     parentControl: control, applyOrder: applyOrder);
            }
            node.RuntimeLint |= RuntimeLintPass.Children;
            held?.Reattach();

            // Apply 放在子树递归之后：OnAfterApply（如 Trigger.SubscribeClick）可以安全访问
            // 已完全实例化的子节点（通过 ScopedIds / GetComponentsInChildren 等）。
            // applyOrder != null：延迟 Apply —— 调用方会先 SetActive(true) 让组件 Awake，
            // 再按这里收集的 DFS 后序统一 Apply（GetNativeSize 的 TMP 测量需要 Awake）。
            if (applyOrder != null)
                applyOrder.Add(node);
            else
                ControlAttributeApplier.Apply(node, control, entry, _variants);
        }

        // The per-tag and universal rules on the node itself (mirror of IRWalker dispatch; runtime warns). Run once per
        // node — see RuntimeLintPass.
        private static void LintSelf(ElementNode node)
        {
            if (node.Tag == "Frame")
                foreach (var issue in MaskAttributeRules.CheckFrame(node))
                    UILog.Warn(node, issue);
            else if (node.Tag == "Image")
            {
                foreach (var issue in MaskAttributeRules.CheckImage(node))
                    UILog.Warn(node, issue);
                // FIT-VARIANT only — FIT-GEOMETRY is CLI-only (inert, zero runtime cost).
                foreach (var issue in ImageFitRules.CheckVariant(node))
                    UILog.Warn(node, issue);
                // FX-TYPE only: a Sliced sprite draws no blur / glow at all, which is a visual
                // surprise rather than an authoring nit. The rest of the FX family is CLI-only.
                foreach (var issue in ImageFxRules.CheckImage(node))
                    UILog.Warn(node, issue);
            }
            else if (node.Tag == "Icon")
            {
                foreach (var issue in ImageFxRules.CheckImage(node))
                    UILog.Warn(node, issue);
            }
            else if (node.Tag == "Progress")
                foreach (var issue in ProgressAttributeRules.CheckProgress(node))
                    UILog.Warn(node, issue);
            else if (node.Tag == PromptUGUI.Lint.CooldownRules.Tag)
            {
                // Only the codes the control does not report itself (CooldownRules.RuntimeCodes).
                foreach (var issue in PromptUGUI.Lint.CooldownRules.Check(node))
                    if (PromptUGUI.Lint.CooldownRules.RuntimeCodes.Contains(issue.Code))
                        UILog.Warn(node, issue);
            }
            else if (node.Tag == "TabBar")
                foreach (var issue in TabRules.CheckTabBar(node))
                    UILog.Warn(node, issue);
            else if (node.Tag == "TabMenu")
                foreach (var issue in PromptUGUI.Lint.TabMenuRules.CheckTabMenu(node))
                    UILog.Warn(node, issue);
            else if (node.Tag == "Carousel")
                foreach (var issue in PromptUGUI.Lint.CarouselRules.CheckCarousel(node))
                    UILog.Warn(node, issue);
            else if (node.Tag == "ScrollList")
            {
                // The reorder rules have no mirror here: a bad reorderHold / reorderDuration is
                // already reported by the setter that rejects it, and the handle rule needs the
                // template body — the driver warns once at runtime when a row turns out not to have it.
                // Nor does CheckVirtualize (VIR-P1): the list itself warns once, with the same code, when
                // it has to ignore something (it sees the values class= merged in); no itemTemplate
                // still throws at BindItems, and an unbounded hug just realizes every row.
                foreach (var issue in PromptUGUI.Lint.ScrollListRules.CheckScrollList(node))
                    UILog.Warn(node, issue);
                // A table's declarations (spec 2026-12-09-scrolllist-table §4.3). The rows (ROW-LAYOUT, CELL) and the sort keys
                // are the list's own to report: it sees them when it makes a row over, and when a push finds no key.
                foreach (var issue in PromptUGUI.Lint.TableRules.CheckList(node))
                    UILog.Warn(node, issue);
            }
            else if (node.Tag == PromptUGUI.Lint.TableRules.ColumnTag)
                // Only what nothing else says: the column's setters warn about a sort= / align= they cannot use.
                foreach (var issue in PromptUGUI.Lint.TableRules.CheckColumn(node))
                    UILog.Warn(node, issue);
            else if (node.Tag == "Scrollbar")
                foreach (var issue in PromptUGUI.Lint.ScrollbarRules.Check(node))
                    UILog.Warn(node, issue);
            else if (node.Tag == PromptUGUI.Lint.SuggestionsRules.Tag)
                // Only what the control does not say itself: BindItems throws without an itemTemplate, the
                // placement setter throws, a bad maxHeight / gap warns from its setter. The row rule needs
                // the template body and is CLI-only — the list warns once when it builds such a row.
                foreach (var issue in PromptUGUI.Lint.SuggestionsRules.Check(node))
                {
                    if (issue.Code != PromptUGUI.Lint.SuggestionsRules.LayoutAttrCode
                        && issue.Code != PromptUGUI.Lint.SuggestionsRules.ChildCode) continue;
                    UILog.Warn(node, issue);
                }
            else if (node.Tag == PromptUGUI.Lint.PopoverRules.Tag)
                // Only the ignored layout attributes: the setters throw or warn for the rest themselves.
                foreach (var issue in PromptUGUI.Lint.PopoverRules.Check(node))
                {
                    if (issue.Code != PromptUGUI.Lint.PopoverRules.LayoutAttrCode) continue;
                    UILog.Warn(node, issue);
                }
            else if (node.Tag == PromptUGUI.Lint.SuggestionsRules.HostTag)
                foreach (var issue in PromptUGUI.Lint.SuggestionsRules.CheckHost(node))
                    UILog.Warn(node, issue);
            else if (node.Tag == "Collapsible")
                // The height rule is a hard error (ControlAttributeApplier); the header-structure
                // ones are warnings — the panel still renders, it just ignores what it cannot use.
                foreach (var issue in PromptUGUI.Lint.CollapsibleRules.CheckCollapsible(node))
                {
                    if (issue.Code == PromptUGUI.Lint.CollapsibleRules.HeightCode) continue;
                    UILog.Warn(node, issue);
                }
            else if (node.Tag == "Pages")
                // A page without an id and a selected= naming no page are reported by the control
                // itself, together with what it does about them (the page stays inactive / the first
                // page wins). The Add-target rule needs the Variant blocks and is CLI-only.
                foreach (var issue in PromptUGUI.Lint.PagesRules.CheckPages(node))
                {
                    if (issue.Code == PromptUGUI.Lint.PagesRules.ChildIdCode
                        || issue.Code == PromptUGUI.Lint.PagesRules.SelectedCode) continue;
                    UILog.Warn(node, issue);
                }

            if (node.Tag == "Animation")
                foreach (var issue in PromptUGUI.Lint.AnimationRules.CheckAnimation(node))
                    UILog.Warn(node, issue);
            foreach (var issue in PromptUGUI.Lint.AnimationRules.CheckReverseOnTag(node))
                UILog.Warn(node, issue);

            // A scrolling host: axis="horizontal" on a bar of a host that is not a table.
            foreach (var issue in PromptUGUI.Lint.ScrollbarRules.CheckAxis(node))
                UILog.Warn(node, issue);

            // Universal: rotation / flip on a tag that generates no mesh — silently dropped otherwise.
            foreach (var issue in PromptUGUI.Lint.RotateFlipRules.Check(node))
                UILog.Warn(node, issue);

            // Universal: raycastTarget on a tag that drops it. PUI-RAYCAST-UNDECIDED is CLI-only.
            foreach (var issue in PromptUGUI.Lint.RaycastRules.CheckTag(node))
                UILog.Warn(node, issue);

            // Universal: nav*/focus on a non-Selectable tag (e.g. <Frame navUp="x">).
            // NavTargetRules.CheckNavTarget (unknown id) is CLI-only; runtime already
            // hard-throws in ExplicitNavigationResolver for missing ids.
            foreach (var issue in NavTargetRules.CheckNav(node))
                UILog.Warn(node, issue);
        }

        private static bool Declares(ElementNode node, string attr)
            => node.Attributes.ContainsKey(attr) || node.VariantOverrides.ContainsKey(attr);

        /// <summary>Whether a child with this tag will be built — preview content the game skips does not count.</summary>
        private static bool HasChild(ElementNode node, string tag)
        {
            foreach (var c in node.Children)
                if (c.Tag == tag && !SkipsPreview(c)) return true;
            return false;
        }

        /// <summary>
        /// Content written inside a <c>&lt;Preview&gt;</c> block is built only while <see cref="UI.ShowPreviewContent"/> is
        /// on (spec 2026-12-16 preview-block §3.2). Every build path — a Screen, a runtime subtree, an Add block — comes
        /// through <see cref="InstantiateRecursive"/>, so this is the one place it is decided.
        /// </summary>
        private static bool SkipsPreview(ElementNode node) => node.PreviewOnly && !UI.ShowPreviewContent;

        private static void BindFields(Control control, GameObject prefabRoot)
        {
            var t = control.GetType();
            foreach (var f in t.GetFields(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                var bind = f.GetCustomAttribute<BindAttribute>();
                if (bind == null) continue;

                var childName = bind.ChildName ?? StripUnderscore(f.Name);
                var childTransform = FindChildByName(prefabRoot.transform, childName);
                if (childTransform == null)
                {
                    Debug.LogWarning(
                        $"[Bind] {t.Name}.{f.Name}: child '{childName}' not found");
                    continue;
                }

                var component = childTransform.GetComponent(f.FieldType);
                if (component == null)
                {
                    Debug.LogWarning(
                        $"[Bind] {t.Name}.{f.Name}: child '{childName}' " +
                        $"has no {f.FieldType.Name}");
                    continue;
                }

                f.SetValue(control, component);
            }
        }

        private static string StripUnderscore(string name) =>
            name.StartsWith("_") ? char.ToUpperInvariant(name[1]) + name.Substring(2) : name;

        private static Transform FindChildByName(Transform parent, string name)
        {
            for (var i = 0; i < parent.childCount; i++)
            {
                var c = parent.GetChild(i);
                if (c.name == name) return c;
            }
            return null;
        }
    }
}
