# 计划：虚拟列表的行作拖源

- spec：`docs~/superpowers/specs/2026-12-12-virtual-list-drag-design.md`（§10 已定）
- 分支：`feat/virtual-list-drag`（一个 PR，按任务分步提交）
- 测试：Unity MCP 在宿主实例里跑（`run_tests`，`test_names` / `group_names` 写全限定名；`summary.total` 为 0 = 没跑）。改 `.cs` 后
  `refresh_unity`（新文件用 `scope="all"`）→ 等编译完（console 里没有 `error CS`）→ 再跑。Red 先行：新用例先跑一遍看它红。
- 约定：spec 编号（§x / VLD-Dx / VPx）写进代码注释与提交信息；宿主工程的任何具体内容不进仓库（AGENTS.md）。
- 每个任务结束：`dotnet format --verify-no-changes --severity warn`（`.lint/`）干净，相关测试类绿。

## Task 0　文档

- spec 与本计划。
- 提交：`docs: spec + plan — drag sources in virtual list rows`

## Task 1　钉住（spec §5.1 / §5.2 / §5.5，M1）

- 新 `Tests/EditMode/Controls/DragDropVirtualTests.cs`（先红）：虚拟网格（4 列 60×40、间距 4、内边距 4、视口 270×200、400 项、按 key）+ 列表外的落点；
  模板两种（行里的源 / 行根的源），本任务先写行里的：spec §8 的 1、2、3、5、10、11。
- `ScrollList`：
  - 状态 `_pinRow` / `_pinIndex` / `_pinOut` / `_pinPrevIgnore`；`PinRow(RectTransform)`、`UnpinRow(RectTransform)`、`DropPin()`、
    `IsPinnedOut(Transform)`；
  - `Reconcile`：窗口外的钉住行 PinOut（`ignoreLayout` + 留在 Content，不进 `_leaving`）、回窗口 PinIn（还原、表格 `SyncRow`、不重绑）；
  - `IndexOfRowHost` 认窗口外的钉住行；
  - `VirtualPush` 开头、`Sync(bindAll)` 开头：`DragSession.BeforeStructureChange(_content)` + `DropPin()`；`ClearSlots` / `Dispose` /
    `OnBeforeApply` 已有的 `BeforeStructureChange` 之后补 `DropPin()`。
- `DragSession`：`Carry.Pin()`（`Begin` 里、`TakeOut` 之前，最近的列表说了算）、`Carry.Unpin()`（`Finish` 里、撤武装之后）。
- 提交：`feat(drag): pin the source row of a virtual list for the session (spec 2026-12-12 §5.1)`

## Task 2　行根（spec §5.3 / §5.4，M2）

- 测试（先红）：spec §8 的 1（行根，`<Frame>` / `<Btn>`）、5（行根）、6、7、8。
- `WindowedVerticalLayoutGroup` / `WindowedGridLayoutGroup`：`Held` —— 留位置、写尺寸、不写位置（网格跳过；单列存回 + `Leading` 平移跳过）。
- `ScrollList.HoldRow(RectTransform, bool)`（只托钉住的那一行）；`CaptureAnchor` 跳过托住的行；`DropPin` 一并放开托住。
- `DragSession.Carry`：`TakeOut` 遇到钉住的行宿主 → `HoldRow(true)`，不插占位块、不碰 `ignoreLayout`；`PutBack` → `HoldRow(false)` + 重新排版；
  `SnapHome`：在排版流里 → 重新排版取 `Home`，自由父级照旧写回。
- 提交：`feat(drag): a virtual list's row root can be the source — held, not taken out of flow (spec 2026-12-12 §5.3)`

## Task 3　结算与收尾（spec §5.4 / §5.6，M3）

- 测试（先红）：spec §8 的 4（含普通列表）；新 `Tests/PlayMode/Controls/DragDropVirtualPlayTests.cs`：§8 的 12。
- `SettleFlight.FlyFrom`：终点在最近 `<ScrollList>` 视口外（中心）或在窗口外的钉住行里 → 不飞、只降层；`CompleteUnder(Transform)`、`Count`。
- `LiftLook`：在跑的缩放登记（静态列表，`[NoAutoStaticsCleanup]`，SubsystemRegistration 清空）；`SettleUnder(Transform)`。
- `DragSession.BeforeRowRecycled(Transform)`；`ScrollList.Park` / `BindRow` 调它。
- 提交：`feat(drag): no flight to a place scrolled out of view; land a recycled row's flights first (spec 2026-12-12 §5.4, §5.6)`

## Task 4　手势（spec §5.7，M4）

- 测试（先红）：spec §8 的 9。
- `DragSource.Forward`：转发 `beginDrag` 且 `e.pointerDrag` 仍是自己 → 改指接住它的对象。
- 提交：`fix(drag): hand a scroll that starts on a source to the scroller (spec 2026-12-12 §5.7)`

## Task 5　lint 与文档（spec §6 / §9，M5）

- `DragDropRules`：删 `VirtualCode` 与 `CheckContainers` 的虚拟分支；`DragDropRulesTests` 改为「虚拟列表行里 / 行根不报」。
- 文档：`drag-drop.md`、`virtualize.md`、XML `SKILL.md`、C# `SKILL.md`、两份旧 spec 的指针。
- `dotnet run --project .lint/UIXmlLint -- Runtime/Resources/` 与 `Samples~/` 无新增问题。
- 提交：`docs(drag): drag sources in virtual lists; retire PUI-DRAG-VIRTUAL (spec 2026-12-12 §6, §9)`

## Task 6　回归与 PR

- 全量：EditMode（`PromptUGUI.Tests.EditMode`）、`PromptUGUI.Tests.EditorOnly`、PlayMode（`PromptUGUI.Tests.PlayMode`）；已知与本分支无关的失败
  在 `main` 上复核后照实写进 PR。
- `dotnet format --verify-no-changes --severity warn` 干净。
- spec 末尾补「实施记录」（与设计的偏差、回归数字）；推分支、开 PR（描述只写与具体工程无关的结论）。
