# `<ScrollList>` 表格模式 —— 列、点表头排序、冻结列、横向滚动

> 状态：**已实施**（2026-12-09，实施记录见 §15；推送与开 PR 待作者确认）。**已定**（2026-12-09，作者同意 §12 的全部建议；§13-4 `headerHeight` 默认 32 保留，§13-5 排序后回顶先不做开关；分支 `feat/scrolllist-table`；
> 计划见 `docs~/superpowers/plans/2026-12-09-scrolllist-table.md`）。
> 需求来源：宿主工程的一张成员名单 —— 100 多行，每行十来个短字段。要像电子表格那样一行一条、紧凑地排；点列标题排序，再点反过来；
> 表头与最左一列（名字）冻结，其余列左右拖动；最后一列是这一行的操作钮，窄屏上拖到最右边才看得到。
> 相关：
> `2026-09-29-scrolllist-virtualization-design.md`（行虚拟化、key、锚点；表格的行就是虚拟列表的行，本文不改这些）、
> `2026-11-30-scrolllist-grid-virtualization-design.md`（「模式加在 `<ScrollList>` 上、不另开控件」的先例，GRID §2-D）、
> `2026-09-12-scrollbar-part-element-design.md`（`<Scrollbar>` 部件；本文给表格加第二根横向条）、
> `2026-09-10-scrolllist-grid-and-static-children-requirements.md`（静态占位行）、
> `2026-09-17-common-attr-runtime-state-design.md`（运行期独占属性；`sortBy` 照 `<Tab isOn>` 办）、
> `2026-11-16-drag-drop-design.md`（P1：控件子树不能克隆）。

## 1. 问题

想写的是一张「表」：一行一条记录，每列定宽，上面一行表头；点表头按这一列排序；表头不随竖向滚动，最左几列不随横向滚动，其余列可以左右拖；
行数上百到上千，要能虚拟化。

今天写不出来，缺口都在库里：

1. **`<ScrollList>` 只沿一个轴滚。** `direction` 竖 / 横二选一，`PuiScrollRect` 只开一个轴；视口也只裁滚动的那一轴（`ApplyCrossAxisClip`，
   故意让行的阴影从侧边溢出）。
2. **冻结列没有现成的做法。** 宿主拿两个 ScrollRect 嵌套（外竖内横）不行：拖动交给最近的那个处理者，外层收不到，斜着拖也分不开轴；
   每行一个横向 ScrollRect，又没法让上百行和表头同步。
3. **表头没处放。** 表头要在视口外面（不随竖向滚动），又要跟着横向滚动；而非 `overlay` 的滚动条走 `AutoHideAndExpandViewport`，
   uGUI 会把视口强行拉满 ScrollRect 的整块矩形（`ScrollRect.SetLayoutHorizontal`），视口上方留不出一条表头。
4. **列宽要写两遍。** 宿主自己拼「一行 `<HStack>` 表头 + 一个列表」时，表头每格的宽和行模板每格的宽各写一份，转屏的变体再各写一份。
5. **排序每个宿主都要写一遍。** 点表头 → 记住按哪列、升还是降 → 稳定排序 → 重推 → 表头标出这一列和方向 → 回到顶部。

## 2. 否决的方案

**A. 宿主自己拼。** 表头 `<HStack>` + 竖向虚拟列表 + 每行右半截按一个共享偏移平移 + 自己写转发拖动的组件。能做，但每张表都要再写一遍
（§1 的 2、4、5 全落在宿主），拖动转发还要在宿主里挂 MonoBehaviour 截 uGUI 事件。

**B. 新控件 `<Table>`。** 作者面更直白，但视口、遮罩、背景表面、`<Scrollbar>` 部件、静态占位、`itemTemplate` 解析、行虚拟化、key 绑定、池、锚点
全在 `ScrollList` 里：要么复制，要么 `<Table>` 内部再建一个 `ScrollList`、把属性逐个转发（`ScrollList` 是 sealed，ScrollRect 挂在它的根上；
程序化建出来的列表没有自己的节点，ReSolve 重放不到它）。同 VIR §2-D、GRID §2-D 的理由，做成 `<ScrollList>` 的一个模式：写了 `<Column>` 就是表格。

**C. 原生二维 ScrollRect 让整行横移，冻结格每帧反向抵消、垫不透明底。** 只要一个 ScrollRect，两轴的惯性、弹性都是原生的。但滑到冻结列底下的格子
要靠不透明底遮住：玻璃 / 半透明的表面会透出底下的格子，垫实色又破坏玻璃的观感；行底（圆角、描边）也跟着横移，左端滑出视口。

**D. 两个窗格（冻结窗格 + 主窗格），每行拆成两半分别放。** 可滚的格子共用一个遮罩，批次最少。但一行被拆进两棵树：行根上的 `hidden` /
`interactable`（CanvasGroup）/ `alpha` / `<Animation>` / `<Btn>` 的悬停与按下都管不到另一半；虚拟化要成对地实现、回收、停放；行的点击与高亮要两边同步。

**E. 列宽按内容自适应（`hug`）。** 虚拟化之后，没实现的行量不到；只按表头量又没有意义。列宽由作者写（可随变体变），宽裕时按 `grow` 分（§5.1）。

**F. 库只发「点了表头」，排序留给宿主。** 需求方要的是「点了就排」；稳定排序、状态、箭头、回顶每个宿主都一样，放在库里只是一个小类（§5.7）。
数据库不认识，所以取值函数由宿主给（`SortKey`），其余库做。

**G. 横向的拖动、惯性、弹性、滚动条自己写一套。** 可行，一两百行，但要另测一套与竖向不同的手感。改为一个不可见的第二个 ScrollRect 只管横轴：
竖向 ScrollRect 在拖动起手时按方向锁轴，横的那一次拖动原样转交给它（§5.4）—— 惯性、弹性、滚动条联动都是 uGUI 原生的，与竖向一致。

## 3. 方案总览

```
ScrollList 根 (PuiScrollRect：只滚竖轴)
├─ Viewport（上沿让出表头）─ Content (WindowedVerticalLayoutGroup，同今天)
│     └─ row（行模板实例，宽 = 行宽，不横移）
│          ├─ 作者写的装饰（行底、分隔线…，原样）
│          ├─ Strip (RectMask2D，行内 x ∈ [F, 行宽]) ─ Inner (x = 横向偏移) ─ slot[可滚列] ─ 格子
│          └─ slot[冻结列] ─ 格子                                        ← x 固定
├─ Header（视口上方一条，高 headerHeight，左右与行对齐）
│     ├─ Column[冻结列]                                                   ← x 固定
│     └─ HeaderStrip (RectMask2D) ─ HeaderInner (x = 横向偏移) ─ Column[可滚列]
├─ HScroll (PuiScrollRect：只滚横轴；不可见，没有 Graphic) ─ HContent（宽 = 可滚列总宽）
├─ Scrollbar（竖，表头以下）    Scrollbar axis="horizontal"（横，冻结区右沿起）
└─ Pool
```

- **行不横移，只有每行的 `Inner` 横移。** 横向偏移只有一个数（`HContent` 的位置），每次变化写给表头与已实现的每一行（O(可见行数)）；
  行底、冻结格、`Strip` 本身都不动。
- **格子进槽。** 行模板根节点的直接子节点里，`id` 等于某一列 `cell` 的，就是这一列的格子；行建好之后库把它挪进这一列的 slot
  （只有 RectTransform 的节点，按列宽摆、竖向撑满行高）。格子自己写的 `anchor` / `margin` / 尺寸从此相对 slot 生效 —— 格子在列里怎么对齐由作者写。
- **冻结列 = 前 N 列**（`frozenColumns="N"`），位置固定；其余列在每行的 `Strip` 里，被它裁在冻结区右边，所以玻璃 / 半透明的表面也不透底。
- **表头在视口外面。** `<Column>` 是表头的一格（部件元素，同 `<Scrollbar>`），按列宽排在 `Header` 里：冻结列固定，其余的在 `HeaderStrip` 里跟着横移。
- **两个轴，两个 ScrollRect。** 竖轴是今天的 `PuiScrollRect`（虚拟化照旧挂在它的 `LateUpdate` 之后）；横轴是一个不可见的第二个 `PuiScrollRect`。
  拖动起手时按方向锁轴，横的那一次转交给横向的 ScrollRect。
- **排序在库里。** 宿主按列给取值函数（`SortKey`）；点表头，库按这一列稳定排序、重推（带 key 时行跟着项走）、回到顶部，表头标出这一列与方向。
- **成本。** 每个行实例多出「格子数 + 2」个 RectTransform 与一个 `RectMask2D`（只在实例化时建一次）；横向滚动的每一帧写「可见行数 + 1」个
  `anchoredPosition`；竖向滚动、推送、虚拟化与今天相同。

## 4. 作者面

### 4.1 XML

`<ScrollList>` 下写了 `<Column>` 就是表格模式（实例化时定型，同 `virtualize`）。

```xml
<Template name="MemberRow">
  <Param name="name"/> <Param name="level"/> <Param name="score"/> <Param name="recent"/> <Param name="region"/>
  <!-- 行根不能是布局组（VStack / HStack / Grid）。整行可点就用 Btn -->
  <Btn class="table-row" width="stretch" height="18">
    <Frame class="row-rule" anchor="bottom-stretch" height="1"/>   <!-- 装饰：不是任何一列的格子，原样留在行上 -->
    <Text id="name"   anchor="stretch" margin="0,4" wrap="false" overflow="ellipsis">{{name}}</Text>
    <Text id="level"  anchor="stretch" margin="0,4" align="right">{{level}}</Text>
    <Text id="score"  anchor="stretch" margin="0,4" align="right">{{score}}</Text>
    <Text id="recent" anchor="stretch" margin="0,4" align="right">{{recent}}</Text>
    <Text id="region" anchor="stretch" margin="0,4" wrap="false" overflow="ellipsis">{{region}}</Text>
    <HStack id="actions" anchor="stretch" margin="0,2" spacing="2" childAlign="middle-right">
      <Btn id="promote" width="40" height="14">Promote</Btn>
      <Btn id="remove"  width="40" height="14">Remove</Btn>
    </HStack>
  </Btn>
</Template>

<ScrollList id="members" anchor="stretch" itemTemplate="MemberRow" virtualize="true"
            headerHeight="18" frozenColumns="0" frozenColumns.portrait="1" sortBy="level">
  <Column cell="name"    width="88" grow="1" sort="asc">Name</Column>
  <Column cell="level"   width="40" sort="desc" align="right">Level</Column>
  <Column cell="score"   width="52" sort="desc" align="right">Score</Column>
  <Column cell="recent"  width="52" sort="desc" align="right">7 days</Column>
  <Column cell="region"  width="64">Region</Column>
  <Column cell="actions" width="88"/>
  <Scrollbar overlay="true"/>
  <Scrollbar axis="horizontal" overlay="true"/>
  <MemberRow name="Placeholder" level="12" score="3,200" recent="140" region="North"/>   <!-- 预览占位，首次 BindItems 销毁 -->
</ScrollList>
```

**`<ScrollList>` 在表格模式下的新属性**

| 属性 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `headerHeight` | number | `32`（§13-4） | 表头那一条的高；视口、竖向滚动条从它下面开始。`0` = 不显示表头（列只管排布，排序走 C#） |
| `frozenColumns` | int ≥ 0 | `0` | 前几列冻结（不随横向滚动）。可随变体变（窄屏冻结、宽屏全放得下就不冻结） |
| `sortBy` | 某一列的 `cell` | 无 | 初始按哪一列排，方向取那一列的 `sort`。**运行期独占**：用户点过表头、或 C# 调过 `SortBy` / `ClearSort` 之后，ReSolve 不再重放（同 `<Tab isOn>`） |

照旧可用：`virtualize`、`itemTemplate`、`spacing`（行距）、`padding`（照旧作用在行上；表头左右让出同样的两段，§5.2）、`mask` / `frame` / 背景表面、
`stickToEnd`、`reuseItems`。不能同时用：`columns`（网格）、`direction="horizontal"`、`reorder`、`height="hug"`（§4.3）。

**`<Column>`**（只能写在 `<ScrollList>` 下；表头的一格，也是这一列的声明）

| 属性 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `cell` | string | 必写 | 这一列的格子：行模板根节点下 `id` 等于它的直接子节点。也是这一列排序键的名字（§4.2） |
| `width` | number | 必写 | 列宽（dp），只收数字；可随变体变 |
| `grow` | number ≥ 0 | `0` | 行比所有列宽之和还宽时，多出来的宽按 `grow` 的比例分给各列（同 CSS `flex-grow`）。不收缩：不够宽就横向滚动 |
| `sort` | `none` / `asc` / `desc` | `none` | 能不能按这一列排、第一次点的方向。点正在排的这一列 = 反过来 |
| `align` | `left` / `center` / `right` | `left` | 表头文字的对齐 |
| 文字内容 / 子节点 | | | 表头格子里的东西：纯文字同 `<Btn>`（`<Column>Name</Column>` = `text="Name"`，配 `font` / `fontSize` / `textColor`）；也可以写子节点（图标 + 文字） |
| 外观 | | | 与 `<Tab>` 同一组：`color` / `sprite` / 程序化表面、`hoverColor` / `pressedColor` / `selectedColor` / `disabledColor`、`*Modulate`、`selectedSprite`；**selected = 这一列是当前的排序列**（§5.10） |
| `hidden` | bool | `false` | 通用属性（运行期独占）：藏起的列不占宽，各行这一列的格子一起藏 |
| `interactable` | bool | `true` | 通用属性：`false` 时点了不排序 |

`<Column>` 的几何由列表决定：写 `anchor` / `margin` / `size` / `height` 报 `PUI-TABLE-COLUMN-LAYOUT`（同 `<Scrollbar>` 的做法）。

**行模板**（`itemTemplate`，以及静态占位行）

- 根节点不能是布局组（`VStack` / `HStack` / `Grid`）：格子要从根节点下挪进 slot，挪动前后都得是自由定位的子节点（`PUI-TABLE-ROW-LAYOUT`）。
- 每一列的 `cell` 都要有对应的直接子节点（`PUI-TABLE-CELL`）。没被任何一列认领的直接子节点是**装饰**：留在行根上、相对整行定位
  （行底、分隔线、选中高亮），不随横向滚动。
- 格子写的几何（`anchor` / `margin` / `width` / `height`）从此相对它的 slot（列宽 × 行高）。常见写法：`anchor="stretch" margin="0,4"` 撑满、左右各留 4。

**`<Scrollbar axis="horizontal">`**：表格的第二根条，管横向滚动。`axis` 是 `<Scrollbar>` 的新属性（`vertical` / `horizontal`，缺省 = 宿主的主轴）。
只有表格模式的列表认领两根（一竖一横）；没写横向那根时列表自己建一根默认的（同竖向「宿主总有一根条」）。`overlay` / `thickness` / `spacing` /
`padding` / `handle*` 都照旧。

### 4.2 C#

```csharp
public enum SortDirection { Ascending, Descending }

public readonly struct ListSort
{
    public string Cell { get; }                 // null = 没有排序（宿主推来的原顺序）
    public SortDirection Direction { get; }
    public bool IsSorted => Cell != null;
}

// ScrollList —— 排序。表格模式下由表头驱动；普通列表也能用（宿主自己的钮调 SortBy）
public void SortKey<T, TValue>(string cell, Func<T, TValue> value, IComparer<TValue> comparer = null);
public void SortBy(string cell, SortDirection direction);
public void SortBy(string cell);               // 等同点这一列的表头：不是当前列 → 按它的 sort 方向；是 → 反过来
public void ClearSort();                       // 回到宿主推来的顺序
public ListSort Sort { get; }
public Observable<ListSort> OnSortChanged { get; }   // 订阅时回放当前值，之后只在变化时发（去重）

// ScrollList —— 表格
public IReadOnlyList<Column> TableColumns { get; }  // 声明顺序；非表格模式为空（实施时改名：Columns 已是网格的列数，§15）

// Column（表头的一格）
public string Cell { get; }
public Observable<Unit> OnClick { get; }       // 每次点都发（能不能排序都发）；排序本身不用订它
public Observable<InteractState> OnState { get; }
```

- `SortKey` 的 `T` 要与 `BindItems` 的 `T` 相同，不同就在推送时抛 `InvalidOperationException`（报出两个类型名）。同一个 `cell` 再注册一次 = 替换。
- `SortBy` 可以早于 `SortKey`（XML 的 `sortBy` 就是这样）：这一列还没有取值函数时，状态照记、表头照样标出、显示原顺序、警告一次；
  取值函数注册进来就立即按它重排。
- 排序变了（点表头、`SortBy`、`ClearSort`）都会 `ScrollToStart()`（竖向；横向不动）。

现有成员在表格模式下：

| 成员 | 表格模式下 |
|---|---|
| `BindItems`（带 / 不带 key） | 同今天；推来的列表先按当前排序稳定排序再绑（§5.7）。带 key 时换排序只是行跟着项走 |
| `ItemCount` / `ScrollToIndex(i)` | 下标是**排序后**、显示出来的顺序 |
| `ScrollToStart` / `ScrollToEnd` / `ScrollIntoView` / `IsAtEnd` / `OnAtEndChanged` / `stickToEnd` | 只管竖轴，同今天 |
| `SlotCount` | 已实现的行数 |

### 4.3 lint

规则写在新文件 `Core/Lint/TableRules.cs`，CLI（`IRWalker`）报 error；运行时由列表自己 `WarnOnce`（同 VIR-P1）。

| 代码 | 条件 |
|---|---|
| `PUI-TABLE-OUTSIDE` | `<Column>` 不在 `<ScrollList>` 下 |
| `PUI-TABLE-MODE` | 表格模式的列表同时写了 `columns ≥ 1`、`direction="horizontal"`、`reorder` 或 `height="hug"`（基础值或任一变体） |
| `PUI-TABLE-TEMPLATE` | 表格模式没写 `itemTemplate` |
| `PUI-TABLE-COLUMN` | `<Column>` 缺 `cell` 或 `width`；两列 `cell` 重名；`width` 不是数字（`stretch` / `hug` / `clamp(…)`）；`grow` 为负；`sort` / `align` 取值不对 |
| `PUI-TABLE-COLUMN-LAYOUT` | `<Column>` 写了 `anchor` / `margin` / `size` / `height` |
| `PUI-TABLE-ROW-LAYOUT` | 行模板（`itemTemplate` 的根，展开遍才看得到）是布局组 |
| `PUI-TABLE-CELL` | 某一列的 `cell` 在行模板根节点的直接子节点里找不到（展开遍） |
| `PUI-TABLE-FROZEN` | `frozenColumns` 不是 ≥ 0 的整数，或大于列数 |
| `PUI-TABLE-SORTBY` | `sortBy` 不是任何一列的 `cell`，或那一列 `sort="none"` |
| `PUI-SCROLLBAR-AXIS` | `axis` 取值不对；`axis="horizontal"` 写在非表格模式的宿主下；同一个轴写了两根 |

## 5. 语义细节

### 5.1 列的几何 `TableLayoutModel`（纯数学）

- 输入：各列的声明宽 `w`、`grow`、藏没藏；`frozenColumns` = N；可用宽 `A`（行宽 = 视口宽减去列表左右 padding，同今天的行）。
- 藏起的列宽 0、不参与分配；冻结与否仍按声明顺序数（前 N 列里有藏起的，冻结的还是前 N 列）。
- 基础总宽 `B = Σw`。`A > B` 时，多出的 `A − B` 按 `grow` 的比例分给 `grow > 0` 的列（冻结、可滚的都能分）；没有一列写 `grow` 就留在右边空着。不收缩。
- 冻结区宽 `F = Σ(前 N 列)`；可滚区内容宽 `S = Σ(其余列)`。冻结列在行里的 x 从 0 起依次排；可滚列在 `Inner` 里的 x 从 0 起依次排。
- 横向可滚范围 `max(0, S − (A − F))`。`F ≥ A`（冻结列比行还宽）：可滚区宽 0，运行时警告一次（`PUI-TABLE-FROZEN`）。
- 同一组输出给表头与每一行用，两边不会算出两个数（同 GRID §5.1 的「位置公式共用」）。

### 5.2 表头

- `<Column>` 是部件元素（同 `<Scrollbar>` / `<Suggestions>`）：`ScreenInstantiator` 把它建在列表的 `Header` 下，列表随即认领（`AdoptColumn`），
  声明顺序就是列序。`<Column>` 可以来自模板调用（模板展开之后就是 `<Column>`）。
- 冻结列的 `<Column>` 直接放在 `Header` 下，其余的放进 `HeaderStrip` → `HeaderInner`。`frozenColumns` 随变体变时列表把它们挪到对应的一边
  （它们的几何本来就由列表写，挪动不改作者看到的任何东西）。
- `Header` 在列表根节点下、视口上方，高 `headerHeight`；左右让出与行相同的 padding，竖条不是 `overlay` 且显示着时右边再让出那一条（§5.6）——
  表头的列与行的列因此总是对齐的。每个 `<Column>` 的 x 与宽取 §5.1，竖向撑满表头。
- 表头没有整条的背景：要一条通栏的表头底，就给每个 `<Column>` 写同样的底（列与列之间没有间距）。竖条让出来的右上角是列表自己的表面。

### 5.3 行的改造（格子进槽）

- **时机**：每个行实例只改造一次（行根上挂一个标记组件），在它进 Content 之后、第一次 `bind` 之前：工厂建出的行在工厂返回之后；静态占位行在列表的
  `OnAfterApply`（DFS 后序，子树已建好）。从池里取回的、被别的项接手的行已经改造过，不再动。
- **做法**：在行根的 `ChildHostTransform`（有 `pressedOffset` 时是承载层，所以按下偏移照样带着整行内容走）下建 `Strip`（RectMask2D）→ `Inner`，
  以及每列一个 slot；按 `cell` 在行的 id 作用域里找到行根的直接子节点，`SetParent(slot, worldPositionStays: false)`。格子的锚点与偏移本来就相对父节点，
  所以挪进去之后相对 slot 的几何就是作者写的那份；之后的 ReSolve 也走「父节点不是布局组」那一支，与挪动之前一致。
- **兄弟序**：作者的装饰保持原位（在前面，画在下面）；`Strip` 与冻结列的 slot 排在它们后面。
- 某一行找不到某一列的格子（`if=` 拿掉了等）：这一列的 slot 空着，警告一次。
- 行模板换了（`itemTemplate` 随变体变）：旧行照今天的规则销毁，新行照上面改造。

### 5.4 横向滚动

- **横向 ScrollRect**：列表根下一个不可见的节点 `HScroll`（只有 RectTransform 与 `PuiScrollRect`，没有 Graphic，不挡射线），`horizontal = true`、
  `vertical = false`；它的视口就是它自己，摆在可滚区（列表坐标里与各行的 `Strip` 同一段 x，竖向与 Viewport 相同），内容是一个空的 `HContent`（宽 `S`）。
  惯性、弹性、减速度与竖向的 ScrollRect 相同。
- **横向偏移 = `HContent.anchoredPosition.x`**。它的 `onValueChanged`（在它自己的 `LateUpdate` 里，渲染之前）把偏移写给 `HeaderInner` 和每个已实现行的
  `Inner`；竖向同步新实现的、从池里取出的行在交给 `bind` 之前写一次当前偏移。所以任何一帧里，表头和所有行都是同一个偏移。
- **锁轴**：竖向的 `PuiScrollRect` 在表格模式下重写 `OnBeginDrag`：按「当前位置 − 按下位置」的主方向定这一次拖动的轴（没有横向范围时一律竖，
  没有竖向范围时一律横）。定为横：这一次的 `OnBeginDrag` / `OnDrag` / `OnEndDrag` 原样转给 `HScroll`，自己不处理（`IsDragging` 保持 false，
  虚拟化不当它是竖向拖动）；定为竖：照今天，横向不动。松手之前不换轴（同电子表格在触屏上的手感）。`OnInitializePotentialDrag`（按下就停住惯性）两边都转。
- 从表头、冻结列、行里的钮上开始拖都一样：它们都在列表根下面，拖动冒泡到竖向的 `PuiScrollRect`（`<Btn>` / `<Column>` 不处理拖动；
  拖过门槛后 uGUI 取消这次点击）。
- **滚轮 / 触控板**：表格模式下的 `OnScroll`：`|delta.x| > |delta.y|`（触控板横扫、倾斜滚轮）或按住 Shift（`delta.y` 当横向）时转给 `HScroll`，
  否则照今天竖滚。Shift 的读法同库里现有的键盘读法（`ENABLE_INPUT_SYSTEM` 走 Input System，否则旧 Input）。
- **列宽 / 行宽变了**：`HContent` 宽跟着 `S` 改；偏移超出新范围时夹回（不弹）。

### 5.5 裁剪与点击

- 可滚的格子在每行的 `Strip` 里，`Strip` 是 `RectMask2D`，矩形是行内 x ∈ [F, 行宽]：滑到冻结列底下的部分不画，也点不到
  （`RectMask2D` 同时是射线过滤器）。表头的 `HeaderStrip` 同理。冻结的格子与作者的装饰不在 `Strip` 里，不受它影响。
- 竖向照旧由 Viewport 裁（遮罩三态、圆角都不变）。
- 整行可点（行根是 `<Btn>`）、格子里的钮压在上面照常点 —— 与今天的行一样，表格不加任何点击逻辑。
- **批次**：每行一个 `RectMask2D`，各行可滚格子的裁剪矩形不同，合批会按行断开，可见 20 行大约多 20 来个批次。基准里量（§8），够不够用见 §13-1。

### 5.6 滚动条与视口让位

- 表格模式下两个 ScrollRect 的条一律用 `AutoHide`：视口上沿要让出表头，不能交给 `AutoHideAndExpandViewport` 去把视口拉满（§1-3）。
  非 `overlay` 的条要的「让位」由列表自己做；`overlay` 的条照旧压在内容上，不让位：
  - 竖条显示时：Viewport 与 `Header` 的右边让出 `thickness + spacing`；
  - 横条显示时：Viewport 的下边让出 `thickness + spacing`；
  - 条的显隐由 ScrollRect 在 `LateUpdate` 里切，列表在同一个钩子里看到变化就重摆并立即排版（今天 `PuiScrollRect.LateUpdate` 处理展开式条显隐的同一个位置）。
- 条自己的摆放：`IScrollbarHost` 加一个查询，宿主给出条沿轴两端的缩进 —— 竖条从表头下沿到 Viewport 下沿；横条从冻结区右沿到 Viewport 右沿。
- 只写了一根 `<Scrollbar>`（没写 `axis`）= 竖条，横条用默认的；两根都没写 = 两根都是默认的。

### 5.7 排序

- **取值**：宿主按 `cell` 注册 `SortKey<T, TValue>(cell, value, comparer)`；比较用 `comparer ?? Comparer<TValue>.Default`（字符串即按当前文化）。
- **稳定**：只按这一列比，相等的项保持宿主推来的先后（两个方向都是）。宿主推来的顺序因此就是「默认顺序」，也是每一列的次序键：
  例如宿主按「等级降序、同级积分降序」推来，点「等级」排降序就正好回到这个顺序。
- **点表头**：`sort="none"` 或 `interactable="false"` 的列不排序（`OnClick` 照发）；不是当前列 → 按它的 `sort` 方向排；是当前列 → 反过来。
  没有「第三下回到原顺序」：回原顺序靠 C# `ClearSort()`，或者让宿主的默认顺序正好是某一列的排序（上例）。
- **排序变了**：按新顺序重推上一次的数据（库留着宿主推来的原顺序），然后 `ScrollToStart()`。带 key 时这只是行跟着项走：已实现的行不重建、只重绑。
- **宿主再推**：每次推送都先按当前排序排好再绑；正在看的那一项按锚点规则留在原处（VIR §5.4），与今天的列表一样。
- **成本**：每次推送多一次 O(N log N)（排下标数组；上千项在亚毫秒级）。
- **初始**：`sortBy`（XML）或 `SortBy`（C#）；都没有 = 宿主的原顺序，表头不标任何列。

### 5.8 与现有机制的关系

- **虚拟化**：表格的行就是虚拟列表的行 —— 窗口、量高、key、池、锚点、粘边、未激活、首帧、重入、bind 异常全部照旧；表格只在行实例化时改造一次（§5.3），
  在行进窗口时写一次横向偏移（§5.4）。不开 `virtualize` 的表格也能用（每一行都实现）。
- **静态占位行**：首次推送之前照常显示，并且已按列排好（UI Preview 里看得到整张表、表头与冻结列）；首次推送照旧销毁。
- **ReSolve / 变体**：列宽、`grow`、`hidden`、`frozenColumns`、`headerHeight`、列表的左右 padding 变了 → 置 pending，下一个 `LateUpdate` 重算 §5.1，
  重摆表头、每个已实现与停放中的行的 slot 与 `Strip`、`HContent` 的宽，夹取偏移。格子自己的属性照今天重放（相对 slot）。`sortBy` 是运行期独占（§4.1）。
- **`<Show>` / `<Animation>` / `<Popover>` / 拖放挂钩**：在格子里照常工作 —— 格子仍在行的子树里，向上找行（`ScrollListContentMarker`）不受影响。

### 5.9 bind 契约（同 VIR §5.12、GRID §5.8，表格补两条）

1. 在 bind 里照旧按 id 取格子（`row.Get<Text>("score")`）—— 格子挪进了 slot，id 作用域不变。
2. 别在 bind 里改格子的父节点、别删格子；某一行的某一格要空着，就藏格子本身（`Hidden = true`，slot 留着）。

### 5.10 `<Column>` 的状态与默认箭头

- 状态与 `<Tab>` 相同：`Normal` / `Hover` / `Pressed` / `Disabled`，加上 `Selected` = 这一列是当前的排序列；`selectedColor` / `selectedModulate` /
  `selectedSprite` / `<Show on="state-selected">` 都按这个意思生效。
- 方向是另一组持续状态：`<Show on="sort-asc">` / `<Show on="sort-desc">` / `<Show on="sort-none">`，三者互斥（同 `checked` / `unchecked` 的写法）。
- **默认箭头**：格子右端一个小三角（与 `<Dropdown>` 的箭头同一张图），升序朝上、降序朝下，不是排序列时藏起；文字区始终让出箭头的宽（换排序时字不挪）。
  `<Column>` 下写了任何 `<Show on="sort-*">` 就不建默认箭头（同「没写 `disabled*` 才用默认置灰」）。`sort="none"` 的列没有箭头、不让宽。
- 音效：`<Column>` 的动作同 `<Btn>`：`click` / `deny`（默认键 `column.click` / `column.deny`），规则同 `<Btn>`（只认用户操作）。

## 6. 配方（写进 SKILL）

```csharp
var members = screen.Get<ScrollList>("members");
members.SortKey<Member, int>("level", m => m.Level);
members.SortKey<Member, long>("score", m => m.Score);
members.SortKey<Member, long>("recent", m => m.Recent);
members.SortKey<Member, string>("name", m => m.Name, StringComparer.CurrentCulture);

members.BindItems(roster.Members,            // 宿主推来的顺序 = 默认顺序（例：等级降序、同级积分降序）
    (IControl row, Member m) =>
    {
        row.Get<Text>("name").TextValue = m.Name;
        row.Get<Text>("level").TextValue = m.Level.ToString();
        row.Get<Text>("score").TextValue = FormatScore(m.Score);
        row.Get<Btn>("promote").Hidden = !canManage;                    // 每一行都写满：行会被回收给别的项
        row.Get<Btn>("promote").OnClick.Subscribe(_ => Promote(m.Id)).AddTo(row);
        ((Btn)row).OnClick.Subscribe(_ => OpenDetails(m.Id)).AddTo(row);  // 整行点开详情；行里的钮压在上面照常点
    },
    key: m => m.Id).AddTo(screen);

members.OnSortChanged.Subscribe(SaveSortChoice).AddTo(screen);   // 想记住用户选的排序就订它
```

- 排序不用宿主写：点表头就排。宿主只决定「默认顺序」（推来的顺序）和各列的取值。
- 窄屏冻结、宽屏不冻结写在 XML 变体里（`frozenColumns="0" frozenColumns.portrait="1"`）；宽屏多出来的宽给 `grow` 的列。

## 7. 实现地图

| 文件 | 改动 |
|---|---|
| `Runtime/Controls/Column.cs`（新） | 表头的一格：文字 / 子节点内容、`align`、默认箭头、状态（Tab 的一套，selected = 排序列）、`sort-*` 的 `<Show>` 源、点击与 sfx；几何由宿主写 |
| `Runtime/Controls/Internal/ScrollListTable.cs`（新） | 表格的驱动：认领列、表头、行的改造、横向 ScrollRect 与偏移下发、视口与条的让位、ReSolve 后重排 |
| `Runtime/Controls/Internal/TableLayoutModel.cs`（新，纯数学） | §5.1 |
| `Runtime/Controls/Internal/ListSorter.cs`（新） | §5.7：取值函数表、稳定排序（排下标）、状态与 `OnSortChanged` |
| `Runtime/Controls/ScrollList.cs` | 接入点：实例化时定型（`PreConfigureContent` 多收一个「子节点里有没有 `<Column>`」）、`AdoptColumn`、工厂与静态行的改造钩子、推送前排序、`SortKey` / `SortBy` / `ClearSort` / `Sort` / `OnSortChanged` / `Columns`、`sortBy` 运行期独占、表格模式下条的策略与 `IScrollbarHost` 的缩进、`Dispose` |
| `Runtime/Controls/Internal/ItemBinding.cs` | 留一份宿主推来的原顺序，换排序时重推 |
| `Runtime/Controls/Internal/PuiScrollRect.cs` | 表格模式下的锁轴与转交（`OnBeginDrag` / `OnDrag` / `OnEndDrag` / `OnInitializePotentialDrag`）、`OnScroll` 分流 |
| `Runtime/Controls/Scrollbar.cs`、`Internal/IScrollbarHost.cs` | `axis` 属性；宿主给沿轴两端的缩进；表格模式的宿主认领两根 |
| `Runtime/Application/ScreenInstantiator.cs` | `<Column>` 部件元素的去处（同 `<Scrollbar>`）；`PreConfigureContent` 多传表格模式 |
| `Runtime/Application/BuiltinPrimitives.cs` | 注册 `Column`（`defaultTextAttr = "text"`）；`ScrollList` 的运行期独占属性 `sortBy` |
| `Runtime/Controls/Show.cs`（`<Show>` 源的解析处） | `sort-asc` / `sort-desc` / `sort-none`，源是最近的 `<Column>` |
| `Runtime/Core/Lint/TableRules.cs`（新）、`BuiltinTags.cs`、`ScrollbarRules.cs`、`StateTriggerRules.cs`、`SfxRules.cs`、`FontFloorRules.cs`、`GradientStopRules.cs`、`IRWalker.cs` | §4.3；`on=` 的新值；`column` 的 sfx 动作；`<Column>` 进字号下限表与 `textColor` 渐变表 |
| `Editor/I18n/XmlStringScanner.cs` | `TextHostingTags` 加 `Column`（表头文字进 `.po`） |
| `Editor/XsdGenerator.cs` | 注册表反射，`<Column>` 自动带上；核对它出现在 `<ScrollList>` 子节点里 |

## 8. 测试（Red 先行）

**EditMode `Tests/EditMode/Controls/TableLayoutModelTests.cs`**（纯数学）：`F` / `S` / 各列 x 与宽；`grow` 的分配（按比例、只有一列、全为 0 时留空）；
藏起的列；`frozenColumns` 为 0 / 全部 / 大于列数；`F ≥ A`；可滚范围。

**EditMode `Tests/EditMode/Controls/ListSorterTests.cs`**：升 / 降；相等项保持原顺序（两个方向）；自定义 comparer；同一个 `cell` 重注册；
没注册的列警告一次、原顺序；`SortKey` 晚于 `SortBy` 时立即重排；`ClearSort`；`OnSortChanged` 回放与去重；`T` 不符抛 `InvalidOperationException`。

**EditMode `Tests/EditMode/Controls/ScrollListTableTests.cs`**：

1. 结构：`Header` 在 Viewport 上方、高 `headerHeight`；冻结列在 `Header` 下，其余在 `HeaderStrip/HeaderInner` 下；Viewport 上沿让出表头；`headerHeight="0"` 没有表头。
2. 行的改造：每个格子在它那一列的 slot 里，slot 的 x / 宽 = 模型；装饰留在行根；每行一个 `Strip`（RectMask2D）；格子相对 slot 的几何 = 作者写的；
   静态占位行同样改造；从池里取回的行不重复改造；有 `pressedOffset` 的行根，slot 建在承载层下。
3. 横向：写偏移 → 表头与所有已实现行的 `Inner` 同一偏移；竖滚出新行 → 新行带当前偏移；列宽 / 行宽变了 → 偏移夹回范围。
4. 锁轴（合成 `PointerEventData`）：横向起手的拖动只动横向、竖向起手的只动竖向；没有横向范围时一律竖；`OnScroll` 的 `delta.x` 与 Shift 走横向。
5. 裁剪与点击：滑到冻结列底下的格子射线打不到；冻结格照常可点；行根 `<Btn>` 与格子里的钮各自响应。
6. 排序：点可排序的表头 → 顺序、`Sort`、`OnSortChanged`、表头 selected 与箭头方向；再点 → 反向；点 `sort="none"` 的 → 不变、`OnClick` 照发；
   带 key 时行实例跟着项走（没有新实例化）；排完回到顶部；`sortBy` 初始生效；点过之后 ReSolve 不把排序打回 `sortBy`。
7. 变体：`width` / `frozenColumns` / `headerHeight` / `hidden` 随变体变 → 表头、已实现与停放中的行都重排；格子的属性重放后仍相对 slot。
8. 条：非 `overlay` 的竖条 / 横条显示时 Viewport 让位、表头右边同步让位；`overlay` 的不让位；条两端的缩进（竖条从表头下沿起、横条从冻结区右沿起）；
   只写一根 / 一根都不写时的默认条。
9. 虚拟化回归：1000 行的表格滚到中间 → 窗口正确，行数不超过今天的上限；带 key 推送（含换排序）时锚项不跳。
10. `<Column>`：`selectedColor` 在排序列上生效；写了 `<Show on="sort-asc">` 时不建默认箭头；`sort="none"` 没有箭头；文字内容进 `.po`（提取器用例）。

**改期望的既有用例**：无（表格是新模式；只有一根 `<Scrollbar>` 的既有用例照旧通过）。

**Lint `Tests/EditMode/Lint/TableRulesTests.cs`**：§4.3 每条正反各一，含经 `class=` / 变体带入的，以及展开遍才看得到的（行模板的根、`cell` 对不上）。

**PlayMode `Tests/PlayMode/Controls/ScrollListTablePlayTests.cs`**：横向甩出去有惯性、到头回弹；竖向甩动时每一帧新进窗口的行与表头同一偏移（没有错位帧）；
斜着拖只动起手方向的轴。

**性能基准**（`Tests/PlayMode/Perf/ScrollListTableBenchmark.cs`，PlayMode，同 `ScreenOpenBenchmark` 按全名跑）：8 列、1000 行、冻结 1 列，
量首推、重推、点表头排序、横向滚动一帧、竖向滚动一行，以及可见 20 行时的批次数；同样数据的普通虚拟列表（一行一个 `<HStack>`）作对照。数字写进实施记录。

用 Unity MCP 跑；`dotnet format --verify-no-changes --severity warn` 通过；改过的 `.ui.xml` 过 UIXmlLint。

## 9. SKILL / 文档更新（同一 PR，英文）

| 文件 | 改动 |
|---|---|
| `authoring-promptugui-xml/reference/controls-table.md`（新） | 表格模式全文：`<Column>` 属性、行模板规则（根不是布局组、格子按 `cell` 认领、装饰）、冻结、`grow`、表头、横向滚动与锁轴、排序（`sort` / `sortBy`、稳定、回顶）、状态与默认箭头、`PUI-TABLE-*`、配方 |
| `authoring-promptugui-xml/SKILL.md` | 内置标签目录加 `<Column>` 一行与指向 reference 的桩；`<ScrollList>` 属性表加 `headerHeight` / `frozenColumns` / `sortBy`；lint 代码表 |
| `authoring-promptugui-xml/reference/controls-scrollbar.md` | `axis`；表格模式下的两根条、宿主给的缩进、表格模式不走展开式（列表自己让位） |
| `authoring-promptugui-xml/reference/states.md`、`animations.md` | `<Column>` 的状态（selected = 排序列）；`on=` 加 `sort-asc` / `sort-desc` / `sort-none` |
| `authoring-promptugui-xml/reference/virtualize.md` | 表格的行就是虚拟列表的行；bind 契约补 §5.9 |
| `authoring-promptugui-xml/reference/sfx.md` | 动作表加 `<Column>`：`click` / `deny` |
| `scripting-promptugui-csharp/SKILL.md` | 新小节 **Tables**：`SortKey` / `SortBy` / `ClearSort` / `Sort` / `OnSortChanged` / `Columns` / `Column`；**List / option push** 补「表格模式下下标是排序后的」；速查表 |
| `AGENTS.md` | 路由表加一条：`<ScrollList>` 表格模式 / `<Column>` → `reference/controls-table.md` |

## 10. 演示同步（同一 PR）

`Samples~/CommonControls` 加一页「表格」：500 行的名单（名字 / 等级 / 积分 / 近 7 天 / 地区 / 两颗操作钮），竖屏冻结第一列、横屏不冻结（变体），
四列可排序；顶行写「500 行 · 只建了 N 行」与当前排序。页签放不下时照 GRID §15.1 第 7 条的办法调页签宽（plan 阶段量）。改完跑 UIXmlLint。
宿主工程的接入不在本 PR 里。

## 11. 非目标

- 拖动改列宽、拖动换列序；列宽按内容自适应（§2-E）。
- 多列排序；筛选（宿主过滤数据）。
- 冻结右侧的列；冻结表头以外的行（合计行）。
- 横向虚拟化（列多到需要虚拟化）。
- 斑马纹、行选中态：宿主在行模板与 bind 里做（以后要做可以加 `<Show on="row-odd">`）。
- 表格里拖动排序（`reorder`）；表格的 `height="hug"`。
- 横向的 `ScrollToColumn` / `ScrollIntoView`；手柄 / 键盘在格子之间导航。
- 右到左排版。

## 12. 已定的决策（2026-12-09 与作者对齐）

| # | 决策 | 理由 |
|---|---|---|
| TBL-D1 | 做成 `<ScrollList>` 的模式（写了 `<Column>` 就是表格），不另开 `<Table>` | 视口、表面、条、占位、虚拟化、key 全部复用（§2-B，同 VIR §2-D、GRID §2-D） |
| TBL-D2 | 列与格子按 `cell` = 行根直接子节点的 `id` 对应；没被认领的子节点是装饰 | 显式、不靠顺序；装饰（行底、分隔线）不用另外标记 |
| TBL-D3 | 格子挪进库建的 slot，作者写的几何从此相对 slot | 格子在列里怎么对齐由作者写；ReSolve 走的分支挪动前后一致 |
| TBL-D4 | 每行一个 `Strip`（RectMask2D）裁可滚的格子；行与冻结格不动 | 玻璃 / 半透明的表面不透底（否 C）；一行的语义不拆开（否 D） |
| TBL-D5 | 横轴用一个不可见的第二个 ScrollRect；竖向 ScrollRect 起手按方向锁轴、转交 | 惯性、弹性、滚动条都是原生的，与竖向一致（否 G） |
| TBL-D6 | 表头在视口外；表格模式下条一律 `AutoHide`，非 `overlay` 的让位由列表自己做 | 展开式会把视口拉满，留不出表头（§1-3） |
| TBL-D7 | 排序在库里：宿主注册取值函数；稳定（相等保持推来的顺序）；两态切换、没有第三下；排序变了回到顶部 | 需求方要「点了就排」；宿主的默认顺序正好是某一列的排序时，点那一列就回得去 |
| TBL-D8 | 冻结 = 前 N 列（`frozenColumns`），可随变体变 | 冻结列本来就是前缀；窄屏冻结、宽屏不冻结是常见写法 |
| TBL-D9 | 列宽写死（可随变体变）+ `grow` 分多余的宽，不收缩 | 宽屏不留一大片空白；窄屏交给横向滚动 |
| TBL-D10 | `<Column>` 的状态照 `<Tab>`（selected = 排序列）+ `sort-*` 三个 `<Show>` 值 + 默认箭头 | 复用作者已经会的写法；什么都不写也有能用的默认 |
| TBL-D11 | 横向条是第二根 `<Scrollbar axis="horizontal">`，没写就建默认的 | 同竖条「宿主总有一根条」的规矩 |

## 13. 开放问题

1. **批次**（§5.5）：每行一个 `RectMask2D` 让可滚的格子按行断批。基准量出来如果太多，备选是把每行 `Strip` 的竖向范围撑到与 Viewport 同高，
   让各行的裁剪矩形相同（能不能因此合批要实测）。
2. **`<Column width>` 与通用属性 `width` 同名**：走通用属性管线读声明值，还是 `Column` 自己接管这个名字 —— plan 阶段看 `ApplyCommon` 定。
3. **`<Column>` 复用 `<Tab>` 的状态管线到什么程度**（`PuiToggle` / `IToggleSource`，还是自己的 selected 标志接进 `StateTintReactor`）：plan 阶段看代码定。
4. **`headerHeight` 的默认值**：32 是拍的；也可以不给默认、表格模式必写。
5. **排序变了一律回顶**要不要做成可关：先不做，有宿主需要再加。

## 14. 里程碑

一个 PR（分支 `feat/scrolllist-table`），四步提交：

- **M0 基准**：`ScrollListTableBenchmark` 先量对照组（普通虚拟列表，一行一个 `<HStack>`）。
- **M1 列与横向**：`TableLayoutModel`、`<Column>`（不含排序状态）、表头、行的改造、横向 ScrollRect 与锁轴、条与让位、结构类 lint + 测试。
- **M2 排序**：`ListSorter`、`SortKey` / `SortBy` / `ClearSort` / `Sort` / `OnSortChanged`、点表头、`sortBy` 运行期独占、`<Column>` 的 selected 与 `sort-*`、
  默认箭头 + 测试。
- **M3 收尾**：其余 lint、i18n 提取、XSD、SKILL 与 reference、演示页、基准数字写进实施记录。

## 15. 实施记录（2026-12-09）

分支 `feat/scrolllist-table`，提交依次：spec / plan → `TableLayoutModel` → `ListSorter` → `<Column>` → 表头与行的改造 → 横向滚动、锁轴、两根条 →
排序 → `sort-*` → lint → PlayMode → 基准 → SKILL → 演示 → 本记录。

### 偏差

1. 列表上的列集合叫 **`ScrollList.TableColumns`**（§4.2 写的 `Columns` 已是网格的列数）。
2. 表格里同一个轴写两根条报 `PUI-SCROLLBAR-DUPLICATE`（按轴计），不报 `PUI-SCROLLBAR-AXIS`：它就是重复，与非表格宿主同一个代码；
   AXIS 只管 `axis` 的取值、以及 `axis="horizontal"` 写在非表格宿主下。
3. 多了两个 §4.3 没列的代码：`PUI-TABLE-SORTKEY`（运行期：排序列还没有取值函数，显示宿主的顺序、警告一次）；
   `PUI-SORT-NO-SOURCE`（裸 `sort-*` 周围没有 `<Column>`，同 `PUI-CHECKED-NO-SOURCE`）。
4. `PUI-TABLE-COLUMN` 运行期只报 setter 说不出的（缺 `cell` / `width`、`width` 不是数字）；`sort` / `align` 的坏值由 setter 自己警告、
   说明怎么处理；`grow` 为负运行期按 0。CLI 全报。
5. 行根是布局组（`PUI-TABLE-ROW-LAYOUT`）时，运行期不改造这一行、原样显示，并警告一次 —— 改造了会被它的布局组排乱。
6. `<ScrollList>` 下的 `<Column>` 不再报 `PUI-LAYOUT-ANCHOR` / `-MARGIN`：它不在列表的排版流里，由 `PUI-TABLE-COLUMN-LAYOUT` 说。
7. `<Column>` 还加进了：程序化表面（`ProceduralSurfaceRules.SurfaceTags` —— `<Column>` 从第一次提交起就带表面属性，守卫测试
   `ProceduralAttrNamesTests` 一直红到 lint 那次提交才修）、可选中（导航）、交互命中、置灰提示、`state-*` 的源。
8. `<Scrollbar axis>` 的坏值不由 setter 警告，改由运行期镜像的 lint（带代码）报。
9. `ScrollList` 的 `WarnOnce` 加了去重键：同一个代码可以对不同的格子 / 排序键各报一次。
10. 演示：竖屏页签轨放不下第七个页签，「模态提示」改成两字的「弹窗」（3 × 108 + 4 × 60 + 6 × 4 = 588）；两种语言的 `.po` 同步。
    英文页签在横屏更挤（七个平分约 84 宽；六个时 "Display Feedback" 就已经放不下一行）。

### §13 开放问题的结论

1. **批次**：§13-1 的备选（让各行 Strip 的裁剪矩形相同）**是有用的**，已做，见下面「PR 开着时的修补」。
   起初在这里写的「实测没有用、uGUI 不在不同的 `RectMask2D` 之间合批」是错的：那次实测的格子与冻结列同是字，
   冻结格与可滚格在各行之间交错，正好把合批打断了，看起来像是矩形相同也不合批。
2. **`<Column width>`**：走通用属性管线读声明值 —— `Control.ApplyCommon` 在 `SizeSpec.Parse` 之后调一个新钩子
   `OnDeclaredSize(SizeSpec)`，`Column` 只在 `width` 是纯数字时记下它；`rect` 由列表摆。
3. **状态**：没有走 `IToggleSource`。`PuiButton.SetOn` 把「这一列在排序」作为持续的 on 交给 `StateBroadcaster`（静止时 = `Selected`），
   `StateTintReactor.SetSelected` 管 `selectedColor`，`selectedSprite` 走 `overrideSprite`。
4. / 5. 按 §12 定的办（默认 32；排序变了一律回顶，不设开关）。

### 基准

`ScrollListTableBenchmark`（PlayMode，编辑器，`[Explicit]`；8 列 × 80、冻结 1 列、1000 行、可见 20 行；对照组 = 同样的数据、
一行一个 `<HStack>` 的虚拟列表；两组每轮交替，5 轮取中位数，ms）：

| | 表格 | 普通虚拟列表 |
|---|---|---|
| 打开 Screen | 3.0 | 1.2 |
| 首推 1000 项 + 建窗口 | 19.7 | 16.8 |
| 其后的画布更新 | 5.0 | 6.5 |
| 再推一次（倒序） | 3.1 | 6.3 |
| 排序（点表头 / 宿主排好重推） | 5.6 | 8.6 |
| 横向一帧 | 0.19 | — |
| 往下一行 | 2.5 | 4.5 |
| 一帧的 draw call | **64** | **14** |

几次运行之间各项浮动在 ±5 % 内。打开多出表头与 8 个列头；首推多约 3 ms（每行改造一次）；之后的重推、排序、滚动都比对照组便宜
（对照组每行一个 `HStack`，要跑布局组）。代价在 draw call，见下面「PR 开着时的修补」（这张表的 64 是修补前、
默认视口量的）。

### PR 开着时的修补（2026-12-09，在宿主工程中接入时发现）

- **每行的 Strip 只裁左右**：`RectMask2D.padding` 上下各放出 `StripVerticalReach`（100000），上下交给视口。uGUI 在不同的
  `RectMask2D` 之间只要裁剪矩形相同就合批：视口是直角的 `RectMask2D`（列表写 `sprite="none"` 或 `mask=""`）时，各行 Strip
  与它求交后矩形完全一样，各行可滚的格子合进同一批。视口是圆角模板遮罩时没有公共的矩形可交，各行照旧各自一批（和修补前一样）。
  点击不受影响：格子自己的矩形还在本行里，Strip 的射线过滤只多放过本来就点不到格子的地方。
- **基准**加了一组「可滚的格子都是 `<Btn>`」的行，两张列表都改成直角视口（`mask=""`）；同上 8 列、冻结 1 列、可见 20 行，一帧的 draw call：

| | 表格（修补前） | 表格（修补后） | 普通虚拟列表 |
|---|---|---|---|
| 格子都是字 | 56 | 56 | 12 |
| 可滚的格子是钮 | 55 | 17 | 14 |

- **剩下的**：冻结格与可滚格**共用的材质**（通常是字）在各行之间交错，同一材质的连续段被两种裁剪矩形来回打断，照旧每行约一次 ——
  上表「格子都是字」那一行。要省掉得把冻结格与可滚格分进两个容器（§2-D，拆行），这次不做。
- 用例：`ScrollListTableTests.Every_rows_strip_clips_to_the_same_rect`（先红：11 行 11 个矩形）。表格的 EditMode 用例 51 条、
  `ScrollListTablePlayTests` + `ScrollListVirtualPlayTests` 18 条全过。

### 回归

- `PromptUGUI.Tests.EditMode` 全量 6200 条，红 1 条：`ClipRectRenderTests.Every_shader_honours_the_masks_softness`（`<fx>` 在遮罩软边处的裁剪），
  `main` 上同样红，本分支没碰 shader 与 `FxImage`。之后补的 4 条表格用例另跑（`ScrollListTableTests` 50 条全过）。
- `PromptUGUI.Tests.EditorOnly` 全量 484 条全过；`PromptUGUI.Tests.PlayMode` 全量 372 条全过（`[Explicit]` 的基准按全名另跑）。
- 新增的用例：`TableLayoutModelTests` 12、`ListSorterTests` 12、`ColumnTests` 9、`ScrollListTableTests` 50、`TableRulesTests`（§4.3 每条正反、
  `class=` / 变体带入、展开遍）、`ScrollListTablePlayTests` 4，另在字号下限、i18n 提取、XSD、音效 lint 的既有用例里各补一条。
- `dotnet format --verify-no-changes --severity warn`（`.lint/PromptUGUI.Lint.slnx`）通过；演示的 `CommonControls.ui.xml` 过 UIXmlLint；
  `Samples~` 不在宿主的编译范围里，runner 临时拷进宿主工程编过一次（无错误）后删掉。
