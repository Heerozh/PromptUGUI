# 模板实例的建造成本

> 状态：**已实现**（2026-11-30 作者同意三项全做，跳过 plan 直接实现；实施记录见 §7）。分支 `perf/template-instance-build`。
> 相关：`2026-11-30-scrolllist-grid-virtualization-design.md`（§11 把「降低每格实例化成本」留作非目标——虚拟化之后它只影响首个窗口）；
> `2026-06-24-btn-press-offset-design.md`（`pressedOffset` 的承载层）；`2026-09-17-common-attr-runtime-state-design.md`（根节点的 `hidden`）；
> `Controls/Internal/TmpPrimer.cs`（未激活时建的 TMP）。

## 1. 问题

虚拟网格只建视口附近的格子，但首个窗口、`Screen.Instantiate`、Carousel 的卡、Tab 绑定的页、Suggestions 的行、Markdown 的渲染结果，都还要逐个
走一遍 `ScreenInstantiator.InstantiateNode`。一张十几个节点的卡（程序化面板若干、几行字、根是带 `pressedOffset` / `*Modulate` 的 `<Btn>`）
在编辑器里要几毫秒。用插在建造各段的计时器拆开（交替跑、取中位数）之后，有三处是可以不做的重复功（各自的量见 §7 的基准）：

1. **在已激活的树里建。** 运行期子树一个节点建好就挂上组件：TMP、`ProceduralPanel` 这类 Graphic 一挂上就 `Awake` / `OnEnable`，之后每写一个属性
   （锚点、尺寸、颜色、字号）都要标脏、沿父链找布局组。同一张卡改在未激活的父节点下建、建完再激活一次，三项里省得最多，
   激活那一下几乎不花时间，逐节点比对（尺寸、位置、颜色、材质、字）建出来完全一样。
2. **`pressedOffset` 的承载层建得太晚。** Btn / Tab / Toggle 在 `OnAfterApply` 里才建承载层（`StateOffsetInstaller`），这时 XML 子节点已经都建好，
   于是把它们一个个挪进去——每个都是一次已建子树的 `SetParent`，和激活与否无关。
3. **运行期 lint 每个实例都重跑。** 同一个模板的所有实例共用同一份展开好的 `ElementNode`，`InstantiateRecursive` 里的警告类检查与
   `ControlAttributeApplier` 里的硬错误检查，对它们的结论每次都一样，却每建一个实例就查一遍（警告还会每个实例打一次）。

## 2. 目标 / 非目标

**目标**：`InstantiateNode`（所有运行期子树）每个实例不再做上面三件事；建出来的层级、组件、属性值、交互状态与现在逐节点一致；
调用方拿到的状态不变——返回时根节点已激活（声明了 `hidden="true"` 的除外），延后动作照旧在最外层建造结束时跑。

**非目标**：

- 整屏打开（`InstantiateInto`）：本来就在未激活的根下建，再有意先激活、后应用属性，不动。
- 路由保活（关掉的 Screen 不销毁）——另案。
- 把 `*Modulate` 的逐 Graphic reactor 合成每控件一个、把反射 setter 换成编译委托：量过，都只占建造时间的几个百分点。
- `new GameObject` + `SetParent` 本身的开销。

## 3. 设计

### 3.1 未激活建造（D1）

- `InstantiateNode` 建根节点时，在 `AttachTo` 之前把它 `SetActive(false)`；整棵子树就在未激活状态下挂组件、应用属性、登记到 Screen
  （`RegisterDynamicSubtree`：pixel snap、scale），最后在 `InstantiateNodeCore` 返回前激活一次。组件的 `Awake` / `OnEnable` 都推到这一刻。
- **路径不新，但用得少。** 整屏是在未激活的根下**建**结构，`SetActive(true)` 一次性激活，**然后**才应用属性——`Screen.Open` 这样排，
  是为了量字时 TMP 已经初始化、每个控件都在激活状态下量内容。今天真在未激活状态下应用属性的，只有绑进隐藏页的行、`<Show>` 块、
  隐藏宿主下的 Add 块；`TmpPrimer`（不等 Awake 也能量字）就是为它们设的。这一条把所有运行期子树——包括看得见的列表行——都挪到这条路径上，
  所以不能只拿一张卡验：§5 的对照测试覆盖各类控件，拿整屏路径（激活后再应用）当参照，逐节点比对最终状态。
- **根节点的 `hidden`**：本 pass 写了根的 `hidden`（`Control.Hidden` → `SetActive`），结束时就以它为准——写的是 `true` 就保持不激活；没写或写的是
  `false` 就激活。判据是本 pass 有没有写（运行期接管的基线 `_lastAppliedHidden`），不是 `activeSelf`，因为后者此刻是我们自己停的。
- **有 scale 包装层**（V/HStack 下声明了 `scale` 的 `<Text>`）时，停用的是控件自己的节点，`hidden` 落在包装层上，两者不相干：内层照常激活。
- **自己管可见性的根不停用**：`<Popover>`（打开才显示，关着时弹层核心自己把它 `SetActive(false)`）与 `<Show>`（按状态切自己的 `activeSelf`）。
  结束时强行激活会把它们打开，所以根是这两种时照旧在已激活的树里建。
- **失败时**（某个节点应用时抛错）照旧恢复激活：半成品留在原处的样子与今天一致。
- **延后动作**（`DeferAfterBuild`：Trigger 的 `@id`、Popover 的定位）在最外层建造结束时才跑，激活在那之前，所以它们看到的状态不变。
- **嵌套**：外层建造中又实例化子树（某个 setter 绑行）时，内层根在内层结束时激活，但外层根仍未激活，整棵要等外层结束——和整屏一样。

### 3.2 `pressedOffset` 承载层先建（D2）

- 节点声明了 `pressedOffset`（Btn / Tab / Toggle）或 `selectedOffset`（Tab / Toggle）——基础值或任一 `.variant`——就在建 XML 子节点**之前**把承载层建好。
  三个控件的 `ChildHostTransform` 本来就指向已有的承载层，子节点于是直接建在里面。
- `OnAfterApply` 里的 `StateOffsetInstaller.Install` 照旧每 pass 跑：复用承载层，扫进去的只剩控件自己后建的直接子节点（Btn 的自动 Label、Toggle 的
  内部节点），顺序与今天相同；程序化表面 `__Surface` 照旧留在外面、排第 0。
- 判据是「声明了」而不是「当前生效」，与拖放的 `drag=` / `drop=` 一致：只在某个 variant 里写的偏移，今天要等那个 variant 生效才建承载层、
  再扫入；现在一开始就建好，偏移不生效时 `PressOffsetController` 不动——结果相同。主题切换才带来的偏移，仍走原来的「建承载层 + 扫入」。

### 3.3 运行期 lint 每节点只查一次（D3）

- `InstantiateRecursive` 的警告类检查按节点记一笔：同一个 `ElementNode` 第二次实例化不再检查，也不再把同一条警告打第二遍。其中只有
  「作为布局组的子节点 / 不在布局组里」那一条看父级，所以这两种上下文分开记；节点与其子节点之间的检查（`HugRules.CheckHugStretchChild` 等）
  只看模板自身结构，记一笔就够。
- `ControlAttributeApplier` 的硬错误检查（clamp + scale、`<Collapsible>` 的 height、`hug` 的标签与 `hug` + scale、`<Animation>` 的 reveal + scale）
  同样按节点记「已通过」。它们查的是声明、不是生效值，与 variant 无关；没通过就抛错，不会记。
- **换主题清记录**：`StyleMerger.ReMerge` 会原地改写节点的属性包，改完清掉这个节点的记录，下次实例化 / 应用时重查。
- 记录是 `ElementNode` 上的一个整数位标志。`Core/IR` 属于纯 C# 的 CLI 编译子集，加的只是普通字段，不引用 Unity。

## 4. 行为变化

1. **自定义控件**：运行期子树里，`OnAttached`、`[UIAttr]` setter、`OnAfterApply` 都在未激活状态下运行，组件的 `Awake` / `OnEnable` 在整个实例
   建完时才跑——今天绑进隐藏页的行就是这样，现在所有运行期子树都这样；整屏打开不变（先激活、再应用属性）。依赖 `activeInHierarchy`、
   在这些阶段启动协程、或用不带 `includeInactive` 的 `GetComponentInParent` 找实例内部祖先的代码要改。C# skill 的 Custom controls 一节补这一条。
2. **模板节点的运行期 lint 警告每节点只打一次**，不再每个实例一次。

## 5. 测试

- **未激活建造**：测试控件记录 `OnAttached` / setter / `OnAfterApply` 时的 `activeInHierarchy`——运行期子树里都是 `false`；返回后根已激活；
  根声明 `hidden="true"` 仍隐藏、`hidden="false"` 显示、`hidden.portrait` 随 variant；`<Popover>` 根与 `<Show>` 根照旧；scale 包装层；应用抛错后恢复激活；
  嵌套建造；`BindItems` 行、`Screen.Instantiate`、Tab 绑定都走这条；Btn 的 `targetGraphic`、Tab 的选中色、TMP 量出的尺寸与激活时建的一致。
- **承载层**：声明 `pressedOffset` 的 Btn，XML 子节点建的时候父级就已经是承载层；只在 variant 里声明也一样；Tab 的 `selectedOffset`、Toggle；
  没声明就不建；`__Surface` 排第 0、承载层第 1；子节点顺序不变；Btn 的自动 Label 仍在承载层里。
- **lint**：同一模板实例化两次，同一条警告只打一次；两种父级上下文分开查；换主题后重查；硬错误第一次照样抛。
- **对照测试**（第 1 项的主要防线）：一组覆盖各类控件的模板（自动尺寸的 Btn、hug 的 Text、原生尺寸的 Image、Toggle、Slider、Dropdown、
  InputField、Progress、TabBar / Tab、Collapsible、嵌套 ScrollList、Carousel、Animation、Show、状态色与偏移……），同一份内容一份写进整屏随屏打开、
  一份运行期实例化，画布更新之后逐节点比对（矩形、激活、组件启用、颜色与 CanvasRenderer 颜色、材质、文字与字号、LayoutElement、Selectable
  状态）。先在第 1 项之前的代码上确认两边一致——证明对照本身可靠——再在第 1 项之后跑。
- **基准**：`Tests/Perf/TemplateInstanceBuildBenchmark`（不进回归，按全名跑），改动前后各跑一次。

## 6. 提交

1. docs：本 spec。
2. test(perf)：`TemplateInstanceBuildBenchmark`，先记下改动前的数。
3. perf：运行期 lint 每节点一次（D3）。
4. perf：`pressedOffset` 承载层先建（D2）。
5. perf：运行期子树在未激活状态下建（D1）。
6. docs：C# skill、实施记录与改动后的基准数（§7）。

## 7. 实施记录

分支 `perf/template-instance-build`，跳过 plan：spec → 基准 → D3 → D2 → 对照测试 → D1，每项先红后绿、各一个提交。

### 7.1 基准

`TemplateInstanceBuildBenchmark`（13 个节点的卡、`Screen.Instantiate` ×48、9 轮取中位数，编辑器 EditMode）。前后对比把 `Runtime/` 在 main
与本分支之间来回切、各自重编、交替跑两轮（测试与基准文件不动），去掉机器状态漂移：

| 每个实例（ms） | 第 1 轮 | 第 2 轮 |
|---|---|---|
| 建造，main | 3.425 | 3.189 |
| 建造，本分支 | 2.164 | 2.083 |
| 之后的画布更新，main / 本分支 | 0.093 / 0.082 | 0.082 / 0.085 |

建造少约三分之一；画布更新不变——激活推迟没有把活挪到下一帧。单独跑一次的波动可以到 50%（某几轮整体变慢），所以只认交替跑。

### 7.2 与设计的偏差

- **整屏不是在未激活时应用属性。** 初稿 §3.1 写「整屏本来就这样」，不对：`Screen.Open` 先激活、再应用属性；真在未激活时应用的只有隐藏页里的行、
  `<Show>` 块、隐藏宿主下的 Add 块。已改正文，并因此加了对照测试（`RuntimeSubtreeParityTests`），先在 D1 之前的代码上确认两条路径结果一致，
  再在 D1 之后跑。
- **对照要比两次。** D1 之后第一次跑就抓到一处：`hidden` 节点上的 `ProceduralPanel` 要到第一次显示才 `Awake`，在那之前 `raycastTarget` 还是
  uGUI 的默认 true（随屏建的那份在激活时已经 `Awake` 过）。节点隐藏时收不到点击，显示时 `Awake` 照旧改回去，所以行为一样；但只比「建好时」
  会把这类推迟的初始化漏掉或误报。改成两段：建好时只比在激活树里的节点（不在的只比激活与矩形），再把两边所有隐藏节点都显示出来比一次。
- **样本取舍**：`<Popover>` 根两条路径本来就不一样（关着的面板里 TMP 的 `Awake` 时机不同，尺寸 100×100 对 200×50，与本改动无关）；`<Show>`
  不在 Btn / Tab / Toggle 里是硬错误。这两种根本来就不停用，改由 `RuntimeSubtreeBuiltInactiveTests` 直接比它们和随屏建的孪生节点。
- **承载层先建时要先挪控件自己的部件。** Toggle 在 `OnAttached` 里先建 Background 等节点；只提前建承载层的话，XML 子节点会排到它们前面、
  画在底下。`EnsureHolder` 先把它们挪进去，顺序与今天一致（`A_toggles_own_parts_still_come_before_the_authored_children` 钉住）。
- **`ReMerge` 每次 Open / ReSolve 都跑。** 一跑就清记录的话，转屏一次 lint 缓存就全没了；改成先算新属性包、和旧的逐项比，变了才清。

### 7.3 测试

新增 `RuntimeLintOncePerNodeTests`（5）、`OffsetHolderBeforeChildrenTests`（6）、`RuntimeSubtreeParityTests`（11 个样本 × 两段）、
`RuntimeSubtreeBuiltInactiveTests`（8）。整套 `PromptUGUI.Tests.EditMode` 6045 条只红 `ClipRectRenderTests.Every_shader_honours_the_masks_softness`
（main 上就红）；`EditorOnly` 482 条、`PlayMode` 363 条全绿。`dotnet format --verify-no-changes --severity warn` 对改动的文件干净；`UIXmlLint`
CLI 照常编译运行（`Core/IR` 新增的 `RuntimeLintPass` 是纯 C#）。在宿主工程中跑通。
