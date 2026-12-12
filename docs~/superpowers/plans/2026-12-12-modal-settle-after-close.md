# 对话框先收掉、再交答案 Implementation Plan

> **For agentic workers:** 按 Task 顺序执行，步骤用 checkbox（`- [x]`）跟踪。每个 Task Red 先行：先写失败的测试、跑一遍确认红，再实现到绿。
> 设计依据：`docs~/superpowers/specs/2026-12-12-modal-settle-after-close-design.md`（下称 spec，§ / P / R / MSC 编号都指它）。
> 2026-12-12 与作者对齐：spec §11 的 MSC-D1…D9 全部按推荐。

## Context

`UI.Modal` 的每条结算路径都是先结算、后收尾，而结算会内联运行 `await` 之后的代码：续体看到的是收尾之前的状态（P1–P10）。照需求原文直接
改又会撞上 R1–R6。spec 把每条路径统一成「记下 → 收尾 → 结算 → 提升」，并补上排队、层级、拆除时机、导航还原。

**Architecture：**
- `IModalEntry` 拆成**记下**（`Resolved`、释放 token、存答案或异常）与**结算**（`Settle()`，只一次）。`RunBind` 的 `close` 与
  `TryEscape()` 只记下；`MarkCancelled(ex)` 取代 `Cancel(ex)`。
- `UI.Modal.Retire(slot, closeScreen)`：`TakeOff`（出栈、关界面、还原导航、刷新监听、`Restack`）→ finally `Settle` → finally
  `PromoteWaiting`。按钮、Esc、ct、实例化失败、外部关闭都走它。
- `TakeOff` 只处理还在栈上的 slot；出栈的不是栈顶时，焦点不动，把「弹出前焦点」交给上面那层。
- pump：`PrevSelected` 在 `RunBind` 之前记；`RunBind` 之后 slot 不在栈上就跳过导航设置。
- Queued 一律入等待队列尾再 `PromoteWaiting()`；`QueuedCount` 不数已结算的条目。
- `CloseAll`：收集并记下 → 清栈、清队列、放弃 pump → 关界面 → 还原导航 → 逐个结算。`CancelAllForTeardown` 只收集与清空；
  `SettleTornDown()` 在 `UnloadAll` / `ResetForTests` 的末尾结算。
- `UI.Modal.Restack()`：栈上第 i 层 = `SortingOrderBase + Router.RoutedModalCount + i`，上移时关掉它里面的弹层；出栈与 Router 改链后调用。
- `Screen.CompleteClosed`：先 `OnClosed`，再放行等待者。

**Tech Stack：** Unity 6 / C# 9；R3；Input System（PlayMode 的真实按键）。

---

## Task 0：spec 与 plan

- [x] spec 状态改为「决策已对齐」；本 plan 落盘；提交。

## Task 1：记下 / 结算两步，各单项路径改顺序

**Files:** `Runtime/Application/Modals/ModalEntry.cs`、`Runtime/Application/UI.Modal.cs`；新
`Tests/EditMode/Modals/ModalSettleOrderTests.cs`、`Tests/EditMode/Modals/ModalSettleFocusTests.cs`。

- [x] Red：按钮 / Esc 之后的续体里 `IsAnyOpen == false`、`TopScreen == null`，同一续体里页面上的 `Popover.Open` 成功；两层答上层，续体里
  `TopScreen` 是下层、下层的 Esc 监听已启用；连环 `await A; await B` 里 B 的层级 1000、音效 close 先于 open；`InputBox` / `MarkdownBox` /
  `CenteredSlideBox` 各一例；ct 取消栈上的、实例化失败（configure 抛）、外部关闭（`IScreen.CloseAsync()`），续体里都已出栈；收尾抛异常
  （测试钩子）时 `await` 仍返回、排队的仍被提升。
- [x] Red（焦点，`UI.Navigation.Enable()`）：续体设的焦点留住、`ContainmentRoot == null`；连环 B 关掉后焦点回到 A 弹出前的控件；中间一层被
  ct 取消时当前焦点不动、栈顶关掉后回到最初的控件；Bind 里直接 close、configure 里 `CloseAsync()` 时续体设的焦点留住、围栏不指向它。
- [x] Green：`IModalEntry` 改接口；`Retire` / `TakeOff` / `RestoreNavigation`；`CancelEntry`、pump（含 catch）、`TryHandleEscape`、
  `OnScreenClosedOutside` 改走 `Retire`；测试钩子 `OnTakeOffForTests`。
- [x] 回归：EditMode 全量；`dotnet format`；提交。

## Task 2：Queued 不插队；`QueuedCount`

**Files:** `Runtime/Application/UI.Modal.cs`；`ModalSettleOrderTests.cs`。

- [x] Red：A 在屏、X（Queued）在等 —— A 的续体开 Queued Y → 先 X 后 Y；A 的续体开 Popup Z → Z 立刻显示、X 等 Z 关掉；等待中的被 ct
  取消，续体里 `QueuedCount` 不计入它。
- [x] Green：`OpenAsync` 的 Queued 一律入队再 `PromoteWaiting()`；`QueuedCount` 只数未结算的。
- [x] 回归（`ModalQueuedModeTests` 等）；提交。

## Task 3：`CloseAll` 与拆除

**Files:** `Runtime/Application/UI.Modal.cs`、`Runtime/Application/UI.cs`；`ModalSettleOrderTests.cs`、`ModalSettleFocusTests.cs`；
`Tests/EditMode/Modals/ModalTeardownTests.cs`（直接调 `CancelAllForTeardown` 的那条补 `SettleTornDown()`）。

- [x] Red：`CloseAll` 取消的代码里重开对话框，文档已缓存与未缓存（闸门 resolver）两种 —— 新的在栈上、不被取消、能答完关掉；`CloseAll`
  之后 `ContainmentRoot == null`、焦点回到栈底弹出前的控件；`UnloadAll` / `ResetForTests` 时取消的代码里重开对话框 —— 不抛异常、续体运行时
  旧对话框已销毁且 `IsAnyOpen == false`、`UnloadAll` 之后新开的能打开、`TokenRegistrationsForTests == 0`。
- [x] Green：`CloseAll` 收集 → 清空 → 关界面 → 还原导航 → 结算；`CancelAllForTeardown` 收集进 `_tornDown`、围栏置空；
  `SettleTornDown()` 接在 `UnloadAll` / `ResetForTests` 末尾。
- [x] 回归（Modal / Router / 离开确认）；提交。

## Task 4：层级随时重排

**Files:** `Runtime/Application/UI.Modal.cs`、`Runtime/Application/UI.Router.Reconcile.cs`；新
`Tests/EditMode/Modals/ModalRestackTests.cs`。

- [x] Red：`home` 上的对话框被导航到 routed Modal `settings` 取消、续体重开一个 → 它高于 settings、Esc 先到它；同样的路径里它开着的弹层在
  上移时被关；`Router.Reset()` 之后新开的高于留下的（一个、两个 routed Modal 各一例）；栈中间被 ct 取消后新开的高于栈顶。
- [x] Green：`Restack()`；`TakeOff` 里调用；Router 在 `_chain.Add` 之后、`Reset` 清链之后调用（`RemoveRange` 之后紧跟 `CloseAll`、
  拆除之后紧跟对话框拆除、`SelfPop` 只摘 Prompt：都不会留下要挪的对话框）。
- [x] 回归（`RouterLayeringTests`、`EscapeChainTests` 等）；提交。

## Task 5：`Screen.CompleteClosed`

**Files:** `Runtime/Application/Screen.cs`；`Tests/PlayMode/Lifecycle/CloseTransitionPlayTests.cs`（EditMode 里 `CloseAsync()` 当场销毁、
返回已完成的 Awaitable，等待者不经过 `CompleteClosed`，只能在 PlayMode 用带退场的 Screen 测）。

- [x] Red：`await UI.CloseAsync(name)` 的续体里 `UI.ClosingCountForTests == 0`。
- [x] Green：先 `OnClosed`，再放行等待者。提交。

## Task 6：PlayMode

**Files:** 新 `Tests/PlayMode/Modals/ModalSettlePlayTests.cs`。

- [x] 带淡出的对话框：续体里旧对话框 `IsClosing`、`IsAnyOpen == false`，同帧开浮卡成功。
- [x] 真实 Esc 按键（`InputTestFixture`）答 Cancel：续体在按键回调里同帧开浮卡成功。
- [x] PlayMode 全量；提交。

## Task 7：文档、收尾、PR

- [ ] `scripting-promptugui-csharp/SKILL.md`：Modal Behavior（`await` 返回时、Queued FIFO）、Cancelling、configure hook、淡出段措辞。
- [ ] `2026-05-20-modal-layering-design.md` §3.3 / §3.4 加更正指针；spec 状态与实施记录。
- [ ] `dotnet format --verify-no-changes`；EditMode + PlayMode 全量（宿主上已知的 2 个 PlayMode 环境失败不算回归）；提交；开 PR。
