# `<Progress>` 瘦身：只建画得出来的层

> 状态：**已实现**（实施记录见 §6）。分支 `perf/progress-slim`。
> 相关：`2026-05-27-progress-control-design.md`（PB-D7 / D8 / D9 / D16：层的划分与默认值）；
> `2026-09-18-progress-fill-surface-design.md`（填充是主表面、`radius` 的三个去处、值在 shader 里切）；
> `2026-08-26-procedural-surface-design.md`（`__Surface` 的来历：Graphic 不能与 Image 同节点）；
> `2026-11-30-template-instance-build-cost-design.md`（运行期子树的建造成本，§2 把 `new GameObject` 本身留作非目标）。

## 1. 问题

一条 `<Progress>` 今天的结构：

```
Progress                 RectTransform，无 Graphic
├─ MaskWrapper           RectTransform；有 mask 时再挂 Image|ProceduralPanel + Mask
│  ├─ Bg                 Image，未声明 bg / bgColor 时停用
│  │  └─ __Surface       LayoutElement + ProceduralPanel（圆角色底时）
│  └─ Fill               Image
│     └─ __Surface       LayoutElement + ProceduralPanel（填充走 SDF 时）
└─ Frame                 Image，未声明 frame / frameColor 时停用
   └─ __Surface          （frameRadius 时）
```

- **不画的层也建。** `Bg` 与 `Frame` 在 `OnAttached` 里先建好、停用着等声明；`MaskWrapper` 不管有没有 mask 都在。最简单的一条色条也是
  5 个 GameObject，其中真正画东西的只有 2 个。
- **SDF 层是「Image 节点 + 子节点」两层。** `ProceduralSurface` 把面板挂在被它顶替的 Image 节点下面（Graphic 是
  `[DisallowMultipleComponent]`，面板不能与 Image 同节点），Image 停用、清 sprite 但留着。于是一条带 `radius` 的色条——最常见的
  HUD / 属性条写法——是 7 个 GameObject、19 个组件，画东西的是两个 `__Surface`。

条形一多，这笔账就成倍放大：每行带一排属性条的列表、卡片，每次实例化每条都要付一遍；虚拟列表的首个窗口、静态占位行也一样。
编辑器里用 `ProgressBuildBenchmark`（`Tests/Perf`，一个模板一条，`Screen.Instantiate` ×200，7 轮取中位数）量的现状：

| 形态 | GameObject | 组件 | 建造 ms/条 | 画布更新 ms/条 | 合计 |
|---|---|---|---|---|---|
| 色条 `bgColor fillColor` | 5 | 11 | 0.126 | 0.009 | 0.135 |
| 圆角色条 `radius bgColor fillColor` | 7 | 19 | 0.231 | 0.010 | 0.240 |
| 发光胶囊 `radius=pill … glow` | 7 | 20 | 0.238 | 0.010 | 0.248 |
| 只有填充 `fillColor` | 5 | 11 | 0.132 | 0.005 | 0.137 |
| 位图 `bg fill` | 5 | 11 | 0.160 | 0.032 | 0.192 |
| 圆角位图（自动遮罩） | 6 | 18 | 0.217 | 0.026 | 0.243 |
| 带框 `frame frameColor bgColor fillColor` | 5 | 11 | 0.142 | 0.025 | 0.167 |

节点本身的价钱（同一编辑器里在未激活父节点下逐个建、各 2000 次的均值）：空 GameObject + `SetParent` 约 8 µs，加 `Image` 约 19 µs，
加 `ProceduralPanel` 约 30 µs。圆角色条比色条多出的 0.1 ms，几乎就是那两个 `__Surface`。

## 2. 目标 / 非目标

**目标**：一条 `<Progress>` 只建正在画的层；每层的位图面与 SDF 面是同一父节点下的兄弟，第一次要画时才建，之后只切换显隐、
永不销毁；没有 mask 就没有 `MaskWrapper`。渲染与行为与今天一致：绘制顺序（底 < 填充 < 框，遮罩只裁底与填充）、各层 rect、
值的切法（rect 或 shader 里的 cut）、颜色与渐变、`tint`、遮罩、点击穿透（各层都不接射线）、Variant / 主题来回切换、`GetNativeSize`、
C# 运行期赋值。

| 形态 | 现在 | 之后 |
|---|---|---|
| 只有填充 | 5 | 2（根、`Fill`） |
| 色条 | 5 | 3（根、`Bg`、`Fill`） |
| 圆角色条 / 发光胶囊 | 7 | 3（根、`BgSurface`、`FillSurface`） |
| 位图 | 5 | 3（根、`Bg`、`Fill`） |
| 圆角位图（自动遮罩） | 6 | 4（根、`MaskWrapper`、`BgSurface`、`Fill`） |
| 带框 | 5 | 4（根、`Bg`、`Fill`、`Frame`） |

**非目标**：

- 其他控件的 `__Surface`（Btn / Toggle / Slider / Frame …）。同样的「兄弟面」做法以后可以推广，但它们有 `Selectable.targetGraphic`、
  状态色 reactor、内容层（`pressedOffset` 承载层）要一起考虑，另案。
- `ProceduralPanel` 自身的单件开销（带它的节点约是带 `Image` 的 1.6 倍）。
- XML 与属性语义、lint：一概不变。

## 3. 设计

### 3.1 结构

```
Progress                       RectTransform，无 Graphic（不变）
├─ [MaskWrapper]               只在需要遮罩时建：Mask + Image（mask=）| ProceduralPanel（maskRadius / 自动跟随）
│  ├─ [Bg] | [BgSurface]
│  └─ [Fill] | [FillSurface]
├─ [Bg] | [BgSurface]          没有 MaskWrapper 时直接挂在根下
├─ [Fill] | [FillSurface]
└─ [Frame] | [FrameSurface]
```

方括号里的节点都是**第一次要画时才建**。同一层的两张面最多各一个，正在画的那张激活，另一张（若建过）停用。

### 3.2 每层两张面

- **位图面**（`Bg` / `Fill` / `Frame`）：`Image`，`raycastTarget=false`（PB-D16），sprite / 颜色 / 渐变 / `tint` 照旧写在它上面。
  `Fill` 的 rect 照旧跟着值走（`mode="scale"`）或铺满后用 `fillAmount`（`mode="fill"`）。
- **SDF 面**（`BgSurface` / `FillSurface` / `FrameSurface`）：`ProceduralPanel`，铺满，`raycastTarget=false`；`FillSurface` 的 rect 永远是整条，
  值是 shader 里的 cut（09-18 §5.2）。不再挂 `LayoutElement(ignoreLayout)`：Progress 的根与 `MaskWrapper` 没有布局组，
  它原本是为 `<Collapsible>` 这类宿主加的。
- **用哪张面**：规则不变——填充在声明了任何程序化属性、或有 `radius` 而不是位图时走 SDF（09-18 §5.1，`PUI-PROC-SPRITE-CONFLICT`）；
  色底（`bgColor` 且没有 `bg` 位图）在有 `radius` 时走 SDF；框在声明了 `frameRadius` 时走 SDF。
- **层开不开**：不变——底看 `bg` / `bgColor`，框看 `frame` / `frameColor`，填充永远开（PB-D7）。
- **`frameRadius` 只在框开着时才让 SDF 面画。** 今天 `__Surface` 在停用的 `Frame` 里面，框没开时它自然看不见；变成兄弟之后，
  这个门得明着写。
- **停用代替「Image 退位」**：SDF 面在画时，同层的位图面整个节点停用；今天是 Image `enabled=false`、sprite 清空、快照留着等还原
  （`ProceduralSurface.Retire` / `Restore`）。位图面的 sprite 是 Progress 自己记着的声明，不需要快照。

### 3.3 状态归 Progress，面只是投影

- setter 只记状态（各层的 sprite 与是否声明、`ColorSpec`、`tint`、值 / 方向 / 模式），再推给**已经建了**的面；后建的面从这些状态初始化。
  默认值与今天的 Image 默认值相同（白色、无 sprite）。
- **应用 pass 里 setter 不建面**：属性顺序不定，`bgColor` 先到、`radius` 后到时，中途就建一张马上又要停用的位图面，正是要省的东西。
  建面、切换显隐、排兄弟顺序都在 `OnAfterApply` 里一次做完。pass 之外（C# 赋值）setter 立即 reconcile，与今天一样。
- **兄弟顺序**：每建一张面就按固定顺序（底的两张、填充的两张，然后框的两张）重排一次，所以无论哪张先建，绘制顺序都对；
  根下若有别的东西（`<Decor>` 等后来挂上的节点）留在这些面之后。
- **`GetNativeSize`**（框的 sprite，其次底的 sprite，否则 160×16）读记着的 sprite，不读 Image：`ApplyCommon` 在 `OnAfterApply` 之前，
  首个 pass 量尺寸时面可能还没建。像素/单位按 Image 的算法取（活动画布的 `referencePixelsPerUnit`，没有则 100）。

### 3.4 `MaskWrapper` 按需

- 需要遮罩时才建：`mask=` 位图（setter 里立即建，与今天相同），或程序化遮罩（显式 `maskRadius`，或位图填充时自动跟随 `radius`）。
- 建在根下第 0 位；已经建好的底 / 填充面按原顺序移进去（`SetParent`，本地 rect 不变——包装层铺满、零边距），之后的面直接建在里面。
- 首个 pass 里遮罩的判断挪到 `OnAfterApply` 的最前面（它只看 setter 记下的状态），在那里建的面都直接建在包装层里，常见形态
  （圆角位图：自动遮罩）首建不挪节点。例外只有一种：显式遮罩与 SDF 填充同时声明时，`glow` 这类属性的 setter 在 pass 中途就把
  `FillSurface` 建在了根下，`MaskWrapper` 建好时把它挪进去一次。运行期第一次需要遮罩时同样挪一次。
- 建了就留着：不再需要时停用 `Mask` 与遮罩图形，与今天一样（`PUI-PROG-MASK-VARIANT` 照旧禁止在 Variant 里改 `mask`）。
- `showMaskGraphic`（位图遮罩兼当底，PB-D9）看底层开没开，不再看 `Bg` 节点的 `activeSelf`。

### 3.5 `ProceduralSurface` 的「面」模式

- 新构造：面板工厂 + 静止色（没有本 pass 的 `SetFill` 时取的填充色）。这个模式下没有宿主 Image（不退位、不还原），不每 pass 把节点
  拉回第 0 位，节点由工厂建在控件想要的位置。显隐（`SetActive`）与逐 pass 的「本 pass 声明了没有」照旧。
- `ProceduralControl` 加一个可覆写的 `CreateSurface()`（主表面）和一个 `AddInnerSurface(工厂, 静止色)` 重载。其余控件不受影响。
- 静止色：填充 / 底 / 框各取 Progress 记着的最近一次 `fillColor` / `bgColor` / `frameColor`（默认白）。今天是从被顶替的 Image 上读颜色，
  而那个颜色正是同一个 setter 写的，结果相同。

### 3.6 看得见的差异

- **层级路径与名字。** `MaskWrapper/Fill` → `Fill`；`Fill/__Surface` → `FillSurface`；没画过的层不存在（`transform.Find("Frame")` 为 null）。
  按路径伸进 Progress 内部的代码会断——这是内部结构，skill 里的组件表随之更新。
- **运行期才第一次建的面**（比如代码给一条从没有底的条写 `BgColor`）要到下一个 pass 才被上层的状态视觉收进去
  （外层 `<Btn>` 的 `*Modulate`、禁用灰）——与任何运行期新建的节点一样。今天预建的停用 `Bg` 在建造时就被收进去了。

## 4. 测试

- **先红**：`ProgressStructureTests` 按形态钉住结构——只建画的层、两张面互为兄弟且只激活一张、`MaskWrapper` 只在有遮罩时出现、
  首建不挪节点、运行期第一次要遮罩时把已有的面按顺序挪进去、任何建面顺序下绘制顺序都对、框没开时 `frameRadius` 不画、
  后建的面带上 `tint` 与渐变、Variant 来回切只切显隐不重建、首个 pass 的原生尺寸来自 sprite。
- **按路径断言的老测试**换成新路径：`ProgressTests`、`ProgressFillSurfaceTests`、`InnerLayerRadiusTests`、`AttributeReversibilityTests`、
  `GradientColorAttrTests`、`ImageTintTests`。断言的行为不变，只是找节点的方式变了。
- **`ProceduralSurfaceRolloutTests`**：它的「宿主 Image 退位」类契约描述的是子节点模式；Progress 改用面模式，与 Cooldown 一样单列，
  另有一条钉住面模式的契约（同层位图面停用、退出 SDF 时回来、SDF 面不接射线、铺满它的父节点）。
- **基准**：`ProgressBuildBenchmark`（`Tests/Perf`）前后各跑一次，记进 §6。

## 5. 文档

- `authoring-promptugui-xml/SKILL.md` 组件表的 `<Progress>` 行：层按需建、两张面的名字、`MaskWrapper` 只在有遮罩时存在。
- `reference/controls-progress.md` 的「mask × bg 四种组合」表：改成按层描述（`MaskWrapper` 的组件、底层开不开），不再写 `Bg.SetActive`。
- 没有公开 C# API 变化，C# skill 不动。

## 6. 实施记录

- **结构**：按 §3 实现。`ProceduralSurface` 多了面模式构造（工厂 + 静止色），`ProceduralControl` 多了 `CreateSurface()` 与
  `AddInnerSurface(工厂, 静止色)`；其余控件走原来的子节点模式，行为不变。
- **基准**（`ProgressBuildBenchmark`，同一编辑器、同一会话前后各跑一次，每条的中位数）：

  | 形态 | GameObject | 组件 | 合计 ms/条（前 → 后） | |
  |---|---|---|---|---|
  | 只有填充 | 5 → 2 | 11 → 4 | 0.137 → 0.060 | −56% |
  | 色条 | 5 → 3 | 11 → 7 | 0.135 → 0.097 | −28% |
  | 圆角色条 | 7 → 3 | 19 → 7 | 0.240 → 0.109 | −55% |
  | 发光胶囊 | 7 → 3 | 20 → 7 | 0.248 → 0.110 | −56% |
  | 位图 | 5 → 3 | 11 → 7 | 0.192 → 0.130 | −32% |
  | 圆角位图（自动遮罩） | 6 → 4 | 18 → 11 | 0.243 → 0.167 | −31% |
  | 带框 | 5 → 4 | 11 → 10 | 0.167 → 0.153 | −8% |

  画布更新那一列前后基本不变：省掉的都是不画东西的节点。
- **测试**：新增 `ProgressStructureTests`（15 条，先红 13 条后全绿）；迁移 7 个按路径找节点的测试类，断言的行为不变；
  `ProceduralSurfaceRolloutTests` 把 Progress 单列为面模式并补一条契约。两条读回像素的渲染测试（圆角两端、位图走遮罩）不改即过。
  EditMode 6696/6696、PlayMode 387/387 全过。
- 在宿主工程中跑通。
