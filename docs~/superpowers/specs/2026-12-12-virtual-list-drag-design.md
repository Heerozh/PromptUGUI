# 虚拟列表的行作拖源 —— 会话期间钉住源行

> 状态：**已实施**（2026-12-12，实施记录见 §13）。**决策已对齐**（2026-12-12：§10 的 VLD-D1…D9 全部按推荐）。分支 `feat/virtual-list-drag`，plan 见
> `docs~/superpowers/plans/2026-12-12-virtual-list-drag.md`。
> 需求来源：一个按 key 推送的虚拟网格（物品库，几百到上千件）里的卡片，要拖到列表外普通容器里的落点上；PC 宽屏（鼠标）为主，
> 手机竖屏（触屏）同一份 XML。落点一侧今天已经能用，卡在拖源一侧：`PUI-DRAG-VIRTUAL` 不许从虚拟列表里拖。
> 相关：
> `2026-11-16-drag-drop-design.md`（P23 / §14：「虚拟列表的行作拖源（会话期间钉住源行）」列为 v2 —— 本文就是它；
> P1「控件子树不能克隆」、DND-D1「拖的是本体」、§7.6「先复位、再发事件、后飞行」、§16.1-2「降层摘画布」原样沿用）、
> `2026-09-29-scrolllist-virtualization-design.md`（窗口、`Reconcile`、锚点、Pool）、
> `2026-11-30-scrolllist-grid-virtualization-design.md`（虚拟网格按下标排格子）、
> `2026-12-09-scrolllist-table-design.md`（表格行的横向偏移只同步给窗口里的行）。

## 1. 问题

虚拟列表只给视口附近的一窗项建行：滚出窗口的行要么**转交**给滚进来的项（留在 Content 里，换下标、重绑），要么**停放**进
`Pool`（失活）。今天的拖放把「源被重绑 / 失活」一律当成结构变动 → 取消会话，所以 v1 用 lint 挡掉了虚拟列表里的拖源。

需求：

1. 虚拟列表的行（模板实例）能当拖源 —— 写在行里面的节点上，**也可以写在行根上**（模板根就是一张可点的卡片）；
2. 拖动中源行滚出视口（滚轮、第二根手指、代码 `ScrollTo*`、贴边自动滚动），拖动**不中断**：拖的数据在拿起时定下，影像不变；
3. 放下时 `OnDrop` 拿到的是拿起时的数据；
4. 拖动结束后，「拖动中」的样式（抬层、缩放、飞行、`lift` 挂钩）不残留在被复用的行上；
5. 触屏规则照旧：滚动容器里按住 0.4s 才拿起，沿滚动轴先动是滚动；
6. 推送（整表 `OnNext`）打断拖动：宿主自己在拖动中先不推；库只保证推送时干净取消、不崩、不留脏状态；
7. 测试：从虚拟列表拖出来、拖动中滚动导致回收、拖动中重推；更新文档。

## 2. 注意点（踩坑表）

| # | 坑 | 不处理的后果 | 本文的处理 |
|---|---|---|---|
| VP1 | **行回收**：滚出窗口的行转交给别的项（重绑）或停放（失活） | 拖着的源变成另一项；或 `SourceAlive` 判失活 → 取消 | **钉住**源行（§5.1）：会话期间不转交、不停放、不重绑 |
| VP2 | **拖动中滚动从哪来**：滚轮（拖动中不拦；抬层没有 raycaster，滚轮落到下面的列表上）、第二根手指、`ScrollTo*`、源列表自己有落点时的贴边滚动；惯性在按下时已停 | 测试只覆盖一种来源 | 钉住与来源无关：都走 `Reconcile`；测试用「挪 Content + `RefreshWindow()`」 |
| VP3 | **行根就是拖源**：今天的「出流」是同尺寸占位块插在源后面 + `ignoreLayout`。虚拟网格按 `first + siblingIndex` 摆格子 | 占位块让之后的格子全部后移一格；`Reconcile` 的「Content 的子节点正好是 `_slots`」不再成立 | 行根不出流，改为**托住**（§5.3）：排版组照常给它留位置、不写它的位置 |
| VP4 | `ignoreLayout` 在虚拟列表里的含义是「被 bind 隐藏的行」（`IsCollapsedRow`） | 误报 hidden-row 警告；单列模型把这一项记成零高度 | 托住不用 `ignoreLayout`；窗口外的钉住行不在 `_slots` 里，度量 / 警告看不到它 |
| VP5 | `CaptureAnchor` 用行的 `anchoredPosition` 找「第一个看得见的行」 | 跟手的行根被当成锚点 → 同步时列表跳 | 锚点捕获跳过被托住的行 |
| VP6 | **虚拟推送没有前置取消**：普通列表的 `Rebuild` / `ClearSlots` 开头调 `BeforeStructureChange`，虚拟的 `OnPush → VirtualPush` 没有；今天的取消是同步做到一半，`BindRow` / `Park → ReleaseSubscriptions → OnReleased` 顺带触发的 | 钉住的行在窗口外时推送碰不到它 → 会话带着一个失效的钉子继续（那一项可能已移走 / 删掉） | 推送（含排序重推）、`Sync(bindAll)`、清空、换模板、ReSolve、Dispose：先取消，再解钉（§5.5） |
| VP7 | 放下被接受后 `OnDrop` 里同步推送（按 key），源行可能被换到别的格子；`SnapHome` 写回的是推送**之前**算的 `Home` | 卡片停在旧格子上，直到下一次排版 | 有布局组的父级：归位 = 重新排版，不写旧值（§5.4）。顺带修了按 key 的普通列表里行根拖源的同一问题 |
| VP8 | **会话结束后还在跑的视觉**：落地飞行（0.18s，带抬层）、默认外观缩回（0.12s） | 这期间行被停放 / 转交 / 重绑 → 动画落在另一项上；`Complete` 写回过期的终点 | 虚拟列表停放 / 重绑一行之前，先把这行子树里的飞行、缩放收尾（§5.6） |
| VP9 | **家在视口外**：滚走以后松手飞回，飞行挂在抬层上不被视口遮罩裁 | 飞过列表外的界面（页签、标题），落地后突然消失 | 结算飞行的终点在最近 `<ScrollList>` 的视口外 → 不飞，直接到位（§5.4，所有列表） |
| VP10 | **触屏滚动从拖源起手**：拖源是 uGUI 的 `pointerDrag`，余下的事件由它逐个转发给滚动容器 | 拖源所在行滚动中被停放（失活）→ uGUI 不再给它发事件 → ScrollRect 收不到余下的 drag / end，停在拖动态 | 判定为滚动的那一刻，把 `pointerDrag` 改指滚动容器（§5.7） |
| VP11 | 停放（失活）的行上还挂着抬层 Canvas：失活时写 `overrideSorting` 会被丢掉（drag-drop §16.1-2） | 同一帧又被取出复用 → 那一帧画在所有 Screen 之上 | 降层一律发生在停放之前：会话里在 `Finish` 解钉前；`OnDrop` 的推送里由 §5.6 的收尾降层 |
| VP12 | 表格模式：横向偏移、列位只同步给窗口里的行（`Relayout` / `ApplyOffset` 遍历 `Slots`） | 钉住的行回到窗口时偏移是旧的 | 回到窗口时补一次 `SyncRow` |
| VP13 | 窗口外的钉住行仍是 Content 的子节点 | 网格的「第 k 个子节点 = 第 first + k 项」被它打乱 | 它 `ignoreLayout`（列表持有原值）且排在所有窗口行之后（`Reconcile` 的兄弟序钉法天然把非窗口子节点挤到末尾） |
| VP14 | 等确认（`e.Defer()`）期间可以滚动（等待只挡拿起新东西） | 停靠在目标上方的源所在的行被回收 | 钉子一直持有到会话结束（`Finish`），覆盖等待期 |

## 3. 否决的方案

**A. 影像脱离原行（克隆 / 按 IR 重建一份再跑一遍 bind）。否决。** 克隆丢掉程序化面板的非序列化参数（drag-drop P1）；重建要在一个不属于列表的行上
再跑一遍宿主的 bind 回调（`.AddTo(row)` 的订阅、点击处理都会再挂一份）；而且「拿起中」的状态（`<Show on="lift@x">` 的空位框、`lift` / `drop` 挂钩）
得跟着数据项在不同行之间搬 —— 正是需求 4 担心的残留。钉住让需求 2–4 由结构保证：行不回收，数据、影像、`e.Source` 都不变。

**B. 源行滚出窗口就取消（今天的行为）。否决。** 就是要解决的问题。

**C. 拖动期间冻结源列表的滚动。否决。** PC 上拖着东西用滚轮翻库是正常操作；源列表自己也可能有落点（贴边自动滚动）。

**D. 把窗口外的钉住行搬到列表外的容器（reparent）。否决。** 换父级会重算 Canvas / mask / `OwnerScreenOf`、换坐标空间；留在 Content 里、退出排版、
排在最后，代价最小（VP13）。

**E. 行根拖源沿用普通列表的占位块。否决。** 见 VP3 / VP4。

**F. 只支持「行里面」的拖源，行根报 lint。否决。** 真实用例的模板根就是一张可点的卡片；改结构会波及用同一模板的其它列表。

**G. 库替宿主缓推送（拖动中排队、结束时补推）。否决。** 需求 6：宿主在拖动中自己不推；库只保证推送时干净取消。`OnDrop` 前后的推送顺序也会因此
变复杂（缓下来的旧推送不能盖过 `OnDrop` 里的新推送）。

## 4. 方案总览

```
拿起（DragSession.Begin）
  │  源在一个开窗的 <ScrollList>（virtualize 且已绑定）的行里 → 列表钉住这一行（PinRow）
  │  源就是行根 → 不插占位块、不 ignoreLayout，列表托住它（HoldRow）：排版组留位置、不写它的位置
  ▼
拖动中 —— 滚动（任何来源）→ Reconcile
  │  钉住的行还在窗口里：照常是它那一项的行
  │  它那一项滚出窗口：行留在 Content 里，ignoreLayout（列表持有原值），排在窗口行之后，不进 _slots（PinOut）
  │  滚回窗口：它重新做那一项的行，不重绑；表格补 SyncRow（PinIn）
  ▼
松手（Release，§7.6 原样：先复位、再发事件、后飞行）
  │  复位：PutBack（行根：放开托住 + 重新排版）
  │  OnDrop：宿主推送 → 列表先取消（会话已不在 Dragging，无事）、解钉，再动结构
  │  结算飞行：终点在最近 <ScrollList> 的视口外（或在窗口外的钉住行里）→ 不飞，直接到位
  │  Finish：drop 挂钩、撤武装 → 解钉（窗口外 → 停放）→ OnEnd
  ▼
Idle —— 之后虚拟列表停放 / 重绑一行之前：收尾这一行子树里还在跑的飞行与缩放（VP8）
```

三条原则：

1. **钉子的寿命 = 会话的寿命**（拿起 → `Finish`，含等确认）。结构变动（推送、ReSolve、清空…）照旧先取消会话，再由列表解钉。
2. **窗口外的钉住行不属于窗口**：不进 `_slots`，不参与排版、度量、锚点、隐藏行警告；只有 `IndexOfRowHost` 和回到窗口时认得它。
3. **视觉不越过它看得见的地方**：飞行的终点看不见就不飞；行被回收前，它身上的飞行和缩放先落地。

## 5. 语义细节

### 5.1 钉住（`ScrollList.PinRow` / `UnpinRow`）

- **谁钉**：`DragSession.Begin` 在 `TakeOut` 之前，从源的 `LayoutHost` 向上找第一个父级带 `ScrollListContentMarker` 的节点（最近的列表说了算）；
  该列表 `Windowing`（`virtualize` 已生效且已 `BindItems`）→ `PinRow(行宿主)`。普通列表、未绑定的虚拟列表不钉（它们不回收）。
- **钉住的状态**：`_pinRow`（行）、`_pinIndex`（它的项）、`_pinOut`（是否在窗口外）。全局一次只有一个会话，所以每个列表至多一个钉子；`PinRow` 先解掉旧的。
- **`Reconcile`**：
  - 钉住的行在 `[first, last]` 里 → 照常留作它那一项的行；
  - 不在 → 不进 `_leaving`（不转交、不停放）：**PinOut** —— 行宿主的 `LayoutElement.ignoreLayout = true`（没有就加一个全 -1 的；列表记下原值），
    行留在 Content 里、保持激活；兄弟序钉法（`_slots[j]` → 第 j 个兄弟）把它挤到所有窗口行之后（VP13）；
  - 窗口重新包含 `_pinIndex` → 用钉住的行做这一项（**PinIn**：还原 `ignoreLayout`，表格 `SyncRow`），只在 `bindAll` 时重绑（实际不会发生：
    `bindAll` 之前已解钉，§5.5）。
- **窗口外的位置**：退出排版后保持最后一次排版的位置（它那一项的格位 / 行位），随 Content 移动；被托住的行根则在手指下。
- **`IndexOfRowHost`**：窗口外的钉住行返回 `_pinIndex`。
- **`SlotCount` / `Slots`**：仍是窗口里的行（窗口外的钉住行不算）。
- **解钉**（`UnpinRow` / 内部 `DropPin`）：清状态、放开托住；在窗口外的 → 还原 `ignoreLayout` 并**停放**（与滚出窗口的行同一条路）；在窗口里的 → 什么都不做。
  幂等；`UnpinRow(host)` 只解自己钉的那一行。

### 5.2 会话里的钉子

- `Carry` 持有（列表, 行宿主）；`Pin()` 在 `Begin` 里、`TakeOut` 之前；`Unpin()` 在 `Finish` 里、清空会话状态之后、发 `OnEnd` 之前 ——
  `drop` 挂钩在行还在原处时发，之后才可能被停放；停放经过的 `OnReleased` 看到的已是空闲会话；会话的降层（`Settle` / `CancelDrag`）都在
  `Finish` 之前，所以停放时身上已经没有抬层（VP11）。
- 等确认：`Park` 再次 `TakeOut`（行根再次托住）；钉子持有到 `EndPending` / `Resolve` 里的 `Finish`（VP14）。
- `OnEnd` 在解钉之后发：宿主在 `OnEnd` 里补推（§5.8 的写法）看到的是普通列表。

### 5.3 托住行根（`ScrollList.HoldRow`）

- **为什么不出流**：单列靠顺序排（拿掉一行，后面的行全上移），网格靠下标排（插占位块，后面的格子全后移）；`ignoreLayout` 又是「隐藏行」（VP3 / VP4）。
- **托住**：`WindowedVerticalLayoutGroup` / `WindowedGridLayoutGroup` 加 `Held`：
  - 照常把它算进排版（单列按它的首选高度排后面的行；网格本来就按下标）；照常写它的尺寸；
  - **不写它的位置**：网格在自己的摆放循环里跳过它；单列在 `base.SetLayoutHorizontal/Vertical` 前后存回它的 `anchoredPosition`，`Leading`
    平移也跳过它。跟手、停靠、飞行拥有它的位置。
- **锚点**：`CaptureAnchor` 跳过被托住的行（VP5）。度量（`MeasureWindow` / `RealizedRowsChanged`）照常读它 —— 尺寸仍由排版组写，是对的。
- `Carry.TakeOut`：源就是钉住的行宿主 → `HoldRow(true)`，不插占位块、不碰 `ignoreLayout`；`PutBack`：`HoldRow(false)`，再
  `ForceRebuildLayoutImmediate(Content)` → `Home` 是排版给的位置（在窗口外 → 不参与排版，`Home` 无意义，按看不见处理，§5.4）。

### 5.4 放下与结算

- 次序不变（drag-drop §7.6）：记下图的矩形 → 结构复位 → 发 `OnDrop` → 结算 → `Finish`。
- **归位（`SnapHome`）**：父级有布局组且源在排版流里 → `ForceRebuildLayoutImmediate(父级)`，`Home` 取排版的答案（VP7）；自由定位的父级照旧写回 `Home`。
- **视口外不飞**（`SettleFlight.FlyFrom`，覆盖飞回、默认落地、`e.Land`、`e.Fly`、晚到的 `Land` / `Fly`）：终点（排版后的矩形）在最近的
  `<ScrollList>` 视口之外 —— **中心不在视口里**，或在窗口外的钉住行里 —— 不起飞：控件已在终点，只降层。对所有 `<ScrollList>`（普通的也一样）
  成立；不在任何列表里的控件不受影响。等确认的停靠（飞到目标上方）不是结算飞行，不受影响。
- `drop.GhostRect` 仍是松手处的矩形：别的控件（目标里的落点控件）从那里飞进去，照旧。

### 5.5 推送与其它结构变动

- 虚拟列表的 `VirtualPush`（`BindItems` 推送、排序重推都走这里）开头、`Sync(bindAll: true)` 开头：先 `DragSession.BeforeStructureChange(_content)`，
  再 `DropPin()`；`ClearSlots`、`Dispose`、`OnBeforeApply`（ReSolve）在已有的 `BeforeStructureChange` 之后补 `DropPin()`。
- 按会话状态：
  - **拖动中**：取消（瞬间复位、`drop` 挂钩、`OnEnd(Cancelled)`、不发 `OnDrop`）→ `Finish` 解钉；
  - **等确认**：放开停靠（drag-drop §7.10.5，仍在等）→ 列表解钉；
  - **`OnDrop` 回调里**（会话已不在 Dragging，钉子还在）：只解钉；之后的结算照常（归位 = 重新排版；行若被停放，飞行因 `!activeInHierarchy` 跳过）。
- 校验失败（null / 重复 key）的推送在动结构之前就抛了，不取消会话（与今天一致）。
- 「不留脏状态」的验收：取消之后 Content 的子节点正好是窗口里的行（没有占位块、没有窗口外的行）、没有一行带抬层画布、`ignoreLayout` 还原、缩放还原；
  新的拿起照常可用。

### 5.6 回收前收尾

虚拟列表 `Park(row)` 与 `BindRow(row)`（转交、从 Pool 取出、推送重绑都经过它）之前调 `DragSession.BeforeRowRecycled(行宿主)`：

- `SettleFlight.CompleteUnder(行)`：这行子树里还在飞的，立刻落到终点、降层；
- `LiftLook.SettleUnder(行)`：还在缩回的默认外观，立刻落到终点；
- 会话刚复位、还没结算的源（`OnDrop` 回调里的推送）在这行里 → 先降层、外观瞬间还原。

没有任何飞行、缩放在跑时是 O(1)（两个计数 + 一个引用判空）—— 滚动时每回收一行都会经过这里。

### 5.7 手势

- 触屏规则不变：`dragHold="auto"` 在滚动容器里 0.4s；单轴容器里首次移动偏离滚动轴 > 60° 立即拿起；沿轴先动是滚动；鼠标第一帧拖动即拿起，滚轮滚列表。
- **滚动交给滚动容器**（VP10）：拖源把 `beginDrag` 转发给外层并判定为滚动的那一刻，若 `e.pointerDrag` 仍是拖源自己，就改指接住它的那个对象
  （`ExecuteHierarchy` 的返回值，即外层 ScrollRect / Carousel）。之后 uGUI 把余下的 drag / end 直接发给它，拖源所在行被停放也不影响。拖源的
  手势停在 Scrolling，下次按下时归零（今天就是这样）。手喂事件的测试照旧经拖源转发，结果相同。

### 5.8 C# 看到的

- `e.Data`、`e.SourceIndex` 在拿起时定下：`Data` 是源当时的 `DragData`，`SourceIndex` 是项的下标（排序后的列表里是显示顺序的下标）。按下到拿起之间
  行被重绑会取消这次按压（已有规则），所以与「按下时」等价。
- `e.Source` 在结算前一直是原来那一行；结算之后行回到回收里，晚些时候再读它可能已是别的项。
- **bind 每次都写 `DragData`**（按项开关的话还有 `DragKind`）：被回收的行保留 bind 没写的一切，包括上一项的数据。
- **拖动中推送会取消拖动**：自己会刷新的列表（定时器、服务器推送）在 `UI.Drag.IsDragging` 时记下、在 `UI.Drag.OnEnd` 里补推一次；`OnDrop` 回调里
  `IsDragging` 已是 false，放下后的那次推送不受影响。
- 公开 API 没有变化。

### 5.9 成本

- 每个列表至多多留一行（窗口外的钉住行），会话结束即停放。
- 拿起时向上找一次列表；`Reconcile` 每行多一次引用比较；§5.6 的收尾在没有动画时 O(1)。

## 6. lint

- 删除 `PUI-DRAG-VIRTUAL`（`DragDropRules.VirtualCode` 与 `CheckContainers` 的虚拟分支）：行里、行根都支持，没有剩下「真不支持」的情形 ——
  横向虚拟列表本来就退回普通列表；表格行的格子都挂在行根下（`TableRowParts`），钉住与托住都按行宿主做。
- `PUI-DRAG-REORDER`（拖排列表里的拖源）不变；`virtualize` 与 `reorder` 本来就互斥（`PUI-SCROLL-VIRTUAL-REORDER`）。
- C# 打开的 `DragKind` lint 看不到 —— 运行期本来就要自洽，这正是本文做的事。

## 7. 实现地图

| 文件 | 改动 |
|---|---|
| `Runtime/Controls/ScrollList.cs` | 钉子状态、`PinRow` / `UnpinRow` / `DropPin` / `HoldRow` / `IsPinnedOut`；`Reconcile` 的 PinOut / PinIn；`IndexOfRowHost`；`CaptureAnchor` 跳过托住的行；`VirtualPush` / `Sync(bindAll)` 前置取消 + 解钉；`ClearSlots` / `Dispose` / `OnBeforeApply` 解钉；`Park` / `BindRow` 调回收前收尾 |
| `Runtime/Controls/Internal/WindowedVerticalLayoutGroup.cs`、`WindowedGridLayoutGroup.cs` | `Held`：留位置、写尺寸、不写位置 |
| `Runtime/Controls/Internal/DragSession.cs` | `Carry.Pin` / `Unpin`、行根托住的 `TakeOut` / `PutBack` 分支、`SnapHome` 重新排版；`Begin` 钉、`Finish` 解钉；`BeforeRowRecycled` |
| `Runtime/Controls/Internal/SettleFlight.cs` | 视口外不飞；`CompleteUnder`、`Count` |
| `Runtime/Controls/Internal/LiftLook.cs` | 在跑的缩放登记（静态，`[NoAutoStaticsCleanup]` + SubsystemRegistration 复位）；`SettleUnder` |
| `Runtime/Controls/Internal/DragSource.cs` | 判定为滚动时把 `pointerDrag` 交给外层 |
| `Runtime/Core/Lint/DragDropRules.cs` | 删 `VirtualCode` 与虚拟分支 |

`Core/Lint` 的改动保持纯 C#（CLI 编译子集的约束）。

## 8. 测试（Red 先行）

EditMode（`Tests/EditMode/Controls/DragDropVirtualTests.cs`，沿用 `DragDropTestBase`；滚动 = 挪 Content + `RefreshWindow()`；`TickForTests` 推会话）：

1. **从虚拟列表拿起**：行里的源 / 行根的源（`<Frame>` 与 `<Btn>` 根）；`Data` / `SourceIndex`（滚到中段后拿起，下标是项的下标）。
2. **拖动中滚动导致回收**：源行滚出窗口 → 会话继续、源仍激活且跟手、行仍显示原项且没被重绑、窗口里的行各是各的项、钉住的行排在 Content 最后且
   `ignoreLayout`、`IndexOfRowHost` 认得它；滚回窗口 → 它回到自己那一项的位置，没有第二行显示同一项。
3. **滚走之后放下**：`OnDrop` 拿到原数据与下标；结算后行被停放、没有抬层画布、`ignoreLayout` 与缩放还原、Content 子节点数 = `SlotCount`；
   再滚回来，那一项的行干净。
4. **视口外不飞**：滚走后在空地松手 → `Returned`、源没有飞行（`FlownForTests`）；在视口里松手 → 有飞行；普通列表滚走后同样不飞。
5. **拖动中重推**（行里 / 行根 × 窗口里 / 窗口外）：`Cancelled`、无 `OnDrop`、无报错；列表干净（§5.5 的验收）且显示新数据；之后能再拿起。
6. **`OnDrop` 里按 key 重推，源换了格子**：结算后源停在新格子（虚拟网格行根；按 key 的普通列表行根同样）。
7. **行根不让别的格子挪位**：虚拟网格 / 单列各一条；不报 hidden-row 警告。
8. **托住的行不当锚点**：单列，滚到中段、拿起第一可见行的行根、手指下移，再滚一点 → 列表不跳。
9. **触屏**：虚拟列表里按住到点拿起；沿轴先动 → 滚动，且 `pointerDrag` 交给了列表的 ScrollRect；跨轴 → 立即拿起。
10. **等确认期间滚动**：`Defer` 后把源行滚出窗口 → 停靠的源仍在；`Accept(apply)` 推送 → `Dropped`、列表干净。
11. **ReSolve**（钉住的行在窗口外）→ 取消、列表干净。

PlayMode（`Tests/PlayMode/Controls/DragDropVirtualPlayTests.cs`，真 LitMotion）：

12. 在视口里松手（飞回 + 缩回在跑），同一帧把列表滚远让那一行被回收 → 下一帧那一行（现在显示别的项）缩放为 1、没有抬层画布、位置是排版位置、
    图形照常合批（`absoluteDepth != -1`）。

Lint（`Tests/EditMode/Lint/DragDropRulesTests.cs`）：虚拟列表行里 / 行根的拖源不再报任何容器类代码；拖排列表照旧报 `PUI-DRAG-REORDER`。

## 9. SKILL / 文档同步（同一 PR，英文）

| 文件 | 改动 |
|---|---|
| `authoring-promptugui-xml/reference/drag-drop.md` | lint 表删 `PUI-DRAG-VIRTUAL`；Not in v1 删「从虚拟列表拖」；新节「From a scrolling list」（钉住、行根可拖、bind 写 `DragData`、推送取消与补推写法、视口外不飞、触屏规则与滚动交接）；Release 段补「视口外不飞」 |
| `authoring-promptugui-xml/reference/virtualize.md` | 「What changes for the bind callback」加拖源一条 |
| `authoring-promptugui-xml/SKILL.md` | `drag` 行一句：虚拟列表也行 |
| `scripting-promptugui-csharp/SKILL.md` | Drag and drop 小节：拿起时定的数据、`e.Source` 的有效期、拖动中缓推送的写法 |
| `docs~/…/2026-11-16-drag-drop-design.md`、`2026-11-30-scrolllist-grid-virtualization-design.md` | 非目标 / P23 处指向本文 |

## 10. 决策

| # | 决策 | 理由 | 备选 |
|---|---|---|---|
| VLD-D1 | 会话期间**钉住**源行，不做脱离原行的影像 | 需求 2–4 由结构保证；沿用 DND-D1 | 克隆 / 重建影像（§3-A） |
| VLD-D2 | 支持**行根**作拖源：托住，不出流 | 真实模板的根就是卡片；占位块与 `ignoreLayout` 在虚拟列表里都会出错 | lint 只禁行根（§3-F） |
| VLD-D3 | 结算飞行的终点在最近 `<ScrollList>` 视口外 → **不飞**，直接到位；对所有列表成立 | 不飞过列表外的界面；滚走了本来就看不见 | 飞到视口边缘再淡出；照飞 |
| VLD-D4 | 「看得见」= 终点矩形的**中心**在视口里 | 一句话说得清；半露的格子飞进去不突兀 | 与视口相交即算；可见面积过半 |
| VLD-D5 | 钉子寿命 = 会话（拿起 → `Finish`），含等确认 | 等待期可以滚动（VP14）；降层先于停放（VP11） | 松手即解钉 |
| VLD-D6 | 窗口外的钉住行：留在 Content、`ignoreLayout`、排在最后、不进 `_slots` | 不换父级（§3-D）；窗口、度量、锚点都看不到它 | reparent 到列表外 |
| VLD-D7 | 虚拟列表的结构变动先取消、再解钉；推送仍取消拖动 | 需求 6：宿主自己避开；库保证干净 | 库缓推送（§3-G） |
| VLD-D8 | 回收前收尾（飞行、缩放、未降层的源） | 需求 4 真正会残留的是会话结束后的动画（VP8） | 钉子持有到飞行落地 |
| VLD-D9 | 触屏判定为滚动时把 `pointerDrag` 交给外层滚动容器 | 需求 5 在虚拟列表里成立（VP10） | 列表不停放持有手势的行 |
| VLD-D10 | 删除 `PUI-DRAG-VIRTUAL` | 没有剩下不支持的情形（§6） | 收窄成只报行根 |

## 11. 非目标

- 拖排（`reorder`）与虚拟列表同用 —— 仍互斥。
- 拖动中让源列表跟着手指自动滚动（源列表没有落点时不贴边滚动，与今天一致）。
- 拖动中跟手的一帧滞后（内容在 LateUpdate 被平移、跟手在下一帧的 Update）—— 与普通列表今天的行为相同，不在本文处理。

## 12. 里程碑（一个 PR，分步提交）

- **M1 钉住**：`PinRow` / `UnpinRow` / PinOut / PinIn、会话钉 / 解钉、推送等结构变动前置取消 + 解钉；EditMode 1（行里）、2、3、5（行里）、10、11。
- **M2 行根**：托住（两个排版组）、`Carry` 的托住分支、锚点跳过、`SnapHome` 重新排版；EditMode 1（行根）、5（行根）、6、7、8。
- **M3 结算与收尾**：视口外不飞、回收前收尾；EditMode 4；PlayMode 12。
- **M4 手势**：滚动交给滚动容器；EditMode 9。
- **M5 lint + 文档**：删 `PUI-DRAG-VIRTUAL`、lint 测试、SKILL / reference / 旧 spec 指针。

## 13. 实施记录（2026-12-12）

分支 `feat/virtual-list-drag`，提交依次：spec / plan → M1 钉住 → M2 行根 → M3 结算与收尾 → M4 手势 → M5 lint + 文档 → 补测缩放 → 本记录。

### 偏差

1. **解钉时机**是 M1 实施时定下的：`Finish` 先清空会话状态、再解钉、再发 `OnEnd`（§5.2 已随 M1 的提交改写）。停放经过的回调看到的是空闲会话，
   宿主在 `OnEnd` 里补推看到的是普通列表。
2. **只移动的飞行不再写回缩放**（`SettleFlight.Flight.Morph`）：`Complete` 只在飞行自己补间缩放（`fromScale`）时写 `ScaleTo`。
   原来飞回（只移动）起飞时记下的缩放是外观还长着时的 1.03；外观缩回之后、落地之前把这段飞行补完 —— 回收这一行（§5.6），或者再次拿起它
   （`Begin` 先补完上一段飞行）—— 都把 1.03 写回去；后一种还被 `LiftLook.Apply` 记成卡片本来的缩放，卡片从此停在 1.03。后一种在普通列表里
   也有，是 drag-drop 原有的问题，这里一起修了。两条 PlayMode 测试钉住（`DragDropVirtualPlayTests`、`DragDropPlayTests`），去掉修复两条都红。
3. **`LiftLook` 记下正在缩放的外观**（静态列表，`[NoAutoStaticsCleanup]`，`SubsystemRegistration` 时清空）：§5.6 的 `LiftLook.SettleUnder`
   要用，§7 的实现地图里没列。
4. **滚动交接的附带效果**（§5.7）：`pointerDrag` 改指滚动容器之后，输入模块（新旧两个一样）在开始拖动的那一帧对按下的对象发 `pointerUp`、
   取消点击资格 —— 与从任何按钮上开始的滚动相同。行根是 `<Btn>` 的拖源滚动时不再保持按下态，抬手也不再点击。这一条是读两个模块的源码得出的；
   EditMode 测试手喂事件，只断言了 `pointerDrag` 的交接与列表确实滚动。
5. **PlayMode 的等待条件**：要落在「外观缩回之后、落地之前」，得等外观的补间真正结束（`LiftLook.EasingCount == 0`），不能等缩放接近 1 ——
   补间没结束时，回收或再次拿起会先把它补完、写回它自己的终点缩放，正好盖住要测的问题（第一版测试因此在去掉修复后仍然绿）。
   虚拟列表那条的飞行设成 0.5s，让这段时间足够宽。

### 回归

在宿主工程中跑通：

- `PromptUGUI.Tests.EditMode` 全量 6282 条全绿。
- `PromptUGUI.Tests.EditorOnly` 510 条，红 1 条：`UIPreviewResolverTests.Resolve_AnAbsolutePathOnDisk_IsReadFromDisk_AndKeyedByItsAssetPath`
  —— 夹具写的是 Windows 风格的 `C:/proj`，在 Linux 编辑器上不算绝对路径，与本分支无关。
- `PromptUGUI.Tests.PlayMode` 374 条，红 2 条：`I18nFontSwapTests` 的两条 —— 宿主工程自带的 settings 资产先于测试建的实例被
  `PromptUGUISettings.Instance` 找到；切回 `main` 单独跑这两条，同样红。之后补的一条（`DragDropPlayTests`）与拖放的两个 PlayMode 类一起 13 条全绿。
- `dotnet format --verify-no-changes --severity warn` 干净；UIXmlLint 过 `Runtime/Resources/`、`Samples~/`，`drag-drop.md` 里新加的例子单独过了 lint。
- 只跑了测试，还没有在真实界面里试拖。
