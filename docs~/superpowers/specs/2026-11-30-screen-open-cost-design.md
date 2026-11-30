# 打开 Screen 的成本

> 状态：**已对齐**（2026-11-30 作者同意按 §3 的顺序做，跳过 plan 直接实现）。分支 `perf/screen-open`。
> 相关：`2026-11-30-template-instance-build-cost-design.md`（运行期子树改成未激活时建——本文把同一件事推到整屏）；
> `2026-06-02-state-color-absolute-modulate-design.md`（`*Modulate` 的扇出）；`2026-06-13-gradient-color-design.md`（颜色解析）。

## 1. 问题

`Tests/Perf/ScreenOpenBenchmark`：一块约 220 个节点、全靠 `<Style>` 类与模板装扮的大屏（虚拟卡片网格、属性行、chips、可折叠区），打开后往网格推
100 项（首窗 48 张卡）。编辑器里（9 轮中位数）：解析 + 展开 3.8 ms、打开 79 ms、首推 125 ms、之后的画布更新 48 ms、重开 92 ms。

用临时计时器拆开（只在本地分支上，量完即删），可以去掉的有四块：

1. **整屏在激活的树上应用属性。** `Screen.Open` 先在未激活的根下建结构，`SetActive(true)` 之后才应用属性——当初是为了量字时 TMP 已经
   `Awake`。代价是每写一个属性都要标脏、沿父链找布局组：同一种控件，在整屏里 `ApplyCommon` 每个 150–260 µs，在卡片里（运行期子树，未激活时
   应用）只要 15–33 µs；设文字、设字号同理。应用占了打开的四分之三。
2. **颜色每次都重新解析。** `UI.Theme.ResolveSpec` 每次都重拆渐变、`/alpha`、查主题链，7–9 µs 一次，开屏加首推约一千次。
3. **程序化面板的重复功。** 建面板、写颜色与形状、刷材质参数（平均每块 1.4 次）合计是建卡里最大的一块。
4. **`*Modulate` 每个 Graphic 一个 reactor。** 一张卡 17 个组件、17 份订阅，装一次约 0.25 ms。

另有一块没拆开：画布更新里 Unity 的 `Layout` 占 28–39 ms，是单项最大，单独查（§3.5）。

## 2. 目标 / 非目标

**目标**：上面四块；打开后的层级、组件、属性值、交互状态与现在逐节点一致；`Screen.Open` 对外的时序不变（返回时已激活、`OnOpened` 前后关系、
初始隐藏仍在测量之后）。

**非目标**：路由保活；`new GameObject` / `SetParent` 本身（卡片里每个节点 24 µs、单测 9 µs，原因待查）；TMP 自己的建网格。

## 3. 设计

### 3.1 整屏也在未激活时应用（D1）

- `Screen.Open` 的顺序改为：建结构（根未激活）→ 激活的 Add 块 → **应用属性（根仍未激活）→ 激活根** → 算缩放（`RecomputeFactorScale` /
  `ApplyScales`）→ pixel snap → 延后的初始隐藏 → 其余照旧。只挪了「激活根」这一行。
- 激活放在「打开中」窗口（`IsOpening`）之内：触发器与 `<Show>` 在 `OnEnable` 时回放状态，看到的是「这是初态」而不是「用户刚改了」，与今天应用时
  的判断一致。
- 激活放在算缩放之前：激活会让根的 RectTransform 量到画布尺寸、触发 `RectTransformDimensionsChanged`；那时 `_hasFactorScale` 还没算出来，
  只走 `ApplyCanvasScaler` 这条轻路——与今天相同，不会把整屏再 ReSolve 一遍。
- **可行性**：`TmpPrimer` 之后，未激活的 TMP 量得准（`Screen` 里那段注释已写明「历史原因如此，现在延后只为顺序」）；运行期子树已经这样做了，
  对照测试兜着。
- **对照**：留一个只给测试用的内部开关（`Screen.ApplyOnActiveTreeForTests`）切回旧顺序；`ScreenOpenParityTests` 对一组整屏样本分别用新旧
  顺序打开，按运行期子树那套两段比对（建好时；把隐藏节点全部显示出来之后）逐节点比较。

### 3.2 颜色解析缓存（D2）

- `ResolveSpec(value)` 的结果按原串缓存；主题库有任何变化（切主题、注册 / 重载主题、改颜色 token）都整表作废（`ThemeStore` 加一个版本号）。
- 解析失败（抛异常）不进缓存。`ColorSpec` 是不可变值（渐变的数组建好后只读），缓存安全——实现时核实。

### 3.3 程序化面板（D3）

实现时先用计时器把建面板、写属性、刷材质拆细，再去掉其中的重复功（预期：未激活时不急着刷材质——`OnEnable` 会刷；同一 pass 内只刷一次；
标脏在未激活时尽早返回）。以基准量出来的为准，每一刀单独记录。

### 3.4 `*Modulate` 扇出合成一个组件（D4）

- 控件的底图（`targetGraphic`）上那一个 reactor 同时持有扇出列表：一份订阅、一条乘色补间驱动整张列表；不再给每个后代 Graphic 挂组件。
- 行为不变：底图的填充（绝对色 / 选中底色）、乘色、首帧直接到位、渐变与跨透明直接切、TMP 子网格同步、目标被销毁时的补间安全、`SetBase` /
  `SetSelected`；离开扇出的 Graphic（被剪枝、被别的 Selectable 接管）照旧把乘色复位到白。

### 3.5 画布更新里的 Layout（调查）

做完上面四项后单独拆：布局组里 TMP 的尺寸查询、嵌套布局组、库自己的 `ILayoutElement`（hug / clamp / LayoutLink）各占多少。结论另记，不在本文实现。

## 4. 行为变化

1. 自定义控件在整屏里的 `[UIAttr]` setter、`OnAfterApply` 也在未激活状态下运行（运行期子树已经如此），组件的 `Awake` / `OnEnable` 在应用完之后。
   C# skill 的 Custom controls 一节改成「整屏与运行期子树都这样」。
2. 其余三项不改外部行为。

## 5. 测试

- D1：测试控件记录整屏打开时 setter / `OnAfterApply` 的 `activeInHierarchy`（改后为 false，打开后为 true）；声明了 `Nx` scale 的屏打开时不多跑一遍
  ReSolve；`ScreenOpenParityTests`（新旧顺序，样本覆盖各类控件、绑定页的 TabBar、Pages、Toggle 组、禁用的 Btn、开场 Animation、带 scale 的 Text、
  hug 的栈、基准里那块大屏）。
- D2：同一原串第二次不再解析；切主题、改 token 后重新解析；解析失败照抛。
- D3、D4：现有的面板 / 状态视觉用例全绿；D4 加「一张卡只有一个 reactor」「离开扇出的 Graphic 复位」等。
- 每项之后跑 `ScreenOpenBenchmark` / `TemplateInstanceBuildBenchmark`；最后 main ↔ 分支交替比两轮。

## 6. 提交

1. test(perf)：`ScreenOpenBenchmark`（已提交）。 2. docs：本 spec。 3. D1。 4. D2。 5. D3。 6. D4。 7. Layout 调查结论与实施记录。
