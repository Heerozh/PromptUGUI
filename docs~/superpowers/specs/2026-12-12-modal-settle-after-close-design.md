# 对话框先收掉、再交答案 —— `await` 返回时它已经不在栈上

> 状态：**已实施**（2026-12-12，实施记录见 §16）。§11 的 MSC-D1…D9 全部按推荐。分支 `fix/modal-settle-after-close`，plan 见
> `docs~/superpowers/plans/2026-12-12-modal-settle-after-close.md`。
> 需求：对话框答完（按钮、Esc）时，`ModalEntry` 只记下答案；由 `UI.Modal` 先做完收尾 —— 出栈、关界面、还原导航焦点、刷新 Esc 监听 ——
> 再交答案，最后提升排队的对话框。`await MessageBox.Open(...)` 返回的那一刻，这个对话框已经不在栈上，`IsAnyOpen` 反映的是它下面那一层。
> `CloseAll`、`CancelAllForTeardown`、`OnScreenClosedOutside` 同样先改状态、后统一取消：被取消的代码里新开的对话框，不会被同一次
> `CloseAll` 扫掉。`InputBox` / `MarkdownBox` / `CenteredSlideBox` 都走 `ModalEntry`，一起生效。顺带检查 `Screen.CompleteClosed`。
> 相关：
> `2026-05-14-messagebox-modal-design.md` §4.1（最初的顺序是先 `UI.Close`、再 `SetResult`）、
> `2026-05-20-modal-layering-design.md` §3.3（空闲的定义）、§3.4（Close 规则第 1 步改成了先 resolve —— 本文更正）、
> `2026-11-23-close-reliability-design.md`（外部直接关闭、token 在主线程结算）、
> `2026-12-12-router-leave-confirm-design.md` §10（`AwaitableCompletionSource` 的续体内联运行，实测）、
> `2026-06-09-router-navigation-design.md` §3.3（导航前关掉临时对话框）、`2026-10-01-router-page-layering-design.md`（routed Modal 的层级）、
> `2026-10-19-popover-design.md` §4.3（被盖住时静默拒绝打开）。

## 1. 调研

结算（`TrySetResult` / `TrySetException`）在主线程上**内联**运行续体：结算调用返回之前，`await` 后面的代码已经跑完了它同步的部分
（leave-confirm spec §10 实测；本次 EditMode 探针再次确认）。`UI.Modal` 的每条结算路径都是先结算、后收尾，于是 `await` 之后的代码看到的
是收尾之前的状态。

### 1.1 现状的问题

「探针」= Unity 6000.7 编辑器里的临时 EditMode 测试（已删），按预测通过。

| # | 现象 | 出处 | 核实 |
|---|---|---|---|
| P1 | 答完（按钮 / Esc）之后的代码里，`IsAnyOpen` 仍为 true、`TopScreen` 仍是它。此时开浮卡，`Popover.CanOpen` 判成「被对话框盖住」静默拒绝，只能等一帧 | `ModalEntry.cs:80-81`、`:93-94`；`Popover.cs:486` → `EscapeChain.TopModalOrder()` | 探针 |
| P2 | 手柄 / 键盘导航时，续体里设的焦点被紧接着的 `AfterSlotGone` 改回对话框弹出前记下的那个 | `UI.Modal.cs:278-290` | 静态 |
| P3 | 连环对话框（续体里开下一个；文档已缓存时同步建出）：新的在旧的还在栈上时入栈，层级拿到 1001；旧的出栈后再开一个，也是 1001。新的记下的「弹出前焦点」是旧对话框的按钮，随后被销毁，它关掉后焦点无处可回。音效是新的 `modal.open` 先于旧的 `modal.close` | `UI.Modal.cs:147-166` | 探针（层级）；其余静态 |
| P4 | ct 取消栈上的对话框、实例化失败、外部直接关掉：同样先结算、后出栈 | `UI.Modal.cs:90-91`、`:206-207`、`:268-269` | 静态 |
| P5 | `CloseAll` 取消的代码里新开对话框：文档已缓存时，它同步建出、压栈，随即被 `_stack.Clear()` 丢掉，成了孤儿 —— 界面还在，点按钮 `await` 能返回但界面不关，Esc 不理它，导航围栏留在它身上；文档未缓存时，它进了待实例化，被同一次 `CloseAll` 取消 | `UI.Modal.cs:327-335` | 探针（已缓存）|
| P6 | `CancelAllForTeardown` 遇到同样的续体：`foreach (var slot in _stack)` 抛 `InvalidOperationException`（集合被修改），`UnloadAll` 的后半段（清缓存、清扫 `_open`、清 `_docs`）不再执行 | `UI.Modal.cs:344` | 探针 |
| P7 | `CloseAll` / 拆除不还原导航：`ContainmentRoot` 留在被关的对话框上。内置皮淡出的 0.15 s 里，`EnforceContainment` 每帧把焦点塞进幽灵；幽灵销毁后 `_lastFocused` 是已销毁的按钮，方向导航失效 | `UI.Modal.cs:324-350`；`UI.Navigation.cs:125-146` | 静态 |
| P8 | 层级只在入栈时算一次：中间一层出栈后，新开的与栈顶同号；`Router.Reset()` 关掉 routed Modal、不关临时对话框，之后新开的与留下的同号（关掉一个 routed Modal 时）或更低（关掉多个时） | `UI.Modal.cs:166`；`UI.Router.Reconcile.cs:50-58` | 静态（同号与 P3 同一机制）|
| P9 | 对话框在 Bind / configure 里被同步作答、取消或关掉：pump 之后仍给它设导航围栏和初始焦点；失败路径的 `RemoveSlot` 再跑一次 `AfterSlotGone` | `UI.Modal.cs:177-195`、`:206-207`、`:250-255` | 静态 |
| P10 | 中间一层出栈（ct、外部关闭）：`AfterSlotGone` 照样把焦点设回它弹出前的控件 —— 在仍开着的栈顶对话框**后面**；栈顶记下的「弹出前焦点」在被移走的那层里，随之销毁 | `UI.Modal.cs:278-290` | 静态 |

### 1.2 照需求原文直接改会撞上的

| # | 原文 | 问题 | 本文 |
|---|---|---|---|
| R1 | 交答案，「最后再提升排队的对话框」| 续体运行在「栈空、还没提升」的窗口里，`IsIdle()` 为真：续体里开的 Queued 对话框直接上栈，插到早就在等的前面，违反文档写明的 FIFO。分层 spec §3.3 定义的空闲包括「等待队列空」，代码（`UI.Modal.cs:101-102`）漏了这一条；今天没有这个窗口，所以没暴露 | §5 |
| R2 | `CancelAllForTeardown`「最后统一取消」| 它在 `UnloadAll` / `ResetForTests` 的中途（`UI.cs:1159`、`:1389`），之后还要清对话框文档缓存、清扫 `_open`、清 `_docs`。续体若再开对话框（文档仍在缓存，同步建出），会被随后的清扫销毁；清扫时 `_tearingDown` 挡住了 `OnScreenClosedOutside`（`UI.cs:1032`），于是 slot 留在栈上，`await` 永不返回，`IsAnyOpen` 一直为 true | §4.2 |
| R3 | 新开的对话框「不会被同一次 `CloseAll` 扫掉」| Router 在改链之前调 `CloseAll`（`UI.Router.Reconcile.cs:348`），层级依赖「之后临时栈为空」。留下的对话框按改链前的 routed Modal 数算层级，会与随后激活的 routed Modal 同号（如 `Home` → `Home/Settings`，两者都是 1000），谁画在上面没有保证；Esc（`EscapeChain` 先问临时对话框）和导航围栏却都归它 | §6 |
| R4 | 先收尾、后交答案 | 今天收尾抛异常，最多是栈乱；改后收尾一抛，`await` 永远挂住 | §3 |
| R5 | 同上 | 在 `await` 之后再读对话框控件的代码，行为会随皮肤而变 | §9 |
| R6 | `OnScreenClosedOutside`「先改栈、关界面」| 它由 `Screen.Close()` 第一行的 `LeaveOpen` 触发（`Screen.cs:883`）。结算时那个 Screen 还没封输入、没发 `OnClosing`、没销毁：栈、焦点、Esc 都能先改好，「关界面」在这条路径上做不到先于结算 | MSC-D6 |

## 2. 术语

- **结算**：把答案或取消交给 `await` 方。续体在结算调用里内联运行。
- **记下**：条目置 `Resolved`、释放 token、存下答案或异常，但不结算。`Resolved` 挡住第二次作答，pump 与提升跳过它（原样）。
- **收尾**：出栈 → 关界面（`Screen.Close` 的 Begin：有退场动画的成为幽灵，否则当场销毁）→ 还原导航（§7）→ 刷新 Esc 监听 → 重排层级（§6）。
- **提升**：`PromoteWaiting()` —— 系统空闲时，把等待队列的队首放上栈。

## 3. 总则

1. 每条路径都是**记下 → 收尾 → 结算 → 提升**。结算的那一刻，公开状态 —— `IsAnyOpen`、`QueuedCount`、焦点、Esc 归谁、层级 —— 已经是新的。
2. 结算放在 finally 里，提升放在结算的 finally 里：收尾抛异常，`await` 照样返回，排队的照样出来。
3. 每个条目只结算一次。

## 4. 各路径的新顺序

| 路径 | 今天 | 改后 |
|---|---|---|
| 按钮 / 提交（`Bind` 拿到的 `close`）| 结算 → 出栈、关界面、还原导航 → Esc 监听 → 提升 | 记下 → 收尾 → 结算 → 提升 |
| Esc（`TryHandleEscape`）| 同上 | 请求同意（`TryEscape` 为 true）才记下，之后同上；拒绝仍消费这次按键（原样）|
| ct 取消，在栈上（`CancelEntry`）| 结算 → 出栈 … | 记下 → 收尾 → 结算 → 提升 |
| ct 取消，等待 / 待实例化 / 实例化中 | 结算；条目留在队列里，被跳过之前仍计入 `QueuedCount` | 记下 → 结算（没有收尾）；`QueuedCount` 不再计入（MSC-D8）|
| 实例化失败（建 Screen、Bind、configure 抛异常）| 结算 → 出栈 | 记下 → 收尾（slot 已入栈时）→ 结算；错误日志原样 |
| 外部直接关掉（`OnScreenClosedOutside`）| 结算 → 出栈 → 还原导航 … | 记下 → 出栈、还原导航、Esc 监听、重排 → 结算 → 提升。不再关界面：它正在被关（原样，MSC-D6）|
| `CloseAll` | 逐个「结算 → 关界面」，再清栈、清队列 | §4.1 |
| 拆除（`UnloadAll` / `ResetForTests`）| 逐个结算，再清栈、清队列；之后才清缓存、清扫 `_open` | §4.2 |

### 4.1 `CloseAll`

1. 收集所有未结算的条目 —— 栈（自顶向下）、实例化中、待实例化、等待，与今天的取消顺序相同 —— 逐个记下。
2. 自顶向下关掉栈上每个对话框的界面；清栈、清队列；`AbandonInFlightPump`。
3. 还原导航：围栏置空，焦点回到栈底那层弹出前记下的控件（MSC-D7）。
4. 按收集顺序逐个结算。续体里新开的对话框走一个新 pump（latch 已在第 2 步释放），留在屏上，层级照 §6 —— Router 导航中途的那一次也一样
   （MSC-D3）。续体里再调 `CloseAll`，只收它那一刻屏上的。

### 4.2 拆除

`CancelAllForTeardown` 只做 §4.1 的第 1、2 步（不关界面：由 `_open` 的清扫负责，原样），并把围栏置空（页面一起拆，不还原焦点）。
收集到的条目留到 `UnloadAll` / `ResetForTests` 的**最末尾**才结算（MSC-D5）：续体面对的是拆完的 UI，再开对话框会重新加载文档
（`UnloadAll` 保留 `SourceResolver`）。

Router 的拆除结算（`Router.CancelAllForTeardown` 里的 `SettleAbandoned`）仍在中途（非目标）：它在对话框拆除之前，它的续体开的对话框会被
对话框拆除收走，最后一起结算。

## 5. 排队：Queued 不插队

今天 `IsIdle()` 不看等待队列，而分层 spec §3.3 的空闲包括「等待队列空」。今天两者没有差别：续体运行时旧对话框还在栈上，系统不空闲。
§3 改了顺序以后，续体运行在「栈空、还没提升」的窗口里（R1）。

改法：`OpenAsync` 的 Queued **一律进等待队列尾，再 `PromoteWaiting()`** —— 空闲时它按 FIFO 取队首（MSC-D2）。栈空、队空时行为不变
（立刻显示）。Popup 不受影响：续体里开的 Popup 照旧立刻叠上，排队的等它关掉，与今天相同。

## 6. 层级：随时重排

临时对话框的 `sortingOrder` 今天只在入栈时算一次：`SortingOrderBase + RoutedModalCount + 栈深 - 1`（`UI.Modal.cs:166`）。routed Modal 是
`SortingOrderBase + 它前面的 routed Modal 数`（`UI.Router.Layering.cs:61`）。两者只在计算的那一刻对齐，所以会出现：中间一层出栈后的同号（P8，
连环对话框 P3 是同一机制）、`Router.Reset()` 之后的同号或倒序（P8），以及 §4.1 留下来的对话框与随后激活的 routed Modal 同号（R3）。

新增内部 `UI.Modal.Restack()`：栈上第 i 层设为 `SortingOrderBase + Router.RoutedModalCount + i`，只写变了的 canvas。

- 调用点：入栈；出栈（收尾的一步）；Router 每次改动 `_chain` 之后（`Reconcile` 的 `RemoveRange` / `Add`、`Reset`、`CancelAllForTeardown`、
  `SelfPop`）。
- 某层被**上移**时，关掉它里面开着的弹层（`PopupCloseReason.Covered`）。弹层面板 / 挡板的层级是打开时按宿主算好的（`PopupChain.cs:156-162`），
  宿主上移一档后，挡板与宿主同号。下移不影响弹层。
- pump 入栈前的 `PopupChain.DismissBelow(SortingOrderBase + RoutedModalCount + 栈深)` 与这个公式一致，不动。

## 7. 导航与焦点

- 收尾里的还原导航沿用 `AfterSlotGone`：围栏回到新栈顶或置空，焦点回到这一层弹出前记下的控件。它在结算之前跑，续体设的焦点留得住（P2）。
- 出栈的**不是栈顶**时：围栏不动、当前焦点不动；把它记下的「弹出前焦点」交给它上面那一层 —— 上面那层记的是它里面的控件，马上就没了（P10）。
- `CloseAll`：§4.1 第 3 步（P7）。
- pump：「弹出前焦点」在 `RunBind` **之前**记到 slot 上；`RunBind` 之后 slot 已不在栈上（Bind / configure 里同步作答、取消或关掉了它），
  就跳过设围栏、`ApplyInitialFocus`、刷新监听（P9）。`RemoveSlot` 只处理还在栈上的 slot。

## 8. `Screen.CompleteClosed`

今天先放行 `CloseAsync()` 的等待者，再调 `OnClosed`（`Screen.cs:1018-1024`）。`OnClosed` 只做一件事：把它移出 UI 的 `_closing`。续体里能看出
差别的，只有 `UI.ClosingCountForTests` 和拆除时的快照（对已销毁的 Screen 是空操作）；`OwnerScreenOf` 在 `RootGameObject` 置空后也匹配不到它。
改成先 `OnClosed`、再放行等待者（MSC-D9）：与 §3 一致，几乎不可观察。

## 9. 行为变化与兼容

| 变化 | 影响 |
|---|---|
| `await` 返回时对话框已出栈；界面已开始关 —— 有退场动画的成了幽灵（`IsClosing`），没有的已销毁 | 续体可以马上开浮卡、设焦点、开下一个对话框 |
| `await` 之后再读对话框的控件（`configure` 里存下的 `IScreen`）| 今天能读。改后：没有退场动画的皮和 EditMode 里，`Screen.Get` 抛 `KeyNotFoundException`（`_byId` 已清，`Screen.cs:1077-1082`）；带淡出的内置皮在幽灵期还能读 —— 随皮肤而变。文档写明：额外的输入在点击时或 `configure` 里读，别在 `await` 之后读 |
| 对话框的 `OnClosing`、`<Trigger on="close">`、`modal.close` 音效现在先于续体 | 连环对话框的音效变成先 close、后 open |
| `CloseAll` 取消的代码里新开的对话框留在屏上 | 今天：文档已缓存时成孤儿，未缓存时被扫掉（P5）|
| 拆除取消的 `await`，在 `UnloadAll` / `ResetForTests` 返回前的最后一刻才抛 | 今天在拆除中途，续体可能看到拆了一半的 UI，或者让拆除抛异常（P6）|
| Queued 严格 FIFO，续体里开的也一样 | — |

## 10. 实现须知

- `IModalEntry` 拆成两步：**记下**（`Resolved = true`、释放 token、存答案或异常）与**结算**。`RunBind` 的 `close` 与 `TryEscape` 只记下，
  然后通知 `UI.Modal`；`Cancel` 改成只记下，结算由调用方在收尾之后调用；排队中的条目没有收尾，记下后立刻结算。
- token 在**记下**时释放，不能拖到结算：`ResetForTests` 在 `CancelAllForTeardown` 之后立刻把 `ModalTokenRegistrations.Live` 归零
  （`UI.cs:1389-1390`），晚释放会让计数变负。
- finally 防的是收尾本身抛异常。续体若是编译器生成的状态机，它的异常留在它自己的 `Awaitable` 里，不会穿出结算调用。
- `CloseAll` 的结算循环里，续体可能再开对话框、再调 `CloseAll`：每个条目只结算一次，新对话框走新 pump。
- `ResetForTests` 末尾 `SourceResolver` 已置空：结算时续体若再开对话框，会因为没有 resolver 打开失败，并记一条错误。测试里写这种续体，要么
  `LogAssert.Expect`，要么换成 `UnloadAll`（它不清 resolver）。
- 续体仍在按钮的 `OnClick`、Esc 的 Input System 回调里内联运行（同今天）。`EscapeChain.Dispatch` 在 `Decide` 之前就记下了按键编号，续体里
  新开的对话框的监听不会把同一次按键再判一次（原样）。

## 11. 决策（已对齐：全部按推荐）

| # | 问题 | 推荐 | 备选 |
|---|---|---|---|
| MSC-D1 | 结算与提升谁先 | **收尾 → 结算 → 提升**（需求原文），配 MSC-D2 保住 FIFO：续体看到的是它下面那一层；续体设的焦点会成为下一个对话框关掉后回去的地方 | 收尾 → 提升 → 结算：FIFO 自然成立，但续体里可能已经有下一个对话框盖上来（浮卡被拒、`IsAnyOpen` 为 true），续体设的焦点被它的围栏拉回 |
| MSC-D2 | Queued 怎么保持 FIFO | **一律进等待队列尾，再 `PromoteWaiting()`**；与分层 spec §3.3 的空闲定义一致 | 只在 `OpenAsync` 的判定里补「等待队列空」（两处规则要一直保持同步）|
| MSC-D3 | `CloseAll` 取消的代码里新开的对话框 | **留下**（需求原文），层级由 MSC-D4 兜住 —— Router 导航中途那一次也一样 | Router 改用一个内部变体「关到空为止」：导航后屏上一定没有临时对话框，但取消后弹出的提示会被静默吞掉 |
| MSC-D4 | 临时对话框的层级 | **随时重排**（§6）：入栈、出栈、`_chain` 变化之后；顺带修掉 P3、P8 | 维持入栈时算一次：R3、P8 留着 |
| MSC-D5 | 拆除的结算时机 | **`UnloadAll` / `ResetForTests` 的最末尾** | `CancelAllForTeardown` 的末尾（需求原文，R2）|
| MSC-D6 | 外部直接关掉时的结算时机 | **栈、导航、Esc、层级收尾之后立即结算**；那个 Screen 还在关闭途中，文档写明 | 等 `Screen.Close()` 的 Begin 做完再结算：要给 Screen 加一个「Begin 完成」的回调，换来的只是续体里 `IsClosing` 为 true |
| MSC-D7 | `CloseAll` 之后的焦点 | **围栏置空，焦点回到栈底那层弹出前记下的控件**（与逐个关掉的结果相同）| 只置空围栏、不动焦点 |
| MSC-D8 | `QueuedCount` 算不算已结算的条目 | **不算**：被 ct 取消的排队条目，续体里已不计入 | 维持：被跳过之前仍计入 |
| MSC-D9 | `Screen.CompleteClosed` 的顺序 | **先 `OnClosed`、再放行等待者**，与 §3 一致 | 不动（几乎不可观察）|

## 12. 测试（Red 先行，EditMode）

续体用小助手记录：`async Awaitable After<T>(Awaitable<T> a, Action<T> then)`、`OnCancel(...)`。结算内联，所以 `close(...)`、`FireForTests()`、
`CloseAll()` 返回时记录已经可读。未缓存的文档用 `ModalTeardownTests` 那种闸门 resolver；焦点用例 `UI.Navigation.Enable()` 加本地 EventSystem
（同 `PopoverFocusTests`）。

| 项 | 用例 |
|---|---|
| 按钮 | 续体里 `IsAnyOpen == false`、`TopScreen == null`；同一续体里页面上的 `Popover.Open(anchor)` 之后 `IsOpen == true` |
| Esc | `ModalEscapeListener.FireForTests()` 答 Cancel：同上 |
| 两层 | 答上层：续体里 `TopScreen` 是下层，下层的 Esc 监听已启用 |
| 焦点 | 导航开启：A 有焦点 → 开对话框 → 答完，续体选中 B → 之后仍是 B，`ContainmentRoot == null` |
| 连环 | `await A; await B`：B 的层级 1000，之后再开的 1001；B 关掉后焦点回到 A 弹出前的控件；音效 `modal.close`（A）先于 `modal.open`（B）|
| 内置对话框 | `InputBox` / `MarkdownBox` / `CenteredSlideBox` 各一例：续体里 `IsAnyOpen == false` |
| ct | 栈上的被取消：续体（catch）里已出栈；等待中的被取消：续体里 `QueuedCount` 不计入它；中间一层被取消：当前焦点不动，栈顶关掉后焦点回到最初的控件 |
| 实例化失败 | configure 抛异常：续体里已出栈，错误日志照旧 |
| Bind 期间关闭 | Bind 里直接 close、configure 里 `CloseAsync()`：续体设的焦点留住，`ContainmentRoot` 不指向它，下面那层的 Esc 监听已启用 |
| 外部关闭 | configure 拿到的 `IScreen.CloseAsync()`：续体里 `IsAnyOpen == false` |
| FIFO | A 在屏、X（Queued）在等：A 的续体开 Queued Y → 先 X 后 Y；A 的续体开 Popup Z → Z 立刻显示，X 等 Z 关掉 |
| CloseAll | 取消的代码里重开对话框，文档已缓存与未缓存两种：新的在栈上、不被取消、能答完关掉；`CloseAll` 之后 `ContainmentRoot == null`，焦点回到栈底弹出前的控件 |
| 拆除 | `UnloadAll` / `ResetForTests` 时取消的代码里重开对话框：不抛异常；续体运行时旧对话框已销毁、`IsAnyOpen == false`；`UnloadAll` 之后新开的能正常打开；`ResetForTests` 之后 `TokenRegistrationsForTests == 0` |
| 层级 | `Home` 上的对话框被导航到 `Home/Settings`（routed Modal）取消，续体重开一个：它高于 Settings，Esc 先到它；`Router.Reset()` 之后新开的高于留下的（关掉一个、两个 routed Modal 各一例）；栈中间被 ct 取消后新开的高于栈顶；上移时它里面的弹层被关 |
| 异常 | 收尾里抛异常（测试钩子注入）：`await` 仍返回，排队的仍被提升 |
| `CompleteClosed` | `await screen.CloseAsync()` 的续体里 `UI.ClosingCountForTests == 0` |
| 回归 | 既有 Modal / Router / 离开确认 / Escape / 教程 / 音效用例全绿 |

PlayMode：带淡出的内置皮 —— 续体里旧对话框 `IsClosing`、`IsAnyOpen == false`，同帧开浮卡成功；真实 Esc 按键答 Cancel 之后，同帧开浮卡成功
（`ModalEscapePlayModeTests` 旁）。

## 13. 文档同步（同一 PR，英文）

- `scripting-promptugui-csharp/SKILL.md`：
  - Modal **Behavior**：新增「`await` 返回时」一条（§9 第一行，所有路径都适用）；Queued 的 FIFO 写明包括续体里开的；
  - **Cancelling**：`CloseAll` 取消的代码里新开的对话框会留下；拆除的 `await` 在 `UnloadAll` / `ResetForTests` 返回前才抛；
  - **configure hook**：额外的输入在点击时或 hook 里读，别在 `await` 之后读（§9 第二行）；
  - 「The builtin modals fade」段：措辞对齐（答案在关闭开始之后才交付）。
- `authoring-promptugui-xml`：不动（没有 XML 变化）。
- `2026-05-20-modal-layering-design.md`：§3.4 第 1 步加一句更正，指向本文 §3；§3.3 的空闲定义指向本文 §5。
- 本文实施记录。

## 14. 非目标

- Router 等待者在拆除中途结算（`Router.CancelAllForTeardown`，§4.2）。
- Loading / Toast / 教程遮罩：没有等答案的 `await`。
- 外部直接关闭时，等 Screen 关完再结算（MSC-D6 的备选）。
- 有对话框在屏时改 `SortingOrderBase`：下一次重排时才生效，不主动重排。
- 让续体离开按钮 / Esc 的回调栈运行（那要改成下一帧结算，与需求相反）。

## 15. 里程碑（一个 PR，分步提交）

1. docs：spec + plan。
2. `ModalEntry` 拆成记下 / 结算两步；按钮、Esc、ct、实例化失败、外部关闭改为「记下 → 收尾 → 结算 → 提升」；finally；pump 里 Bind 期间的关闭；
   `RemoveSlot` 只处理栈上的 slot；中间出栈的焦点交接。
3. Queued 一律入队（MSC-D2）；`QueuedCount`（MSC-D8）。
4. `CloseAll`（MSC-D3 / D7）；拆除改到末尾结算（MSC-D5）。
5. `Restack` 与 Router 的调用点（MSC-D4）。
6. `Screen.CompleteClosed`（MSC-D9）。
7. PlayMode；docs：C# skill、分层 spec 更正、实施记录。

## 16. 实施记录（2026-12-12）

按 §15 的里程碑分步提交，每步 Red 先行。与上文不同或上文没写到的：

| 项 | 实际 |
|---|---|
| 收尾的入口 | `UI.Modal.Retire(slot, closeScreen)`：`TakeOff`（出栈 → `OnTakeOffForTests` 钩子 → 关 Screen → `AfterSlotGone` → `RefreshTopListener` → `Restack`）→ finally `Settle` → finally `PromoteWaiting`。按钮、Esc、ct、实例化失败（pump 的 catch）、外部关闭都走它；外部关闭传 `closeScreen: false` |
| `IModalEntry` | `RunBind(screen, onAnswered)` / `TryEscape()` / `MarkCancelled(ex)` 只记下，`Settle()` 结算一次；`Cancel(ex)` 删除。token 在记下时释放 |
| 层级的调用点 | `TakeOff` 末尾；Router 在 `Reconcile` 里 routed Modal 加入 `_chain` 之后、`Reset()` 清链之后。§6 列的其余改链处不调用：`RemoveRange` 之后紧跟 `CloseAll`（栈已空，留下来的对话框按改链后的数入栈），Router 拆除之后紧跟对话框拆除，`SelfPop` 只摘 Prompt、不改 routed Modal 数 |
| `CloseAll` 的导航 | 关界面期间若有对话框新开（被关对话框的 `OnClosing` 钩子开的），它自己设了围栏，就不再还原 |
| 拆除 | `CancelAllForTeardown` 收集进 `_tornDown`，栈上有对话框时把围栏置空；`SettleTornDown()` 接在 `UnloadAll` 末尾与 `ResetForTests` 末尾（`OnReset` 之后）。`ModalTeardownTests` 里那条单独调用 `CancelAllForTeardown` 的用例随之补一句 `SettleTornDown()` |
| §8 的测试 | 放在 PlayMode（`CloseTransitionPlayTests`）：EditMode 里 `CloseAsync()` 当场销毁、返回已完成的 Awaitable，等待者不经过 `CompleteClosed` |
| 测试文件 | EditMode：`ModalSettleOrderTests`（答完 / Esc / 两层 / 连环 / 三种内置对话框 / ct / 实例化失败 / Bind 期间作答 / 外部关闭 / 收尾抛异常 / FIFO / `QueuedCount` / `CloseAll` 两种 / `UnloadAll` / `ResetForTests`）、`ModalSettleFocusTests`、`ModalRestackTests`；PlayMode：`ModalSettlePlayTests`（淡出的对话框；真实 Esc，`InputTestFixture`）|
| 结果 | EditMode 6413/6413；PlayMode 381/383，另 2 个是 `I18nFontSwapTests` 在宿主环境的已知失败（main 上同样失败，与本改动无关）；`dotnet format --verify-no-changes` 通过 |
| 文档 | C# skill：Modal **Behavior**（`await` 返回时、Queued FIFO）、**Cancelling**、configure hook（别在 `await` 之后读控件，含示例）、淡出段、速查表、Router 导航与层级表；`2026-05-20-modal-layering-design.md` §3.3 / §3.4 加更正 |
