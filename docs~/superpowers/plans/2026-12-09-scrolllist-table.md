# 计划：`<ScrollList>` 表格模式

- spec：`docs~/superpowers/specs/2026-12-09-scrolllist-table-design.md`（§12 已定）
- 分支：`feat/scrolllist-table`（一个 PR，按任务分步提交）
- 测试：Unity MCP 在宿主实例里跑（`run_tests`，`test_names` / `group_names` 写全限定名；`summary.total` 为 0 = 没跑）。改 `.cs` 后
  `refresh_unity`（新文件用 `scope="all"`）→ 等编译完（console 里没有 `error CS`）→ 再跑。Red 先行：新用例先跑一遍看它红。
- 约定：spec 编号（§x / TBL-Dx）写进代码注释与提交信息；宿主工程的任何具体内容不进仓库（AGENTS.md）。
- 与 spec §14 的出入：基准放到最后（Task 10），对照组与表格在同一时段交替量，比先量对照、隔几小时再量表格可比。

## Task 0　文档

- spec 状态改「已定」（§12 全部采纳；§13-4 `headerHeight` 默认 32 保留；§13-5 排序后回顶先不做开关），写本计划。
- 提交：`docs: spec + plan — ScrollList table mode`

## Task 1　列几何（纯数学）

- 新 `Runtime/Controls/Internal/TableLayoutModel.cs`（spec §5.1）：输入各列 `(width, grow, hidden)`、`frozen`、可用宽 `A`；输出每列
  `(frozen?, x, width)`、`F`、`S`、`MaxOffset`。纯 C#，不碰 Unity 类型以外的东西（`Mathf` 也不用）。
- 新 `Tests/EditMode/Controls/TableLayoutModelTests.cs`（先红）：spec §8 的模型用例。
- 提交：`feat(scrolllist): table column geometry — TableLayoutModel`

## Task 2　排序（纯逻辑）

- 新 `Runtime/Controls/SortDirection.cs`（`SortDirection`、`ListSort`，公开类型）与 `Runtime/Controls/Internal/ListSorter.cs`（spec §5.7）：
  取值函数表（`Register<T, TValue>`，记 `T`）、当前状态、`Toggle(cell, first)` / `Set` / `Clear`、`Apply<T>(items, buffer)` 稳定排序（排下标）、
  `T` 不符抛 `InvalidOperationException`、没注册的列返回原顺序并报告一次、`OnChanged`（`ReactiveProperty<ListSort>`，去重）。
- 新 `Tests/EditMode/Controls/ListSorterTests.cs`（先红）：spec §8 的排序用例。
- 提交：`feat(scrolllist): stable column sort — ListSorter`

## Task 3　`<Column>` 控件

- `Control.ApplyCommon`：解析出 `SizeSpec` 后调一个新的虚方法 `OnDeclaredSize(SizeSpec)`（缺省空），`Column` 拿它记声明的列宽。
- `PuiButton.SetOn(bool)`（内部）：把「持续选中」交给 `StateBroadcaster.SetOn`，静止时广播 `Selected`。
- 新 `Runtime/Controls/Column.cs`：`PuiButton` + 底图（同 `Btn`）；文字（`text` / `font` / `fontSize` / `textColor`）与 `align`；默认箭头
  （`SpriteCaret`，升序转 180°，文字区让出它的宽；`sort="none"` 不建）；`cell` / `sort`；外观 `color` / `sprite` / `tint` / `selectedSprite` /
  `hover|pressed|selected|disabled` 的 `Color` / `Modulate`（`StateTintInstaller`，selected 走 `selectedBase` + `SetSelected`）；默认置灰；
  `OnClick` / `OnState`；sfx（`click` / `deny`）；`SetSortState(sorted, direction)`（内部，列表调）；几何由宿主写（`GetDefaultAnchor` 左上、
  不参与布局组）。注册：`BuiltinPrimitives` 加 `Column`（`defaultTextAttr: "text"`）、`BuiltinTags` 加 `Column`。
- 新 `Tests/EditMode/Controls/ColumnTests.cs`（先红）：文字与对齐、声明宽、箭头的有无 / 方向 / 让宽、`SetSortState` 驱动 selected（`OnState`
  出 `Selected`、`selectedColor` 上底图）、点击、`interactable="false"` 不发点击。
- 提交：`feat(column): the <Column> header cell`

## Task 4　表格结构：表头、行的改造

- `ScreenInstantiator`：`PreConfigureContent` 多传「子节点里有 `<Column>`」；`<Column>` 子节点建在列表的 `ColumnHost` 下并 `AdoptColumn`
  （同 `<Scrollbar>`）；不在 `<ScrollList>` 下的 `<Column>` 运行时 `WarnOnce(PUI-TABLE-OUTSIDE)`。
- 新 `Runtime/Controls/Internal/ScrollListTable.cs`：建 `Header` / `HeaderStrip`（RectMask2D）/ `HeaderInner`；认领列；`PrepareRow`（行根上挂
  `TableRowMarker`，在 `ChildHostTransform` 下建 `Strip`（RectMask2D）/ `Inner` 与每列一个 slot，按 `cell` 找行根的直接子节点并挪进 slot）；
  `Relayout()`（读列 → 模型 → 摆表头与每个已实现 / 停放的行，版本号让停放的行回来时补摆）；Viewport 的上沿让出表头。
- `ScrollList`：表格模式定型；`AdoptColumn` / `ColumnHost` / `Columns`；工厂出行后（`Rebuild` / `TakeRow`）与静态行收集后调 `PrepareRow`；
  静态收集跳过 `Column`；`OnAfterApply` 与 `OnScrollLateUpdate`（行宽变了）里 `Relayout`；`Dispose`。
- 新 `Tests/EditMode/Controls/ScrollListTableTests.cs`（先红）：spec §8 的 1、2、7。
- 提交：`feat(scrolllist): table mode — header row and cells moved into column slots`

## Task 5　横向滚动与滚动条

- `ScrollListTable`：`HScroll`（`PuiScrollRect`，只开横轴，没有 Graphic）+ `HContent`（宽 `S`）；`onValueChanged` 把偏移写给 `HeaderInner` 与
  已实现行的 `Inner`；新进窗口 / 取回的行在 bind 前写当前偏移；宽度变了夹取偏移（`ShiftContent`）。
- `PuiScrollRect`：`AxisPartner`（表格模式下的横向 ScrollRect）；`OnInitializePotentialDrag` 两边都转；`OnBeginDrag` 按「当前 − 按下」的主方向
  锁轴（没有横向范围一律竖、没有竖向范围一律横），横的那一次 `OnBeginDrag` / `OnDrag` / `OnEndDrag` 转给它、`IsDragging` 保持 false；
  `OnScroll`：`|delta.x| > |delta.y|` 原样转给它，按住 Shift 时把 `delta.y` 当横向转给它（Input System / 旧 Input 两种读法）。
- `<Scrollbar axis>`：新属性，变了通知宿主；`IScrollbarHost` 加 `ScrollbarInsets(bar)`（沿轴两端的缩进），`Scrollbar.ApplyGeometry` 读它；
  `Dropdown` 回零。`ScrollList` 表格模式下认领两根（竖 / 横，按 `axis`；没写 `axis` = 竖），缺哪根建默认的；两个 ScrollRect 一律
  `AutoHide`，非 `overlay` 的条显示时由列表让位（Viewport / `Header` / `HScroll` 的右边与下边），显隐变化在 tick 里重摆。
- `ScrollListTableTests` 补：spec §8 的 3、4、5、8。
- 提交：`feat(scrolllist): table mode — horizontal scrolling, axis lock and the second scrollbar`

## Task 6　排序接进列表

- `ScrollList`：`SortKey` / `SortBy(cell)` / `SortBy(cell, direction)` / `ClearSort` / `Sort` / `OnSortChanged`；推送时先排再交给 binding
  （`ItemBinding` 留宿主推来的原顺序）；排序变了按原顺序重推 + `ScrollToStart()`；`sortBy` 属性 + 运行期独占（`BuiltinPrimitives` 注册
  `runtimeStateAttr: "sortBy"`，`PeekRuntimeState` = `cell:dir` / 空串）；点表头 = `SortBy(cell)`（`sort="none"` / 不可交互的列不排）；
  每次变化把状态推给各列（`SetSortState`）。
- `ScrollListTableTests` 补：spec §8 的 6、10；另加普通列表（非表格）用 `SortBy` 排序的用例。
- 提交：`feat(scrolllist): sort by column — SortKey, SortBy, header clicks`

## Task 7　`<Show on="sort-*">` 与 `<Trigger>` / `<Animation>`

- `TriggerSpec`：`SortAsc` / `SortDesc` / `SortNone`（含 `@id`）；`TriggerSourceResolver.FindColumn`（最近的祖先 `<Column>`，或按 id）；
  `Show`：登记式（同 `ready` / `cooling`）；`Trigger`：进入该方向时触发；`StateTriggerRules` 认这三个值；`Column`：写了 `sort-*` 的 `<Show>`
  就不建默认箭头。
- 新 `Tests/EditMode/Controls/ColumnSortShowTests.cs`（先红）。
- 提交：`feat(column): sort-asc / sort-desc / sort-none states for <Show> and <Animation>`

## Task 8　lint、i18n、XSD、字号下限、音效

- 新 `Runtime/Core/Lint/TableRules.cs`（spec §4.3），接进 `IRWalker`（raw 遍与展开遍）与运行时（`ScreenInstantiator` 的 `WarnOnce` 路径）；
  `ScrollbarRules` 加 `PUI-SCROLLBAR-AXIS`；`StateTriggerRules` / `SfxRules`（`Column`: `click` / `deny`）/ `FontFloorRules`（`Column` 默认字号）/
  `GradientStopRules`（`textColor`）补 `Column`；`Editor/I18n/XmlStringScanner.TextHostingTags` 加 `Column`；XSD 核对。
- 新 `Tests/EditMode/Lint/TableRulesTests.cs`（先红）；`FontFloorDefaultsTests`、i18n 提取、XSD 的既有用例按需补一条。
- 提交：`feat(lint): PUI-TABLE-* and PUI-SCROLLBAR-AXIS; <Column> in i18n, font floor, sfx`

## Task 9　PlayMode

- 新 `Tests/PlayMode/Controls/ScrollListTablePlayTests.cs`（spec §8）：横向甩出去有惯性、到头回弹；竖向甩动时每帧新进窗口的行与表头同一偏移；
  斜着拖只动起手方向的轴。
- 提交：`test(scrolllist): table mode in Play mode — fling, elastic, axis lock`

## Task 10　基准

- 新 `Tests/PlayMode/Perf/ScrollListTableBenchmark.cs`（`[Explicit]`，按全名跑，同 `ScreenOpenBenchmark`）：8 列、1000 行、冻结 1 列；
  对照组 = 同样数据的虚拟列表、一行一个 `<HStack>`。量首推、重推、点表头排序、横向滚动一帧、竖向滚动一行、可见 20 行时的批次数；
  两组交替两轮取中位数。数字写进 spec 的实施记录。
- 提交：`test(perf): table benchmark against a plain virtual list`

## Task 11　SKILL、文档、演示

- spec §9 的全部文件（英文）；`AGENTS.md` 路由表。
- 演示（spec §10）：`Samples~/CommonControls` 加「表格」页；`Samples~` 不在宿主的编译范围里，runner 临时拷进宿主工程编一次再删。改完跑 UIXmlLint。
- spec 末尾写实施记录（偏差、基准、回归）。
- 提交：`docs(skill): table mode`、`feat(samples): table page`、`docs: table mode — implementation record`

## Task 12　回归

- `PromptUGUI.Tests.EditMode`（已知红：`ClipRectRenderTests.Every_shader_honours_the_masks_softness`，main 上同样红）、
  `PromptUGUI.Tests.EditorOnly`（`SpriteAtlasSyncerTests` 的共享冲突是 VS Code 占文件，不算）、`PromptUGUI.Tests.PlayMode` 全量；
  `dotnet format --verify-no-changes --severity warn`；改过的 `.ui.xml` 过 UIXmlLint。
- 推送分支、开 PR 之前先问作者。
