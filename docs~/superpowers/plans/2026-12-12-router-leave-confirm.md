# 路由页的离开前确认 Implementation Plan

> **For agentic workers:** 按 Task 顺序执行，步骤用 checkbox（`- [x]`）跟踪。每个 Task Red 先行：先写失败的测试、跑一遍确认红，再实现到绿。
> 设计依据：`docs~/superpowers/specs/2026-12-12-router-leave-confirm-design.md`（下称 spec，§ / P / RLC-D 编号都指它）。
> 2026-12-12：spec 提交后作者要求开始实现 —— §11 的 RLC-D1…D9 按推荐实施。

## Context

路由页（Page / Modal）可以登记 `confirmLeave`：要把它从链上拿掉的导航先等它回答；「不走」静默结束。问的期间来的普通导航丢弃，
`confirmLeave: false` 不问并作废进行中的询问，`TryOpen` / `TryNavigate` 交出结局，每个请求按自己的结果结算。

**Architecture：**
- **请求对象**：`Open` / `TryOpen` 各建一个 `NavRequest`（目标、query、`confirmLeave`、`Awaitable` 或 `Awaitable<RouteOutcome>` 的完成源、
  结局 / 异常）。待办槽 `_pending`、在跑的 `_current`、待结算表 `_toSettle` 取代今天共享的 `_waiters`；pump 空闲时逐个按自己的结果结算，
  `AbandonPump` 结算全部（`Reset`：在跑的、待办的记 `Superseded`；拆除：OCE）。
- **询问**：`Reconcile` 在校验之后、移出 `_chain` 之前，对 `_chain[k..]` 里的登记页自顶向下 `Ask`；`Ask` 持有 `_askCts`（非 null 即询问期），
  每个回答用 `AwaitableCompletionSource<Answer>` 与 `_askCts` 的取消赛跑，另起观察者把回调的 `Awaitable` 等完。答完回到校验（重算 `k`、
  只问新出现的登记页）；问过的导航先 `EnsureLoaded` 目标链再拆。
- **询问期**：`Submit` 见 `_askCts != null` —— 普通请求立即 `Dropped`；`confirmLeave: false` 先进 `_pending` 再作废询问（取消会内联
  恢复 pump）。`AbandonPump` 先推进 epoch、再作废询问。
- **教程**：`t.Navigate` 走 `confirmLeave: false`。

**Tech Stack：** Unity 6 / C# 9；`Awaitable` / `AwaitableCompletionSource`（不用 Task，WebGL）；NUnit EditMode + Input System 的
`InputTestFixture`（PlayMode 一条）。

**实现中要守的事实**（spec §10，6000.7 实测）：主线程上 `AwaitableCompletionSource.SetResult` 内联运行续体；不经 `await` 返回的
`async Awaitable<bool>` 返回时已完成、`await` 它内联继续；`Awaitable` 池化、只能等一次。测试里挂起的闸门要在测试内放掉
（`DocumentCache` 的 in-flight 不随 `ResetForTests` 清）。

---

## Task 0：spec 与 plan

- [x] spec 状态改为「实施中」、写明决策按推荐；本 plan 落盘；提交。

## Task 1（RLC-D7 + 结局 API）：请求对象、按请求结算、`TryOpen` / `TryNavigate`

把 spec §15 的里程碑 2 与 6 的 API 部分提前合并：后面所有 Task 的测试都要读结局。

**Files:** `Runtime/Application/UI.Router.Reconcile.cs`、`Runtime/Application/Router/RouteNode.cs`（`RouteOutcome`）；
新 `Tests/EditMode/Router/RouterSettlementTests.cs`。

- [ ] Red（加载闸门，`RouterStaleActivationTests` 的做法）：
  - R 加载中、A 进待办、B 顶掉 A、B 是未注册路由（抛 `RouteException`）→ 放闸：A 正常完成（今天拿到 B 的异常）、`TryOpen` 版得 `Superseded`；
  - A 加载中（闸门之后以异常结束）、B 进待办 → A 失败、B 成功：A 抛 A 的异常（今天正常完成）、B 正常完成；
  - `TryOpen` 正常到达 → `Arrived`；同一条链再开 → `Arrived`；`TryNavigate` 同；
  - 加载中 `Router.Reset()`：在跑的 `TryOpen` 得 `Superseded`、`Open` 正常完成；`UI.UnloadAll()`：都抛 `OperationCanceledException`；
  - `Reset` 时已经到达、等 pump 结束的请求得 `Arrived`。
- [ ] Green：`NavRequest`；`Submit`（latest-wins 时旧的记 `Superseded` 进 `_toSettle`）；`Pump` 记 `_current`、结局 / 异常写回请求；
  `AbandonPump(cancel)` 先推进 epoch、再收齐 `_toSettle` / `_current` / `_pending` 结算；`Open` / `Navigate` / `Back` 经 `Submit`；新增
  `TryOpen` / `TryNavigate`、`RouteOutcome`。签名暂不加 `confirmLeave`（Task 2 加）。
- [ ] 回归：`Router*Tests`、`EscapeChainTests`、`Tutorial*Tests`、`HandleLinkTests`、`CloseReliabilityTests`；`dotnet format`；提交。

## Task 2：`confirmLeave` 登记与询问

**Files:** `Runtime/Application/UI.Router.cs`（`Map`）、`Runtime/Application/Router/RouteNode.cs`（`RouteLeaveConfirm`、`RouteNode.ConfirmLeave`）、
`Runtime/Application/UI.Router.Reconcile.cs`；新 `Tests/EditMode/Router/RouterLeaveConfirmTests.cs`。

- [ ] Red（回答闸门 = `AwaitableCompletionSource<bool>`；对话框用 `MessageBox.XmlSrc` 指向假文档，`EscapeChainTests` 的做法）：
  - 同步作答：回调直接返回 true / false → `Open` 返回时链已变 / 未变；
  - 「走」：`[home, editor*]` → `Open("shop", q)`：回调收到 editor 的 `IScreen`、`to == "shop"`；答之前链不变、`Changed` 不触发；答后
    `[home, shop]`、shop 的 `onEnter` 收到 q；
  - 「不走」：链、屏不变；之前开着的 ad-hoc 对话框、运行中的 Prompt 都在；`Open` 正常完成、`TryOpen` 得 `Declined`；`Changed` 不触发；
  - 触发面：`Back()`、`Open(兄弟)`、`Open(祖先)`、`Navigate(url)`、routed Modal 上的 Esc（`EscapeChain.Dispatch`，按键被消费）都问；
    `[home, editor*, palette]` 从 palette 跳 shop 也问 editor；
  - 不问：打开 editor 的子页、子页之间切换、同一条链换 query、从子页 `Back()` 回 editor、`Reset()`；未注册的目标先抛 `RouteException`、不问；
  - 多页：`[home, a*, b*]` 跳别处 → 先 b 后 a；b「不走」时 a 不被问；都「走」才导航；
  - 回调抛异常（同步抛、`async` 里抛）：不导航、`LogAssert` 一条错误、`Open` 抛它；对话框被 `UI.Modal.CloseAll()` 关掉（OCE）→ 按「不走」、
    不记错误；回调返回 null → 当异常；
  - 复查：询问中 Prompt 自己出栈 → 答「走」后按新链 reconcile。
- [ ] Green：`RouteLeaveConfirm` 委托、`Map(..., confirmLeave)`；`Reconcile` 的校验-询问循环（`PagesToAsk` 自顶向下、`approved` 集合）；
  `Ask` / 赛跑 / 观察者；错误日志（`[PromptUGUI]` 前缀，页面根作 context，与 Prompt 失败的日志同一写法）。
- [ ] 回归同 Task 1；`dotnet format`；提交。

## Task 3：询问期间（RLC-D1、RLC-D4、RLC-D9）

**Files:** `Runtime/Application/UI.Router.cs` / `UI.Router.Reconcile.cs`（`confirmLeave` 参数、`Submit` 的询问期分支、`AbandonPump` 作废询问）；
`RouterLeaveConfirmTests.cs`。

- [ ] Red：
  - 询问中普通 `Open` / `Navigate` / `Back`：立即完成、`TryOpen` 得 `Dropped`；答「走」落在原目标；答「不走」后不再问第二次；
  - 询问中 Esc 落到第 5 行（链顶 routed Modal、确认框还没出来）：`Back()` 被丢弃、按键被消费；
  - `confirmLeave: false`：无询问时不调用回调；询问中到来 → `ct` 被取消、被问的请求 `Superseded`、到达自己的目标、回调之后的回答无效；
    回调没传 `ct` 时留下的 `MessageBox` 被 §3.3 的清理关掉；
  - 询问中 `Reset()`：`ct` 被取消、请求 `Superseded`、之后的导航正常（不被丢弃）；询问中 `UI.UnloadAll()`：await 抛 OCE、`ct` 被取消；
  - 回调里 `await UI.Router.Open(...)`：立即返回（`Dropped`）、不死锁；回调里 `TryOpen(..., confirmLeave: false)`：作废自己的询问并到达；
  - 加载期间（非询问期）`confirmLeave: false` 的请求照样被后来的普通请求顶掉（RLC-D9）。
- [ ] Green：`Open` / `Navigate` / `Back` / `TryOpen` / `TryNavigate` 加 `bool confirmLeave = true`；`Submit` 的询问期分支；`VoidAsk`；
  `AbandonPump` 在推进 epoch 之后作废询问。
- [ ] 回归；`dotnet format`；提交。

## Task 4（RLC-D6）：问过的导航先加载、再拆

**Files:** `UI.Router.Reconcile.cs`；`RouterLeaveConfirmTests.cs`。

- [ ] Red：答「走」、目标首次加载失败（闸门以异常结束）→ 异常交给 await 方，原链、原页都在；答「走」、加载中 `Reset()` → `Superseded`、什么都没开；
  没问过的导航时序不变（既有 `RouterStaleActivationTests` 兜住）。
- [ ] Green：询问通过后 `EnsureLoaded` 目标链 `k` 之后的每个 Page / Modal（每次之后查 epoch），再回到校验一次。
- [ ] 回归；`dotnet format`；提交。

## Task 5：教程

**Files:** `Runtime/Application/Tutorial/TutorialFlow.cs`；`Tests/EditMode/Tutorial/TutorialRunTests.cs` 或 `TutorialBetweenStepsTests.cs`。

- [ ] Red：登记页上 `t.Navigate`：不调用回调、到达目标、挡输入解除；询问中 `t.Navigate`：作废询问并到达。
- [ ] Green：`UI.Router.Open(name, query, confirmLeave: false)`。
- [ ] 回归；提交。

## Task 6：PlayMode 验证（spec §10 待验证项）

**Files:** 新 `Tests/PlayMode/RouterLeaveConfirmPlayTests.cs`（`InputTestFixture`，只加键盘、不碰 EventSystem）。

- [ ] 真实 Esc：链顶 routed Modal、`confirmLeave` 同步弹出 `MessageBox` → 下一帧对话框在、没有 Input System 断言；再按 Esc → 对话框答取消 →
  「不走」、链不变；再来一次、答「走」（点 Yes 的 `Btn`）→ 回到父页。
- [ ] 跑通即可；若出现断言，回到 spec 补设计（推迟到下一帧问之类）再改。提交。

## Task 7：文档与回归

- [ ] `scripting-promptugui-csharp/SKILL.md`（英文）：Registration 的 `confirmLeave`；新 **Leave confirmation** 小节；Navigation API 的
  `confirmLeave` / `TryOpen` / `TryNavigate` / `RouteOutcome` / 按请求结算；Navigation guards 的示例与先后；Escape 表第 5 行；Tutorial 的 `t.Navigate`；
  速查表 ROUTER 区。
- [ ] `2026-06-09-router-navigation-design.md` §3.5 加更正，指向本 spec §8。
- [ ] 全量：EditMode、EditorOnly、PlayMode（不与 `dotnet format` 同时跑）；`dotnet format --verify-no-changes --severity warn`。
- [ ] spec 状态改「已实施」+ 实施记录（与正文的出入、回归结果）；提交。
