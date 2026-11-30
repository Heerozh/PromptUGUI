# 计划：`<ScrollList virtualize columns>` 网格虚拟化

- spec：`docs~/superpowers/specs/2026-11-30-scrolllist-grid-virtualization-design.md`（§12 已定）
- 分支：`feat/scrolllist-grid-virtualization`（一个 PR，按任务分步提交）
- 测试：Unity MCP 在宿主实例里跑（`run_tests`，`test_names` / `group_names` 写全限定名；`summary.total` 为 0 = 没跑）。每次改 `.cs` 后
  `refresh_unity` → 等编译完（看 console 的 `error CS`）→ 再跑。Red 先行：新用例先跑一遍看它红。
- 约定：spec 编号（§x / GRID-Dx）写进代码注释与提交信息；宿主工程的任何具体内容不进仓库（AGENTS.md）。

## Task 0　文档

- spec 状态改「已定」，写本计划。
- 提交：`docs: spec + plan — ScrollList grid virtualization`

## Task 1　M0 基准（对照）

- 新 `Tests/Perf/ScrollListVirtualGridBenchmark.cs`（`[Explicit, Category("Perf")]`，同 `ScrollListVirtualBenchmark` 的结构）：
  卡片形状的格子模板 `Card`（`Btn` 根 + 十来个带圆角 / 描边 / 发光的 `Frame` + 一个 `Icon` + 三个 `Text`），列表 270×360、C = 4、
  `cellSize="60x80"`、`spacing="4"`。每个 N 测三项，各取中位数：
  1. **open**：首次推送 + `Canvas.ForceUpdateCanvases()`（新开的 Screen，每个 N 重来一次）；
  2. **re-push**：同一份数据再推一次 + 列表 tick + 更新画布；
  3. **scroll**：滚动一行（写 `anchoredPosition`）+ tick + 更新画布；
  另记 Content 下的格子数。
- 两个用例：`Plain_grid_open_repush_scroll`（N = 100 / 1000）与 `Virtual_grid_open_repush_scroll`（N = 100 / 1000 / 10000）。
  M0 只跑前者（后者此刻会降级为普通网格）。数字先记在本文末尾的「记录」里，M2 写进 spec 的实施记录。
- 提交：`test(perf): card-grid benchmark — open, re-push, scroll (plain grid baseline)`

## Task 2　网格几何（纯数学）

- 新 `Runtime/Controls/Internal/VirtualGridModel.cs`（spec §5.1）：`SetMetrics(columns, cellHeight, spacing, padTop, padBottom)`、`Reset(count)`、
  `Remap(newCount)`、`Count`、`Total`、`OffsetOf(i)`、`IndexAt(y)`、`TryWindow(top, bottom, out first, out last)`、`Pitch`（余量）；
  静态 `TotalOf(count, columns, cellHeight, spacing, padTop, padBottom)` 与 `RowTop(row, …)` 供布局组共用。
- 新 `Tests/EditMode/Controls/VirtualGridModelTests.cs`（先红）：行数 / 行顶 / 总高（N = 0、末行不满、C > N）；`TryWindow` 按整行切、至少一行、
  落在 padding / 间距 / 末尾之后；`IndexAt`；换列数 / 格高 / 间距；`p` 为 0 不死循环；与 `GridLayoutGroup` 公式一致。
- 新 `Runtime/Controls/Internal/WindowedGridLayoutGroup.cs`（spec §5.3）：`SetWindow(firstIndex, itemCount)` / `ClearWindow()`；窗口化时
  `CalculateLayoutInputVertical` 给整个网格的总高、`SetLayoutHorizontal` / `SetLayoutVertical` 按「兄弟序 k → 第 FirstIndex + k 项的格位」放
  （跳过未激活与 `ignoreLayout` 的子节点、它们的格位空着），未窗口化时完全走基类；6000.7 的 `SetLayoutInputForAxis` 两种调用。
- 新 `Tests/EditMode/Controls/WindowedGridLayoutGroupTests.cs`（先红，裸 RectTransform 搭）：未窗口化 = `GridLayoutGroup`；窗口化时
  Content 高 = 整个网格、第 k 个子节点在第 FirstIndex + k 项的格位、隐藏的子节点留空位；换 `constraintCount` 后位置立刻按新列数。
- 提交：`feat(scrolllist): grid window geometry — VirtualGridModel, WindowedGridLayoutGroup`

## Task 3　虚拟网格接进 `ScrollList`

- `PreConfigureContent`：`_virtual = _virtualAsked && direction != "horizontal"`；另记 `_virtualGrid = _virtual && columns ≥ 1`（实例化时定型，GRID-D5）。
  只有横向才 `WarnOnce(…-LAYOUT)`。
- `ApplyLayoutMode`：虚拟网格选 `WindowedGridLayoutGroup`（它是 `GridLayoutGroup`，下面的网格配置与 `ApplyGroupMetrics` 照旧生效）。
- `Columns` setter（spec §5.7）：虚拟网格收正列数、拒 `0`；虚拟单列照旧拒 `≥ 1`。两种拒绝都 `WarnOnce(…-LAYOUT)`，措辞分开。
- 几何：`Sync` / `CaptureAnchor` / `TargetScroll` / `ResolveScroll` / `SeedIndex` / `VirtualPush` / `Remap` 经一个按形态取的几何入口
  （单列 = `VirtualLayoutModel`，网格 = `VirtualGridModel`）。网格同步：从活的 `WindowedGridLayoutGroup` 读 `constraintCount` / `cellSize.y` /
  `spacing.y` / `padding`；不种子、不 `MeasureWindow`、一轮定型；余量 = 行距；每轮把 `(first, ItemCount)` 交给组。空列表 `SetWindow(0, 0)`。
- `WindowSync`：视口变宽、`RealizedRowsChanged` 只对单列；`OnAfterApply` 网格只置 pending（不 `InvalidateAll` / `_remeasure`）。
- `Reconcile`：网格模式下要 bind 的格子尺寸不等于 `cellSize` 就先 `SetSizeWithCurrentAnchors`（spec §5.6）；bind 之后藏起来的格子
  `WarnOnce("hidden-row", …)`，措辞「隐藏的格子留空位」。
- `EnsurePool`：网格放禁用的 `GridLayoutGroup`（spec §5.5）。
- 新 `Tests/EditMode/Controls/ScrollListVirtualGridTests.cs`（先红）：spec §8 的 1–13。
- 改期望的既有用例：`ScrollListVirtualModeTests.Virtualize_with_columns_falls_back_to_the_grid_and_warns` → 是虚拟网格、不警告；
  新增「虚拟网格的 columns 变体改成 0 被忽略」。跑 `ScrollListVirtualTests` / `ScrollListVirtualModeTests` / `ScrollListKeyedTests` /
  `ScrollListGridTests` / `ScrollListReuseTests` / `ScrollListScrollApiTests` / `ScrollListScrollIntoViewTests` 回归。
- 提交：`feat(scrolllist): virtualize="true" on a grid — only the rows near the viewport exist`

## Task 4　非虚拟网格也在 bind 前套 `cellSize`

- `Rebuild`：网格模式下 bind 前把尺寸不等于 `cellSize` 的行设成 `cellSize`（GRID-D6）。
- `ScrollListGridTests` 加用例（先红）：首推 bind 回调里读到的行尺寸 = `cellSize`；追加的新行同样。
- 提交：`fix(scrolllist): a grid's cells are cellSize-sized when they are bound`

## Task 5　PlayMode

- `ScrollListVirtualPlayTests` 加：惯性甩过 1000 项的网格每一帧窗口盖满视口；拖动中带 key 推送（重排），手指下那一项不跳。
- 提交：并入 Task 3 或单独 `test(scrolllist): virtual grid fling and push-while-dragging (play mode)`

## Task 6　M2 lint

- `ScrollListRules.CheckVirtualize`：LAYOUT 条件改为横向或网格 / 单列混用（spec §4.3），措辞同步；`ScrollListVirtualRulesTests` 改期望并补用例。
- 提交：`feat(lint): PUI-SCROLL-VIRTUAL-LAYOUT lets a grid be virtual; mixing grid and column across variants is the error`

## Task 7　SKILL / 文档

- `authoring-promptugui-xml/reference/virtualize.md`、主 `SKILL.md`（属性表、速查、lint 表）、`scripting-promptugui-csharp/SKILL.md`、`AGENTS.md`（spec §9）。
- 提交：`docs(skills): virtual grids — virtualize with columns`

## Task 8　演示

- `Samples~/CommonControls`：第 6 个页签「背包」（spec §10）；竖屏页签高 108 → 90；UIXmlLint 过。
- 提交：`feat(samples): bag tab — a 1,000-card virtual grid`

## Task 9　收尾

- 基准跑虚拟网格那一组，数字与实现期偏差写进 spec §15 实施记录；spec 状态改「已实现」。
- 全量回归：`PromptUGUI.Tests.EditMode`、`PromptUGUI.Tests.EditorOnly`（SpriteAtlasSyncer 的间歇红不算）、`PromptUGUI.Tests.PlayMode`。
- 提交：`docs: grid virtualization — implementation record and benchmark`

## 记录

**M0（普通网格对照，`Plain_grid_open_repush_scroll`，EditMode、桌面编辑器，中位数 ms）**：

| N | open | re-push | scroll | 格子数 |
|---|---|---|---|---|
| 100 | 444.4 | 0.66 | 0.05 | 100 |
| 1000 | 9172.9 | 25.75 | 0.43 | 1000 |

- open 随 N 超线性（10 倍项数、约 20 倍时间）：实例化之外，堆越大每次 GC 越贵。
- scroll 只含布局、裁剪与网格重建；渲染期的合批不在 `Canvas.ForceUpdateCanvases()` 里，所以远低于 Play 模式里每帧的 UI 开销。

**Task 9（虚拟网格，`Virtual_grid_open_repush_scroll`，同上条件）**：

| N | open | re-push | scroll | 格子数 |
|---|---|---|---|---|
| 100 | 80.0 | 0.92 | 1.67 | 4（滚过了头，只剩末行） |
| 1000 | 79.9 | 0.64 | 1.66 | 28 |
| 10000 | 82.9 | 2.41 | 1.63 | 28 |

偏差与说明写进 spec §15。各任务的提交见 spec §15 开头。
