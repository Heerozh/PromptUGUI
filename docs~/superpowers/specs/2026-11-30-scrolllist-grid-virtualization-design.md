# `<ScrollList virtualize columns>` —— 网格虚拟化

> 状态：**已实现**（2026-11-30，作者同意 §12 的全部建议；分支 `feat/scrolllist-grid-virtualization`；计划见
> `docs~/superpowers/plans/2026-11-30-scrolllist-grid-virtualization.md`；实现期的偏差与基准数字见 §15）。
> 需求来源：宿主工程的卡片网格（物品栏 / 卡牌库这一类，多列、等大的格子，项数可以上千）。
> 相关：
> `2026-09-29-scrolllist-virtualization-design.md`（行虚拟化；本文兑现它 §11 非目标的第一条「网格的虚拟化。网格格子等高，最容易」与
> VIR-D2「网格另开」。对账、池、key、锚点与粘边、未激活、首帧、重入、bind 异常都沿用那份，本文只写网格不同的地方）、
> `2026-09-10-scrolllist-grid-and-static-children-requirements.md`（网格模式本身：`columns` / `cellSize` / 静态占位）、
> `2026-09-14-scrolllist-row-reuse-design.md`（位置复用与 bind 契约）、
> `2026-11-16-drag-drop-design.md`（P1「控件子树不能克隆」、P23 / `PUI-DRAG-VIRTUAL`「虚拟列表的行不能当拖源」）。

## 1. 问题

`virtualize` 今天只给单列：`columns ≥ 1` 的列表在 `PreConfigureContent` 被降级为普通网格（`PUI-SCROLL-VIRTUAL-LAYOUT`），
每一项都实例化一份行模板。于是网格有三笔成本都随项数 N 线性增长：

1. **打开**：首次推送实例化 N 格。卡片模板十几个节点，实例化的成本按「节点数 × N」算。
2. **推送**：每次推送对 N 格各调一次 `bind`，Content 的 `GridLayoutGroup` 排 N 格。
3. **滚动与常驻**：N 格全部常驻；滚动的每一帧，`RectMask2D` 的裁剪和 Canvas 合批都要遍历 N 格里的全部 Graphic，
   哪一格变了都会让整块重新合批。

宿主实测的结论（数字留在宿主那边）：成本确实随项数线性增长；分帧实例化只是把打开的那一下摊开，总量不变，第 2、3 项也不变。
本仓库自己的数字由 §8 的基准给出（M0 先量非虚拟网格做对照）。

网格是虚拟化里最容易的形状：格子等大（`cellSize` 是网格模式的必写项），行高、行偏移、总高都是乘法，
不用量也不用估。

## 2. 否决的方案

**A. 分帧实例化 / 分帧 bind（宿主侧或库里）。** 只摊开首开，总量不变；常驻的格子、滚动时的裁剪与合批、每次推送的 N 次 bind 都还在。

**B. 宿主把一行 C 张卡拼成一个行模板，走现成的单列虚拟化。** 不改库就能做，但每个网格宿主都要写一遍；列数随变体变（横竖屏不同列数）时
要重新分组、行模板要按最大列数写满再藏；格子不再是列表的「行」，`ScrollIntoView` / `ScrollToIndex` / `IndexOfRowHost` /
行内 Popover 的锚点语义都对不上。

**C. 克隆模板原型（`Object.Instantiate`）来降低单格实例化成本。** 不可行：控件子树不能克隆（drag-drop spec P1，程序化面板的参数不在
序列化字段里，克隆出来是透明的）。而且就算能，也只是把常数降下来，三笔成本仍随 N 线性增长。

**D. 新控件 `<VirtualGrid>`。** 同 2026-09-29 §2-D 否决的理由。

**E. 照搬单列的 `Leading` / `Trailing` 浮点。** `GridLayoutGroup` 子类前后各加一段空白，可行。但列数或格高随变体改变时（典型：转屏），
如果 Canvas 布局先于列表下一次同步，已实现的格子会按新列数排在旧的 `Leading` 下面，整块错位一帧。
所以改为**按项下标绝对定位**（§5.3）：组只要知道「窗口第一项的下标」和「项数」，改变列数的那一帧，格子就已经落在新几何里各自的位置上
（滚动位置由下一次同步按锚点平移，§5.3 末条）。

## 3. 方案总览

```
ScrollList 根 (PuiScrollRect)
├─ Viewport ─ Content  (WindowedGridLayoutGroup + ContentSizeFitter)
│               ·  Content 高 = 整个网格的高（按项数、列数、格高、间距、padding 算）
│               ├─ cell[first] … cell[last]   ← 只有窗口里的格子存在；第 k 个子节点放在第 first + k 项的格位上
├─ Scrollbar
└─ Pool (inactive，带一个禁用的 GridLayoutGroup) ─ 停放的空闲格子
```

- **窗口按整行切。** 与 `[S − m, S + V + m]` 相交的行，`m` = 一行（格高 + 竖向间距）；
  `first = 首行 × C`、`last = min(N, (末行 + 1) × C) − 1`。窗口的第一个格子总在第 0 列。
- **几何是精确的。** 不量高、不估算，没有种子行，也不用把格子逐个比对是否被外部改了高。
- **其余都沿用单列的虚拟模式**：`newToOld` 下标映射（有没有 key 都行）、已实现的格子跟着项走、池、锚点与粘边、未激活只记数据、
  首帧先强制布局、同步期间的推送与 `ScrollTo*` 入队、bind 异常的收集与重抛。同步只是把「几何从哪来」换成网格模型。
- **成本。** 推送 = 已实现格数次 `bind` + 窗口内布局；滚动 = 新进窗口那几行的 `bind`；常驻 ≤ (⌈V / p⌉ + 3) × C 格（V 视口高、p 行距，§5.2）。
  都与 N 无关。

## 4. 作者面

### 4.1 XML

- **`virtualize="true"` + `columns ≥ 1` = 虚拟网格。** 不加新属性。
- `cellSize` 照旧必写（`PUI-SCROLL-COLUMNS-CELLSIZE` 不变）：它就是行高。
- `columns` / `cellSize` / `spacing` / `padding` 可以随变体变（典型：横屏 4 列、竖屏 6 列，格子尺寸也不同）：变了就按新几何重切窗口，
  用户正在看的那一项留在原来的高度（§5.4）。
- **网格还是单列，实例化时定型。** 某个变体里是网格、另一个变体里是单列（`columns="0"` 或根本没写）的 `virtualize` 列表 →
  `PUI-SCROLL-VIRTUAL-LAYOUT`；运行时保持实例化时的形态，警告一次。只是正列数之间的变化（4 ↔ 6）不受影响。
- 其余不兼容项照旧：`direction="horizontal"`（`…-LAYOUT`）、`reorder`（`…-REORDER`）、`reuseItems="false"`（`…-REUSE`）、
  无上限的 `hug`（`…-HUG`）、缺 `itemTemplate`（`…-TEMPLATE`）、行里的拖源（`PUI-DRAG-VIRTUAL`，它本来就只看 `virtualize`）。

```xml
<ScrollList id="bag" anchor="stretch" itemTemplate="Card" virtualize="true"
            columns="4" columns.portrait="6" cellSize="60x80" cellSize.portrait="52x72"
            spacing="4" padding="4,0">
  <Scrollbar overlay="true"/>
  <Card name="Placeholder"/>   <!-- 预览占位：首次推送之前照常排版，首次 BindItems 销毁 -->
</ScrollList>
```

### 4.2 C#

**没有新 API。** 现有成员在虚拟网格上的含义：

| 成员 | 虚拟网格上 |
|---|---|
| `BindItems`（带 / 不带 key） | 同单列虚拟模式；key 让格子跟着项走（排序、筛选、增删时没变的项不换格子、不重排版） |
| `ScrollToIndex(i)` | 第 i 项**所在行**的上沿对齐视口上沿，夹在可滚范围内；上界是 `ItemCount` |
| `ScrollToStart` / `ScrollToEnd` / `IsAtEnd` / `OnAtEndChanged` / `stickToEnd` | 同单列；末端 = 最后一行 |
| `ScrollIntoView(target)` | 同单列：只到已实现的格子（未实现的用 `ScrollToIndex`） |
| `SlotCount` / `ItemCount` | 已实现的格子数 / 最近一次推送的项数 |

### 4.3 lint

| 代码 | 变化 |
|---|---|
| `PUI-SCROLL-VIRTUAL-LAYOUT` | 触发条件改为：`virtualize` 同时有 `direction="horizontal"`（基础值或任一变体），**或** `columns` 在基础值与各变体之间网格 / 单列混用（`DeclaresGrid` 为真，但基础值或某个变体的值不是 ≥ 1 的整数）。只写 `columns="4"` 或 `columns="4" columns.portrait="6"` 不再报 |

其余 `PUI-SCROLL-VIRTUAL-*` 的条件不变，说明文字里「单列」改成「虚拟列表」。规则仍在 `ScrollListRules.CheckVirtualize`，
只由 CLI 调用；运行时由列表自己 `WarnOnce`（VIR-P1）。

## 5. 语义细节

### 5.1 网格模型 `VirtualGridModel`（纯数学）

- 输入：项数 N；每次同步从活的布局组读入列数 C（≥ 1）、格高 h（`cellSize.y`）、竖向间距 g（`spacing.y`）、上下 padding（同 VIR-P9：
  组每次 ReSolve 都按属性到达顺序被重写，模型不缓存来源）。行距 `p = h + g`，按 `max(p, 0.01)` 防除零。
- 行数 `R = ⌈N / C⌉`；第 i 项在第 `⌊i / C⌋` 行、第 `i mod C` 列；行顶 `offset(r) = padTop + r × p`；
  `total = padTop + padBottom + (R > 0 ? R × h + (R − 1) × g : 0)`（与 `GridLayoutGroup` 自己的公式一致）。
- `TryWindow(top, bottom)`：首行 = 行底 `> top` 的最小行，末行 = 行顶 `< bottom` 的最大行，夹到 `[0, R − 1]`。N > 0 时至少一行。
  返回的是项区间 `[首行 × C, min(N, (末行 + 1) × C) − 1]`。都是 O(1)，没有前缀和。
- `IndexAt(y)`：y 所在行的第一项（夹到首末行）；`OffsetOf(i)`：第 i 项所在行的行顶。
- 推送只改项数，没有逐项状态（`Remap` 只取 `newCount`）。
- 与 `VirtualLayoutModel` 实现同一个内部几何接口（`Count` / `Total` / `OffsetOf` / `IndexAt` / `TryWindow` / 余量），同步只经这个接口取几何。
  量高相关的步骤在网格模式下跳过：种子行、`MeasureWindow`、`RealizedRowsChanged`、视口变宽时的整体失效。
- 位置公式（行顶、总高）写成一个静态函数，模型与 §5.3 的布局组共用，两边不会算出两个数。

### 5.2 窗口与余量

- 余量 = 一行（`p`）。视口高 V 时常驻格子 ≤ (⌈V / p⌉ + 1 + 2) × C：可见行最多 ⌈V / p⌉ + 1（上下各切到半行），再加上下余量各一行。
- 窗口在内容挪动之后、渲染之前的同一帧里实现（同单列 §5.2），快速甩动也不会露出空白。

### 5.3 布局：`WindowedGridLayoutGroup`

`GridLayoutGroup` 的子类，是虚拟网格 Content 上的组。`ApplyLayoutMode` 照旧把它当网格配置（FixedColumnCount、UpperLeft、横向先排），
`ApplyGroupMetrics` 照旧写 `spacing` / `cellSize` / `padding`（`case GridLayoutGroup` 覆盖子类）。

- 列表每次同步交给它两个整数 `FirstIndex`（窗口第一项的下标）与 `ItemCount`；变了就 `SetDirty()`。
- **窗口化时**（首次推送之后）：
  - `CalculateLayoutInputVertical`：min = preferred = 整个网格的 `total`（§5.1 的静态函数，参数取组自己此刻的 `constraintCount` /
    `cellSize` / `spacing` / `padding`）。`ContentSizeFitter` 因此把 Content 撑到整个网格。
  - 放置：第 k 个子节点（兄弟序）放在第 `FirstIndex + k` 项的格位上：`x = padLeft + 列 × (cellSize.x + spacing.x)`、
    `y = padTop + 行 × p`，尺寸 = `cellSize`（`SetChildAlongAxis`，并像基类一样登记 `DrivenRectTransformTracker`）。
  - **隐藏的、`flow="false"` 的子节点不放，但占着它的格位**，后面的格子不挪位置。单列虚拟模式是把隐藏的行折叠掉，网格不能这么做：
    折叠会让窗口里后面的格子整体挪一格，与窗口外的项对不上。列表照旧警告一次（单列的 `hidden-row` 内部键，措辞改成「隐藏的格子
    留空位；要过滤就过滤数据」）。
  - 横向的 min / preferred 与 `GridLayoutGroup` 相同。
- **未窗口化时**（首次推送之前）：与 `GridLayoutGroup` 完全相同，静态占位照今天排版（隐藏的占位照旧折叠）。
- 按下标绝对定位的好处见 §2-E：列数或格高变了的那一帧，Canvas 布局即使先于下一次同步，格子彼此之间也不会错位，各自落在新几何的格位上。
  这一帧还没兑现的只有两样，下一次同步（`LateUpdate`）补上：滚动位置还停在旧值，锚项要靠下一次同步平移回原来的高度；窗口边缘可能缺一两格，
  而且缺的格多半落在余量行里。ReSolve 发生在 `ScrollRect.LateUpdate` 之前的话，同一帧就同步完了，连这一帧也没有。

### 5.4 锚点与粘边

- 沿用 2026-09-29 §5.4：锚 = 本次同步之前已经实现、并且与视口相交的第一个格子（项身份 + `delta = 格顶 − S`）；同步之后把锚项**所在行**
  放回原来的高度。粘边、首推、来自另一个绑定的推送（VIR-P4）、滚动路径只平移 / 推送路径才夹取（VIR-P6）都不变。
- **列数 / 格高变了**：锚项的新行按新几何算。所以转屏时，用户正在看的那一项留在原来的高度（可能换到这一行的另一列）。
- **前面增删项会让后面的项重排**（换行）：锚项留在原来的高度，可能挪到这一行的另一端。这是网格本身的重排，不是跳动。

### 5.5 推送、对账与池

- 同 2026-09-29 §5.5–§5.7：`newToOld`、已实现格子按映射换到新下标（被删项的格子立刻停放、不再 bind）、窗口对账（离开的格子先交给
  新进的项，剩下的停放，再不够从池里取，最后才实例化）、兄弟序钉成窗口序、模板名变了 / `Dispose` / 首推清表时一起释放。
- **池容器里那个禁用的布局组与 Content 同类**：网格列表放禁用的 `GridLayoutGroup`（今天一律是 `VerticalLayoutGroup`）。ReSolve 重放
  停放中的格子时，`Control.ApplyCommon` 按父级判分支，这样走的是网格子节点那一支（不写 LayoutElement、不挂 ClampFitter / HugElement）。
  格子回到 Content 时就不会带着单列分支留下的组件。非虚拟网格的 `Retire` 走同一个池，一并生效。

### 5.6 bind 之前格子已是 `cellSize`（两种网格都做）

- 要 bind 的格子，尺寸不等于当前 `cellSize` 的，在 bind 之前先把 LayoutHost 设成 `cellSize`（两轴 `SetSizeWithCurrentAnchors`）：
  新实例化的、从池里取出的、`cellSize` 随变体变过之后的都会碰到；被别的项接手、尺寸已对的不动。
- 原因：`GridLayoutGroup` 要到下一次 Canvas 布局才给新格子套尺寸，bind 回调此刻量到的是 RectTransform 缺省的 100×100。宿主按控件的
  实际像素选资源档位（图标、缩略图）时会选错。非虚拟网格今天在 `Rebuild` 里新建的行也是先 bind 后布局，一并修。

### 5.7 ReSolve 与尺寸变化

- `columns` / `cellSize` / `spacing` / `padding` 被 ReSolve 改了：`OnAfterApply` 置 pending（同单列 §5.11），下一个 `LateUpdate` 按新几何
  同步，锚点按 §5.4 保持。
- `Columns` setter：虚拟网格接受新的正列数（`ApplyLayoutMode` 更新 `constraintCount`），拒绝 `0`（`WarnOnce(…-LAYOUT)`，保持网格）；
  虚拟单列照旧拒绝 `≥ 1`。
- 视口变宽：网格不受影响（格子定宽、列数定）。视口变高：只重切窗口。

### 5.8 bind 契约（同 2026-09-29 §5.12，网格补一条）

1. `bind` 只对已实现的格子调用：推送时对全部已实现的格子，滚动时对新进窗口的格子。它可能在任何一帧的 `LateUpdate` 里被调用。
2. 格子滚出窗口后会被回收给别的项：回调要把格子显示的东西写满，格子上不在数据里的状态随之丢失。
3. 订阅写 `.AddTo(row)`：格子被重绑或停放之前释放。挂在宿主自己的 `CompositeDisposable` 上、只在下一次推送时才清的点击订阅，
   在滚动时会越积越多（同一个格子点一下触发好几份）。
4. 别在 `bind` 里藏格子来做过滤：藏了留空位（§5.3），列表警告一次。要过滤就过滤数据。
5. bind 时格子已是 `cellSize` 大小（§5.6）。

## 6. 配方（写进 SKILL）

```csharp
var bag = screen.Get<ScrollList>("bag");
bag.BindItems(inventory.Items,                    // Observable<IReadOnlyList<Item>>，可以上千项
    (IControl card, Item it) =>
    {
        card.Get<Text>("name").TextValue = it.Name;          // 每一项都写满：格子会被回收给别的项
        card.Get<Frame>("sel").Hidden = it.Id != selectedId;
        ((Btn)card).OnClick.Subscribe(_ => Pick(it.Id)).AddTo(card);   // .AddTo(card)，不要挂宿主的袋子
    },
    key: it => it.Id).AddTo(screen);

tabs.OnSelectionChanged.Subscribe(_ => bag.ScrollToStart()).AddTo(screen);   // 换页从头看由宿主决定
```

- 换页 / 换筛选时要不要回到顶部是宿主的选择：带 key 时，整页换掉（key 全不同）的推送会因为锚项消失而回到起点；
  只滤掉一部分的推送会停在原来那一项后面第一条还在的项上。

## 7. 实现地图

| 文件 | 改动 |
|---|---|
| `Runtime/Controls/ScrollList.cs` | `PreConfigureContent`：`_virtual` 不再排除 `columns`，另记实例化时的形态（网格 / 单列）；`ApplyLayoutMode` 选 `WindowedGridLayoutGroup`；`Windowed` 改为两种窗口组的公共入口；`Columns` setter（§5.7）；`Sync` 经几何接口、网格跳过量高步骤、每次同步写 `FirstIndex` / `ItemCount`；`Reconcile` 与非虚拟 `Rebuild` 在 bind 前套 `cellSize`（§5.6）；`EnsurePool` 按形态选禁用组（§5.5）；隐藏格子的警告措辞 |
| `Runtime/Controls/Internal/VirtualGridModel.cs`（新，纯数学） | §5.1，含与布局组共用的静态位置函数 |
| `Runtime/Controls/Internal/WindowedGridLayoutGroup.cs`（新） | §5.3（含 `#if UNITY_6000_7_OR_NEWER` 的 `SetLayoutInputForAxis` 两种调用，同 `WindowedVerticalLayoutGroup`） |
| `Runtime/Controls/Internal/VirtualLayoutModel.cs` | 实现几何接口，行为不变 |
| `Runtime/Core/Lint/ScrollListRules.cs` | `CheckVirtualize` 的 LAYOUT 条件与措辞（§4.3） |
| `Editor/XsdGenerator.cs` | 无改动（没有新属性） |

## 8. 测试（Red 先行）

**EditMode `Tests/EditMode/Controls/VirtualGridModelTests.cs`**（纯数学）：行数、行顶、总高（含 N = 0、最后一行不满、C > N）；
`TryWindow` 按整行切、至少一行、范围落在 padding / 间距 / 末尾之后；`IndexAt`；改列数 / 格高 / 间距后的同一组断言；`p` 为 0 不死循环。

**EditMode `Tests/EditMode/Controls/ScrollListVirtualGridTests.cs`**（固定 `cellSize` 的格子模板，C = 4）：

1. 推送 1000 项：Content 下的格子数 ≤ (⌈V / p⌉ + 3) × C；`SlotCount` = 已实现格数；`ItemCount` = 1000；`IsVirtual` 为真。
2. Content 高 = `padTop + padBottom + R × h + (R − 1) × g`，精确相等。
3. 滚到中间（写 `anchoredPosition` 后调 `RefreshWindow()`）：窗口内每一项的格子都在、兄弟序 = 项序、每格落在它的（行，列）格位上；
   滚出去的格子被复用（没有新实例）。
4. 带 key 推送（排序、裁头、前插、整页换掉）：格子跟着 key 走；视口在中间时锚项的屏幕高度不变；整页换掉时回到起点。
5. 变体改 `columns`（4 → 6）与 `cellSize`：窗口按新几何重切；锚项留在原来的高度；Canvas 布局先于同步的那一帧，已实现的格子已在新格位上（§5.3）。
6. 变体把 `columns` 改成 `0`：保持网格、警告一次 `PUI-SCROLL-VIRTUAL-LAYOUT`。
7. `ScrollToIndex(i)`：i 所在行的上沿对齐视口上沿（夹取）；`ScrollToEnd` / `ScrollToStart` / `IsAtEnd` / `OnAtEndChanged`。
8. bind 回调里读到的格子尺寸 = `cellSize`（新实例化的、从池里取出的都是）；非虚拟网格新建的行同样如此。
9. bind 里把一格 `Hidden = true`：留空位、后面的格子不挪；警告一次。
10. 池：窗口缩小时格子停进 `Pool`，池上的禁用组是 `GridLayoutGroup`；停放中 ReSolve 不给格子加 LayoutElement / fitter。
11. 未激活时推送：不调 `bind`；激活后窗口正确（同单列 §5.9）。首帧：列表在 `<VStack height="stretch">` 里、`UI.Open` 同帧推送 →
    窗口盖满视口。
12. 静态占位：首次推送之前按 `GridLayoutGroup` 排版（隐藏的占位折叠），首次推送时销毁。
13. `bind` 抛异常：推送路径重抛、簿记一致；滚动路径走 `UILog.Error`。

**改期望的既有用例**：`ScrollListVirtualModeTests.Virtualize_with_columns_falls_back_to_the_grid_and_warns` 改为「`virtualize` + `columns`
是虚拟网格、不警告」；`ScrollListVirtualRulesTests` 里 `columns='2'` 那条 `TestCase` 改为不报，`Virtualize_through_a_class_counts` 换成横向
或网格 / 单列混用的写法；`columns='0' columns.portrait='3'` 仍报。其余 `ScrollListGridTests` / `ScrollListVirtualTests` /
`ScrollListVirtualModeTests` / `ScrollListKeyedTests` 原样通过。

**Lint `Tests/EditMode/Lint/ScrollListVirtualRulesTests.cs`** 补：`columns="4" columns.portrait="6"` 不报；`columns.portrait="6"`（基础值没写）报；
`columns="4" columns.portrait="0"` 报；经 `class=` 带入同样判。

**PlayMode `Tests/PlayMode/Controls/ScrollListVirtualPlayTests.cs`** 补：惯性甩过 1000 项的网格，每一帧窗口都盖满视口（没有空白帧）；拖动中推送
（排序），手指下那一项不跳。

**性能基准**（`Tests/Perf/ScrollListVirtualGridBenchmark.cs`，按测试全名跑）：卡片形状的格子模板（一个 Btn 根 + 十来个带圆角 / 描边的 Frame +
一个 Icon + 三个 Text），C = 4。测「首次推送 + `Canvas.ForceUpdateCanvases()`」「同一份数据重推」「滚动一行 + tick + 更新画布」三项，以及
Content 下的格子数：虚拟网格 N = 100 / 1000 / 10000，非虚拟网格 N = 100 / 1000 作对照。期望：虚拟网格三项在各个 N 上同一量级、
首推 ≈ 窗口格数 × 单格实例化成本；重推、滚动在桌面编辑器 ≤ 2 ms。数字写进实施记录。

用 Unity MCP 跑；`dotnet format --verify-no-changes --severity warn` 通过；改过的 `.ui.xml` 过 UIXmlLint。

## 9. SKILL / 文档更新（同一 PR，英文）

| 文件 | 改动 |
|---|---|
| `authoring-promptugui-xml/reference/virtualize.md` | 「One vertical column only」改为「一列或网格」；加一节 **Grids**：`columns` + `cellSize`、整行窗口、列数随变体变时锚项保持、隐藏格子留空位、网格 / 单列混用的 LAYOUT；不兼容表更新；加网格配方（§6） |
| `authoring-promptugui-xml/SKILL.md` | `<ScrollList>` 属性表的 `virtualize` 一行（不再排除 `columns`）与 `columns` 一行（指向虚拟网格）；速查表那一行；lint 代码表 `PUI-SCROLL-VIRTUAL-LAYOUT` 的触发条件 |
| `scripting-promptugui-csharp/SKILL.md` | **List / option push**：虚拟模式的契约覆盖网格（`.AddTo(row)`、不要把点击订阅挂在宿主的袋子上、`ScrollToIndex` 对齐行）；Theme switching 一段「long list → virtualize」带上网格 |
| `AGENTS.md` | 路由表里 `virtualize` 一条补「网格」二字（其余不变） |

## 10. 演示同步（同一 PR）

`Samples~/CommonControls` 加第 6 个页签「背包」：1000 格的虚拟网格（横屏 6 列、竖屏 4 列，`cellSize` 各一套），格子是带稀有度描边的
卡片；顶行写「1000 件 · 只建了 N 格」（`ItemCount` / `SlotCount`）、一个「洗牌」钮（带 key 重排）、一个「只看稀有」切换（筛选 + `ScrollToStart`）。
竖屏六个页签的高度从 108 收到 90 才放得下。改完跑 UIXmlLint。宿主工程的接入不在本 PR 里。

## 11. 非目标

- 横向列表 / 按列排的网格（`rows=`）的虚拟化。
- 虚拟网格里拖排（`reorder`）、行里的拖源（`PUI-DRAG-VIRTUAL`）。行里的拖源 2026-12-12 已支持、规则已删：`2026-12-12-virtual-list-drag-design.md`。
- 每格不同高（瀑布流）；隐藏格子时折叠。
- 变体在网格与单列之间切换（实例化时定型）。
- 手柄导航滚入未实现的格子。
- 降低单格的实例化成本（每个节点都走一遍通用属性管线）—— 另案；虚拟化之后它只影响首开那一窗格子。

## 12. 已定的决策（2026-11-30 与作者对齐）

| # | 决策 | 理由 |
|---|---|---|
| GRID-D1 | 不加属性：`virtualize="true"` + `columns ≥ 1` 即虚拟网格；`PUI-SCROLL-VIRTUAL-LAYOUT` 收窄为横向与网格 / 单列混用 | 作者面零新增；今天写了 `virtualize` + `columns` 的文档本来就报 lint error（运行时降级 + 警告），改成真的虚拟化，不会让任何过 lint 的文档变样 |
| GRID-D2 | 几何精确、按整行切窗口、余量一行 | 格子等高，不需要量与估 |
| GRID-D3 | 布局组按项下标绝对定位（`FirstIndex` / `ItemCount`），不用 `Leading` / `Trailing` | 换列数那一帧不错位（§2-E） |
| GRID-D4 | 隐藏的格子留空位（单列是折叠） | 折叠会让窗口内外对不上 |
| GRID-D5 | 网格 / 单列实例化时定型；正列数之间可随变体变 | 横竖屏列数不同是网格最常见的写法；组型切换收益不值（同 VIR-D10） |
| GRID-D6 | bind 前套 `cellSize`，非虚拟网格一并修 | 宿主按像素选资源档位；改的是「bind 时量到的尺寸」，不改布局结果 |
| GRID-D7 | 池的禁用组与 Content 同类 | ReSolve 重放停放的格子走对分支 |
| GRID-D8 | 演示做第 6 个页签 | 列表页放不下第二个列表（同 VIR-P11） |

## 13. 开放问题（留给 plan / 实现）

1. 余量一行够不够：PlayMode 甩动用例实测；不够再改成视口高的一个比例。
2. 同步里那一次 `ForceRebuildLayoutImmediate(Content)` 在网格下能不能省（位置是算出来的，只有 `ScrollIntoView` / 锚点要读实际 rect）：Profiler 看一次。
3. 共用的同步循环要不要拆成「量高的单列」与「等高的网格」两个策略类，还是在 `Sync` 里按形态分支：plan 阶段看代码定。

## 14. 里程碑

一个 PR（分支 `feat/scrolllist-grid-virtualization`），三步提交：

- **M0 基准**：`ScrollListVirtualGridBenchmark` 先量非虚拟网格的三项作对照（虚拟网格那几列此时跑不了，留空）。
- **M1 核心**：`VirtualGridModel` + `WindowedGridLayoutGroup` + `ScrollList` 的网格窗口（形态定型、`Columns` setter、几何接口、对账、bind 前套
  `cellSize`、池的组型、隐藏格子）+ EditMode / PlayMode 测试 + 改期望的既有用例。
- **M2 收尾**：lint 条件与用例、三份 SKILL / `virtualize.md` / `AGENTS.md`、演示第 6 个页签、基准补齐虚拟网格的数字写进实施记录。

## 15. 实施记录（2026-11-30）

提交：`5587c41b` spec + plan；`5aa8823b` M0 基准；`827d2b81` 几何两件（`VirtualGridModel` / `WindowedGridLayoutGroup` / `IVirtualGeometry`）；
`5dccf442` 接进 `ScrollList`；`a6897643` 非虚拟网格 bind 前套 `cellSize`；`dd325521` lint；`2fb03302` SKILL；`96ee2140` 演示；本节。
里程碑没有按三步提交，按任务拆成了上面这些提交。

### 15.1 与上文不同、或上文没写到的

1. **ReSolve 之前先记锚点**（§5.4 补）：虚拟网格在 `OnBeforeApply`（列表自己的属性开始重放之前）记下第一个看得见的格子作为待用锚点，
   下一次同步用它。只在下一个 `LateUpdate` 取锚的话，Canvas 布局一旦先跑，按下标绝对定位的格子已经挪到新网格上，锚点就跟着格子走了，
   不再是用户刚才看着的位置。用例 `A_columns_variant_regrids_the_window_and_keeps_the_anchor_item_in_place` 在切变体之后先
   `Canvas.ForceUpdateCanvases()` 再 tick，钉住这一点。
2. **同步的形状**（开放问题 3）：`Sync` 留着共用的外壳（模板变化、兑现锚点、收尾、重入、异常），窗口计算拆成 `SyncColumnWindow`（原来的多轮量高）
   与 `SyncGridWindow`（一轮）；锚点 / 滚动经 `IVirtualGeometry` 取几何，`VirtualLayoutModel` 只是加上接口，行为不变。滚动没有跨出已实现的行时
   网格同步直接返回，不强制布局。
3. **余量一行够用**（开放问题 1）：PlayMode 甩动用例（每帧 8000 的初速度）每一帧窗口都盖满视口。`ForceRebuildLayoutImmediate(Content)` 留着
   （开放问题 2）：只有一窗格子，成本可以忽略，锚点与 `ScrollIntoView` 读的就是它排出来的 rect。
4. **窗口在起点时少一行**：起点上方没有余量行，首推之后的格子数比滚到中间后少一行。用例按「先滚到中间、窗口长满再比」来断言复用。
5. **非虚拟网格 bind 时的尺寸**比 §5.6 写的还离谱：新格子量到的是自由定位回落出来的 (253, 0)，不是 100×100（用例
   `A_new_cell_is_cellSize_when_its_bind_callback_runs`）。
6. **lint 按名整体合并**：节点上只写 `columns.portrait` 会把 class 里的 `columns` 整个盖掉（运行时的样式合并同样如此），那份文档处处是单列，
   不算混用；用例 `Columns_through_a_class_count_for_the_mixed_shape` 正反各钉一条。
7. **演示**：竖屏页签没有统一收到 90 —— 四字标签竖排约 106 高，会裁字。改成两字的两个页签（聊天 / 背包）各 60、四字的照旧 108，
   4 × 108 + 2 × 60 + 5 × 4 = 572 ≤ 588。`Samples~` 不在任何宿主的编译范围里：runner 临时拷进宿主工程编过一次（查出新数组和候选列表的
   `Crops` 重名，改为复用那份）后删掉。

### 15.2 基准

`ScrollListVirtualGridBenchmark`（`PromptUGUI.Tests.Perf`，按测试全名跑；EditMode，桌面编辑器）：4 列 60×80 的卡片格子（十来个节点、三个 Text），
列表 270×360、带 key。open = 首推 + tick + `Canvas.ForceUpdateCanvases()`（每个 N 重开 Screen，取中位数）；re-push = 同一批项再推一次；
scroll = 往下滚一行 + tick + 更新画布（从顶上起连滚 10 / 30 行）。中位数，单位 ms。

| N | 普通网格：open | re-push | scroll | 格子数 | 虚拟网格：open | re-push | scroll | 格子数 |
|---|---|---|---|---|---|---|---|---|
| 100 | 444.4 | 0.66 | 0.05 | 100 | 80.0 | 0.92 | 1.67 | 4 |
| 1000 | 9172.9 | 25.75 | 0.43 | 1000 | 79.9 | 0.64 | 1.66 | 28 |
| 10000 | — | — | — | — | 82.9 | 2.41 | 1.63 | 28 |

- **打开与推送与 N 无关**：虚拟网格的 open 在三个 N 上都是约 80 ms，即一窗格子（28 张）的实例化；普通网格 N = 1000 要 9.2 s，比项数涨得更快
  （堆越大每次 GC 越贵）。re-push 在 N = 10000 时到 2.4 ms，多出来的是按 key 比对与拷贝的 O(N)。
- **scroll 这一列两种网格不可比**：虚拟网格每滚一行要重绑进窗的 4 格并重建它们的网格；普通网格在这里只是挪位置。普通网格真正的滚动成本在
  渲染时的合批与裁剪，不在 `Canvas.ForceUpdateCanvases()` 里，EditMode 量不到 —— Play 模式下宿主实测的每帧 UI 开销才是可比的数（结论：
  虚拟网格与项数无关，普通网格随项数线性增长）。
- N = 100 的虚拟网格「格子数 4」是滚过了头：100 项只有 25 行，连滚 30 行之后视口在末尾之外，窗口只剩最后一行。

### 15.3 回归

- `PromptUGUI.Tests.EditMode` 全量 6005 条，红 1 条：`ClipRectRenderTests.Every_shader_honours_the_masks_softness`（`<fx>` 那一行在遮罩软边处的裁剪）。
  这条在 `main` 上同样红、报错一字不差，与本分支无关（本分支没碰 shader 与 `FxImage`）。
- `PromptUGUI.Tests.EditorOnly` 全量 482 条、`PromptUGUI.Tests.PlayMode` 全量 363 条全绿。
- `ScrollList*` 的 EditMode（262 条）、lint（73 条）、`ScrollListVirtualPlayTests`（14 条）全绿；`dotnet format --verify-no-changes --severity warn` 通过；
  改过的 `.ui.xml`（演示）过 UIXmlLint。
- 在宿主工程里接上四个卡片网格跑通（只写结论，数字留在宿主那边）。
