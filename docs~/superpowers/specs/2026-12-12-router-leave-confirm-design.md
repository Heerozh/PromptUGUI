# 路由页的离开前确认 —— 拿掉一页之前先问它

> 状态：**已实施**（2026-12-12，实施记录见 §16）。§11 的决策 RLC-D1…D9 按推荐实施。分支 `feat/router-leave-confirm`，plan 见
> `docs~/superpowers/plans/2026-12-12-router-leave-confirm.md`。
> 需求：一个路由页可以登记离开前的确认（异步，答「走」或「不走」）。凡是要把这一页从路由链上拿掉的导航都先等它答：返回、Esc、
> `Open` 别的页、`Navigate` 深链都算。这一页上面还盖着子页时也算：从子页直接跳去别处同样要问；打开它自己的子页不算离开。答「不走」：
> 这次导航静默取消，调用方不抛异常；答「走」：照原样继续，带着原来的 query。问的期间又来了新导航怎么处理（排队还是丢掉），由库定。
> 相关：
> `2026-06-09-router-navigation-design.md`（reconcile §3.2、临时模态 §3.3、串行化与 latest-wins §3.5、激活失败不回滚 §10）、
> `2026-10-01-router-page-layering-design.md`（routed Modal 的 Esc → `Back()`）、
> `2026-11-23-close-reliability-design.md`（epoch、过期的激活、`OnClosing` 的订阅活到销毁）、
> `2026-06-12-tutorial-system-design.md` 与 `2026-11-23-input-correctness-design.md` §5（`t.Navigate` 绕 guard、期间挡输入）、
> `2026-10-18-popup-core-and-input-suggestions-design.md`（Escape 链）。

## 1. 调研：照现有结构直接做会出的问题

把"问"直接塞进现有的 `Reconcile`，会撞上下面这些（静态阅读；P8 与 §10 的两条 `Awaitable` 行为在 Unity 6000.7 编辑器里实测）：

| # | 现象 | 出处 | 后果 |
|---|---|---|---|
| P1 | `Reconcile` 先把尾部移出 `_chain`，再 `UI.Modal.CloseAll()`，再关旧页、开新页 | `UI.Router.Reconcile.cs:165-172`；`CloseAll` 以 OCE 取消屏上全部 ad-hoc 对话框，包括 Prompt 正等着的 InputBox（`UI.Modal.cs:324`）| 问的时机晚于其中任何一步，答「不走」时都已经动过了 |
| P2 | 问的期间来的导航沿用单槽 latest-wins：排队，问完再跑 | router spec §3.5；`Back()` 在调用那一刻就按 `_chain` 算出目标（`UI.Router.Reconcile.cs:41`），问的期间链还是旧的；对话框不接手柄 B（`EscapeChain.cs:108`，C# skill 的 Escape 表第 4 行 B 列是"—"），`UI.EscapeConsumedThisFrame` 为 false —— 游戏若按 C# skill 的写法自己读返回键（B）并调 `Router.Back()`，玩家在确认框上按 B 就发起了一次新导航 | 答「不走」后排着的 Back 立刻又问一遍；答「走」后被排着的 Back 带去别处（`[home, editor*]` 时深链去 `shop`，问的时候按了 B，答「走」后先到 shop，又被拆回 home）|
| P3 | pump 结束时所有等待者都拿**最后一次** reconcile 的结果，`error` 每轮清空 | `UI.Router.Reconcile.cs:93-106` | 被顶掉的请求拿到后来者的异常，与 §3.5「被覆盖的不抛错」不符；自己失败、后来者成功时反而显示成功。询问把一次 pump 拖到人的时间尺度，这个偏差会被放大 |
| P4 | `t.Navigate` 先 `HoldInput()` —— 教程层（sortingOrder 3000）上一块全屏透明挡板 —— 再导航 | `TutorialFlow.cs:77`、`TutorialOverlayView.cs:58` | 确认框在 1000 以上的层，指针点不到：触屏上 `t.Navigate` 永不返回；键盘 Esc 能让框答「不走」，但 `t.Navigate` 随后静默返回，教程按"已到目标页"往下走 |
| P5 | 回调里 `await Router.Open(...)` / `Back()` | pump 运行时新请求只进待办槽，其 awaiter 要等 pump 结束 | pump 等回调、回调等 pump：死锁 |
| P6 | 回调一直不结束；问到一半 `Router.Reset()` | `_reconciling` 一直为 true；`Reset` 只停用链、不关 ad-hoc 对话框（`UI.Router.Reconcile.cs:46-53`）| 之后所有导航都卡住；确认框留在屏上，答什么都没人接收 |
| P7 | 答「走」之后目标文档首次加载失败 | 先拆后建，激活失败不回滚（router spec §10）| 玩家刚确认"放弃修改离开"：页关了、修改丢了、目的地也没到 |
| P8 | 调用方分不出走没走 | 静默 = `await` 正常返回、`Changed` 不触发 | 深链处理（把通知标为已读）、`t.Navigate` 之后的步骤都需要结局；而 `Open` 不能改成返回 `Awaitable<T>`：`Awaitable<T>` 直接继承 `object`，不能当 `Awaitable` 用（反射核实），`Back()` 自己就是 `return Open(parent)`，用户写的 `Awaitable Go() => UI.Router.Open(..)` 也会编译不过 |

需求本身没覆盖到的边界（§4 给出规则）：routed Page 上的 Esc 本来就不归库管；`Reset` / 拆除 / 热重载算不算离开；游戏逻辑的必达跳转
（被踢下线、比赛结束进结算）会被一句「不走」挡住；同一页换 query 不算"拿掉"，却照样冲掉内容；链上不止一页登记了确认。

## 2. 术语

- **登记页**：用 `Map(..., confirmLeave: …)` 注册的 Page / Modal 路由。Tab（`MapTab`）、Prompt（`MapPrompt`）不能登记。下文 `editor*` 表示登记页。
- **拿掉**：reconcile 求出公共前缀 `k` 之后，`_chain[k..]` 里的节点。
- **询问期**：Router 在等某个登记页回答的那段时间。同一时刻至多一个。
- **请求**：一次 `Open` / `Navigate` / `Back`（及 `Try*`）。每个请求有一个**结局**（§8）。

## 3. 公开 API

```csharp
namespace PromptUGUI.Application
{
    /// Page / Modal 路由被拿掉之前问它：true = 走，false = 不走。
    /// screen：这一页当前的实例；to：这次导航的目标路由名；ct：询问被作废时取消（§6）。
    public delegate UnityEngine.Awaitable<bool> RouteLeaveConfirm(
        IScreen screen, string to, System.Threading.CancellationToken ct);

    /// 一个导航请求的结局。
    public enum RouteOutcome
    {
        Arrived,     // reconcile 走完：链到了目标（本来就在目标上 = 刷新了 onEnter）
        Declined,    // 某个登记页答了「不走」：什么都没动
        Dropped,     // 到来时 Router 正在询问：直接丢弃（§6）
        Superseded,  // 没轮到或没走完就被顶掉：latest-wins、不问的导航作废了它的询问、Router.Reset
    }

    public static partial class UI
    {
        public static partial class Router
        {
            public static void Map(string name, string src, string screen = null,
                RoutePresent present = RoutePresent.Page, string parent = null,
                Action<IScreen, RouteQuery> onEnter = null,
                RouteLeaveConfirm confirmLeave = null);                       // 新增末位参数

            // confirmLeave: false = 这次不问，并作废进行中的询问（§6）。
            public static Awaitable Open(string name, RouteQuery query = null, bool confirmLeave = true);
            public static Awaitable Navigate(string url, bool confirmLeave = true);
            public static Awaitable Back(bool confirmLeave = true);

            // 同 Open / Navigate（guard 拒绝、路由错误照样抛），只是把结局交给调用方。
            public static Awaitable<RouteOutcome> TryOpen(string name, RouteQuery query = null, bool confirmLeave = true);
            public static Awaitable<RouteOutcome> TryNavigate(string url, bool confirmLeave = true);
        }
    }
}
```

- 全是新增的可选末位参数和新方法，既有调用源码兼容。唯一的例外是方法组转换（`Func<Awaitable> f = UI.Router.Back;`），返回
  `Awaitable` 让这种写法几乎不存在。
- 不加 `TryBack`：返回键、返回按钮用不上结局；需要时 `TryOpen` 父路由。

用法：

```csharp
UI.Router.Map("editor", src: "screens/Editor", parent: "home",
    onEnter: (s, q) => Editor.Bind(s, q),
    confirmLeave: async (screen, to, ct) =>
    {
        if (!Editor.IsDirty(screen)) return true;   // 没改过：同步作答，导航不让步
        var r = await MessageBox.Open("Discard unsaved changes?", MsgBtn.Yes | MsgBtn.No, ct: ct);
        return r == MsgBtn.Yes;                       // Esc / No → 不走
    });

// 丢弃 / 保存放在真的关页时，不放在回调里（§7）。每个页面实例订阅一次 —— onEnter 会重复触发
editorScreen.OnClosing.Subscribe(_ => Editor.DiscardDraft()).AddTo(editorScreen);

// 必达跳转：不问，并作废进行中的询问
await UI.Router.Open("login", confirmLeave: false);

// 要知道走没走
if (await UI.Router.TryNavigate(url) == RouteOutcome.Arrived) MarkNotificationRead();
```

## 4. 什么算离开

**问**：请求 reconcile 时，`_chain[k..]` 里有登记页。也就是：

- `Back()`；routed Modal 在链顶时的 Esc / 手柄 Start（Escape 链第 5 行 → `Back()`）；游戏自己读返回键调 `Back()` ——
  routed Page 上的 Esc 库不处理，本来就走这条；
- `Open` / `Navigate` 到兄弟、别的分支、祖先（到祖先 = 把这一页连同它上面的部分拆掉）；
- 这一页上面盖着子页（Page / Modal / Tab / Prompt）时从子页跳去别处：这一页在 `_chain[k..]` 里，照样问。

**不问**：

- 打开这一页自己的子孙、在它的子页之间切换：这一页在公共前缀里，没被拿掉。
- 同一条链、换 query（`SameChain` → `RefreshTarget`，`UI.Router.Reconcile.cs:151-156`），以及 `Open` 这一页本身、把它上面的子页拆掉
  （目标落在公共前缀，`:209-210`）：这一页没被拿掉，**但 `onEnter` 会用新 query 重新绑定内容** —— 编辑 id=5 时来一个
  `editor?id=7` 的深链，未保存的内容照样没了。这是已知缺口（RLC-D8），文档写明。不能把"刷新"也算离开：从子页 `Back()` 回到这一页
  同样走 `RefreshTarget`（带 `RouteQuery.Empty`），那样每次返回都会被误问。
- `Router.Reset()`、`UI.UnloadAll()` / 重连 / 进 Play / `ResetForTests`、热重载重开、Prompt 自己出栈：不是导航，不问；进行中的询问被作废（§6）。
  文档写明 `Reset` 会直接丢掉未保存的内容。
- `confirmLeave: false` 的请求、`t.Navigate`（§9）。

**问谁、按什么顺序**：`_chain[k..]` 里的登记页，**自顶向下**（玩家眼前那页先问），遇到第一个「不走」就停，下面的不再问。

## 5. 改后的导航流程

1. **`Open()`**（同步部分）：guard 照旧先查，拒绝即抛 `NavigationRejectedException`。然后：
   - 正在询问、本请求 `confirmLeave: true` → 立即以 `Dropped` 结算，返回已完成的 `Awaitable`（§6）；
   - 正在询问、本请求 `confirmLeave: false` → 先放进待办槽，再作废询问（§6）；
   - 否则放进待办槽（单槽 latest-wins，原样），被顶掉的旧请求记为 `Superseded`；pump 没在跑就起一个。
2. **校验**（原样）：`AssertChainNotStale` → `ResolveChain` → `SameChain` 早退（`Arrived`）→ 求 `k`。校验在问之前：未注册的深链不会先弹
   一次"放弃修改？"再抛 `RouteException`。
3. **询问**：本请求 `confirmLeave: true`、`_chain[k..]` 里有登记页 → 进入询问期，按 §4 的顺序逐个等回调。第一个「不走」→ 结局
   `Declined`：链、屏、对话框、Prompt 都没动，`Changed` 不触发。
4. **问完复查**（问是人的时间，世界可能变了）：epoch 变了（`Reset` / `UnloadAll`）→ `Superseded`，返回；否则重跑
   `AssertChainNotStale` / `ResolveChain` / `SameChain` / `k`。重算后的 `_chain[k..]` 里若有还没问过的登记页（只有路由表在问的期间被
   改过才会出现），回到 3 只问它们；答过「走」的不再问。
5. **预加载**（只在本请求问过时，RLC-D6）：`EnsureLoaded` 目标链 `k` 之后的每个 Page / Modal。失败 → 异常交给本请求，**什么都没拆**，
   玩家留在原页、修改还在；epoch 变了 → `Superseded`。
6. **原样**：移出 `_chain` → `CloseAll()`（§3.3）→ 关旧页（Sequential 等退场）→ 开新页（问过的导航，文档已在手里）→
   `RefreshTarget` → `Changed` → `Arrived`。新节点的 `onEnter` 收到本请求的 query —— 询问期间到来的请求都被丢弃，回答对应的就是这一个请求。

没有登记页、或回调同步作答时，这条路上没有新的让步点：今天同步完成的导航仍在调用内同步完成（EditMode 测试与 `TryHandleEscape`
的 `_ = Back()` 都依赖这一点）。

## 6. 询问期间

- **普通导航一律丢弃**（RLC-D1）：`Open` / `Navigate` / `Back` 立即结算（`Open` 正常完成、`TryOpen` 得 `Dropped`），不排队，也不改变
  正在问的那次导航。理由见 P2：手柄 B（对话框不接它）、连按返回、推送深链都会在问的期间进来。排队会在「不走」后再问一遍、在
  「走」后被一个按旧链算出的 Back 带走；合并进这次询问（目标换成最新的、共用回答）会让 B 把「走」的去向改成父页。丢弃让一次询问
  只对应一个回答，`to` 在问的途中也不会变。
- **Esc**：确认框是 ad-hoc 对话框，Escape 链第 4 行先答（通常映射成「不走」）。框还没出来（`MessageBox` 的文档首次加载中）、链顶又是
  routed Modal 时落到第 5 行：`Back()` 被丢弃，按键仍算消费。
- **不问的导航**（`confirmLeave: false`）作废询问：取消回调的 `ct`；被问的请求以 `Superseded` 结束；Router **不等回调**，立刻执行这次
  导航。回调之后给出的回答被忽略（Router 仍把回调的 `Awaitable` 等完一次，§10）。回调没把 `ct` 交给对话框时，框会留下，多数情况下
  随这次导航的 §3.3 清理关掉（同一条链的刷新不经过那一步）—— 文档要求传 `ct`。
- **`Router.Reset()`**：作废询问（取消 `ct`，被问的请求 `Superseded`），然后照旧停用整条链。`Reset` 依旧不关 ad-hoc 对话框：回调把
  `ct` 交给了对话框，框才会随之关闭。
- **`UI.UnloadAll()` / 拆除**：取消 `ct`；等待者照旧收到 `OperationCanceledException`；对话框随拆除关闭。
- **回调里导航**：普通导航被丢弃、立即结算 —— 不再死锁（P5），但也不会发生；不问的导航会作废回调自己的询问，然后照常执行。
  文档仍然要求回调不导航。
- **加载期间**（不在询问期）：latest-wins 原样。不问的请求也遵守它，之后的普通请求照样能顶掉它（RLC-D9）；要在一次必达跳转之后
  锁住导航，用 guard（例如登出后加一个只放行 `login` 的 guard）。

## 7. 回调的约定

- **只回答，不做副作用。** 链上上面那页答了「走」、下面那页答了「不走」，整次导航取消 —— 如果上面那页在回调里就丢了草稿，玩家
  留在页上，草稿却没了。丢弃 / 保存放进 `screen.OnClosing`：它只在页面真的关闭时触发（close-reliability §2 之后 `.AddTo(screen)`
  的订阅也收得到）。
- **用 ad-hoc 对话框，把 `ct` 传下去**：`MessageBox.Open(..., ct: ct)`，`ModalMode.Popup`（默认；`Queued` 会排在已经开着的对话框后面）。
  不要用路由 Prompt，也不要导航。
- **可以同步作答**：没有未保存的内容时直接 `return true;` —— 不经 `await` 返回的 `async Awaitable<bool>` 返回时已完成，导航保持同步
  （§10 实测）。
- **抛异常**（RLC-D2）：不导航；记一条错误日志（`[PromptUGUI]` 前缀、带路由名、页面根作 context，与 Prompt 失败的日志同一写法 ——
  Esc 触发的 `_ = Back()` 没有人 await，不记就丢了）；异常交给本请求的 await 方。`OperationCanceledException` 而又不是 Router 自己取消的（对话框被别处的 `UI.Modal.CloseAll()` 关掉，没有回答）按「不走」
  处理，不记错误。
- **一直不结束**：询问期一直持续，普通导航全被丢弃；不问的导航、`Reset`、`UnloadAll` 能打破它。文档写明回调必须结束。
- **每次询问返回新的 `Awaitable`**（`async` lambda 自然如此）：把存起来的同一个 `.Awaitable` 再交出去，第二次被问时就在池化的
  `Awaitable` 里出错（实现时测试替身踩到过，§16）。
- `screen` 是这一页当前的实例；`to` 是本请求的目标路由名（`Back` 时是父路由）。

## 8. 请求的结局与等待者

每个请求按自己的结局结算（RLC-D7）：

| 结局 | `Open` / `Navigate` / `Back` | `TryOpen` / `TryNavigate` | 何时结算 |
|---|---|---|---|
| `Arrived` | 正常完成 | `Arrived` | pump 空闲时（原样）|
| `Declined` | 正常完成 | `Declined` | pump 空闲时 —— 询问期的后来者都被丢弃了，实际就是答完那一刻 |
| `Dropped` | 正常完成 | `Dropped` | 立即（调用返回之前）|
| `Superseded` | 正常完成 | `Superseded` | pump 空闲时（原样）；被 `Reset` 作废的，在 `Reset` 时 |
| 本请求出错（`RouteException`、加载失败、回调异常）| 抛这个异常 | 抛这个异常 | pump 空闲时 |
| 拆除（`UnloadAll` / `ResetForTests`）| 抛 `OperationCanceledException`（原样）| 同左 | 拆除时 |

与今天不同的两点（P3）：被顶掉的请求不再拿到后来者的异常（兑现 router spec §3.5「被覆盖的不抛错」）；自己失败的请求抛自己的异常，
即使后面还有请求成功。guard 拒绝与今天一样抛 `NavigationRejectedException`，`Try*` 也一样，不折成结局。

## 9. 教程

`t.Navigate` 改成 `UI.Router.Open(name, query, confirmLeave: false)`，`BypassGuardsOnce` 与挡输入原样：教程脚本里的跳转不问，P4 消失。
若它到来时正在询问（玩家触发的询问还没答，教程就开始了），作废那次询问。教程运行时其它导航被 reject-all guard 在 `Open()` 里拒绝，
走不到询问，不受影响。

## 10. 实现须知

- **`AwaitableCompletionSource.SetResult` 在主线程上内联运行续体**（实测：`SetResult` 返回之前，等它的 `async` 方法已经跑完了后半段）。
  所以：等待者仍只在 `_reconciling` 复位之后结算（原样）；作废询问时先把不问的请求放进待办槽、再取消 `ct` —— 取消会内联恢复 pump。
- **不经 `await` 返回的 `async Awaitable<bool>` 返回时已完成，`await` 它内联继续**（实测）：回调同步作答的路径不让步。
- **`Awaitable` 是池化对象，必须恰好等一次**（`AwaitableHelpers.WhenAll` 的注释）。询问作废时 pump 不能挂在回调上：用一个
  `AwaitableCompletionSource<bool>` 让"回调完成"与"`ct` 取消"赛跑，另起一个观察者把回调的 `Awaitable` 等完（作废之后的回答丢掉，
  `OperationCanceledException` 吞掉，其它异常记错误日志）。
- 待办槽从 `(name, query)` 扩成请求对象：目标、query、`confirmLeave`、等待者（`Awaitable` 或 `Awaitable<RouteOutcome>` 的完成源）、结局。
  等待者从一张共享表改成挂在各自的请求上；被顶掉的请求留在一张"待结算"表里，pump 空闲时一起结算。
- 新的静态状态 —— 询问用的 `CancellationTokenSource`（非 null 即在询问期）—— 在 `AbandonPump` / `CancelAllForTeardown` /
  `ResetForTestsInternal` 里取消并复位（Router 已标 `[NoAutoStaticsCleanup]`）。"已答「走」的节点"是单次 reconcile 的局部状态。回调挂在
  `RouteNode` 上，随 `_routes` 被 `ClearRuntimeRegistrations` / `Clear` 清掉。
- `Back()` 仍在调用时按 `_chain` 算目标：加载期间原样（latest-wins 的语义）；询问期间它被丢弃，P2 的旧链问题不再出现。
- **待验证（PlayMode）**：Esc 在 routed Modal 上触发 `Back()`，回调同步弹出 `MessageBox`，于是新对话框的 `ModalEscapeListener` 在
  Input System 的 `performed` 回调里建图并启用。今天只有"对话框答完、续体内联里再开一个对话框"会走到类似的路径；用真实按键跑一遍，
  确认没有 Input System 断言。

## 11. 决策（待 review）

| # | 问题 | 推荐 | 备选 |
|---|---|---|---|
| RLC-D1 | 询问期间到来的普通导航 | **丢弃**，立即结算（§6）| 排队（现有 latest-wins，问完再跑）：「不走」后再问一遍，「走」后被按旧链算出的 Back 带走；合并进这次询问（目标换成最新的、共用回答）：B 键会把「走」的去向改成父页，`to` 在问的途中变 |
| RLC-D2 | 回调抛异常 | **不导航 + 记错误日志 + 异常交给 await 方**；不是 Router 取消的 `OperationCanceledException` 按「不走」| 一律当「不走」静默（bug 被吞）；当「走」（bug 让玩家丢数据）|
| RLC-D3 | 登记位置与签名 | **`Map(..., confirmLeave)`；`RouteLeaveConfirm(IScreen, string to, CancellationToken)` 返回 `Awaitable<bool>`**：与 `onEnter` 同生命周期，回调从活的 `IScreen` 读脏状态 | 运行时 `Router.SetLeaveConfirm(name, fn)`（多一个注册面）；按页面实例登记（要随关闭注销；在 `onEnter` 里登记会因重复触发而叠加）|
| RLC-D4 | 不问的导航怎么表达 | **`Open` / `Navigate` / `Back` / `Try*` 加 `bool confirmLeave = true`** | 独立方法（`OpenForced` 一类，方法翻倍）；只放在 `TryOpen` 上（不好找）|
| RLC-D5 | 让调用方知道结局 | **新增 `TryOpen` / `TryNavigate` 返回 `Awaitable<RouteOutcome>`**，既有签名不动 | 把 `Open` 改成返回 `Awaitable<RouteOutcome>`（破坏性，P8）；不做（与需求字面一致，但分不出走没走）|
| RLC-D6 | 答「走」之后目标加载失败 | **只在问过的导航上先加载、再拆**；失败原地不动 | 所有导航都先加载再拆（改变现有时序：首次加载期间旧页仍在、仍可交互）；不做（P7）|
| RLC-D7 | 等待者的结算 | **按请求各自结算**（§8），本 PR 一起改 | 维持现状（P3）|
| RLC-D8 | 同一页换 query | **不问，文档写明缺口** | 换 query 就问：从子页 `Back()` 回来也会误问，不可行；另加一个"刷新前确认"钩子：等有需求再说 |
| RLC-D9 | 不问的请求能不能被后来的普通请求顶掉 | **能**，同样 latest-wins；要锁住用 guard | 不问的请求优先（引入优先级，latest-wins 不再是一句话说得清的规则）|

## 12. 测试（Red 先行，EditMode）

询问用 `AwaitableCompletionSource<bool>` 做"回答闸门"；加载失败用会报错的假 resolver；Esc 用 `ModalEscapeListener.FireForTests`。

| 项 | 用例 |
|---|---|
| 不登记 | 既有 Router / 教程 / Escape 用例全绿，导航仍同步完成 |
| 同步作答 | 回调直接返回 true / false：`Open` 返回时链已变 / 未变，不经过帧 |
| 「走」 | `[home, editor*]` → `Open("shop", q)`：回调收到 editor 的 `IScreen`、`to == "shop"`；答之前链不变、`Changed` 不触发；答「走」后链为 `[home, shop]`，shop 的 `onEnter` 收到 q |
| 「不走」 | 同上答「不走」：链、屏不变；之前开着的 ad-hoc 对话框和运行中的 Prompt 仍在；`Open` 正常完成、`TryOpen` 得 `Declined`；`Changed` 不触发 |
| 触发面 | `Back()`、`Open(兄弟)`、`Open(祖先)`、`Navigate(url)`、routed Modal 上的 Esc（第 5 行，按键被消费）都问；`[home, editor*, palette]` 从 palette 跳 shop 也问 editor |
| 不问 | 打开 editor 的子页、子页之间切换、`SameChain` 换 query、从子页 `Back()` 回 editor、`Reset()`：都不调用回调 |
| 多页 | `[home, a*, b*]` → 跳别处：先问 b 再问 a；b「不走」时 a 不被问；都答「走」才导航 |
| 询问期 | 普通 `Open` / `Navigate` / `Back`：立即完成、`TryOpen` 得 `Dropped`；答「走」后落在原目标；答「不走」后不再问第二次 |
| 不问的导航 | 无询问时不调用回调；询问中到来：`ct` 被取消、被问的请求 `Superseded`、它到达自己的目标、回调之后的回答无效；回调没传 `ct` 时留下的 `MessageBox` 被关掉 |
| Reset / 拆除 | 询问中 `Reset()`：`ct` 被取消、请求 `Superseded`，之后的导航正常（不被丢弃）；询问中 `UnloadAll()`：await 抛 `OperationCanceledException` |
| 回调出错 | 抛异常：不导航、记一条错误、`Open` 抛它；对话框被 `UI.Modal.CloseAll()` 关掉（OCE）：按「不走」、不记错误；回调里 `await Router.Open(...)`：立即返回（`Dropped`），不死锁 |
| 复查 | 询问中 Prompt 自己出栈：答「走」后按新链 reconcile；询问中路由表被改：重新解析 |
| 预加载 | 答「走」、目标首次加载失败：异常交给 await 方，原链、原页都在 |
| 教程 | 登记页上 `t.Navigate`：不问、到达目标、挡输入解除；询问中 `t.Navigate`：作废询问 |
| 结算 | A 被 B 顶掉、B 抛错：A 正常完成；A 失败、B 成功：A 抛 A 的异常 |
| 清理 | `ClearRuntimeRegistrations` / `ResetForTests` 之后没有登记、不在询问期 |

PlayMode：§10 的待验证项（真实 Esc 按键 → 同步弹出确认框）。

## 13. 文档同步（同一 PR，英文）

- `scripting-promptugui-csharp/SKILL.md`：
  - **Router navigation → Registration**：`Map` 的 `confirmLeave` 参数；
  - 新增 **Leave confirmation** 小节：什么算离开、什么不算（§4，含同一页换 query 的缺口、`Reset` 会丢未保存的内容）、询问顺序、询问期间的
    丢弃、`confirmLeave: false`、回调约定（§7）、§3 的示例；
  - **Navigation API**：`confirmLeave` 参数、`TryOpen` / `TryNavigate` / `RouteOutcome`、按请求结算（§8）；
  - **Navigation guards**：示例"有未保存的修改时禁止离开"改指 `confirmLeave`；写明 guard（同步、抛异常）与离开确认（异步、静默）的先后；
  - Escape 表第 5 行：a guard's rejection or a leave confirmation still consumes it；
  - **Tutorial**：`t.Navigate` 也跳过离开确认；
  - 速查表 ROUTER 区。
- `authoring-promptugui-xml`：不动（没有 XML 变化）。
- `2026-06-09-router-navigation-design.md` §3.5：加一句更正，指向本文 §8。
- 本文实施记录。

## 14. 非目标

- Tab / Prompt 路由的离开确认；用户直接点 TabBar 切页（不经过 Router，router spec §12）。
- 同一页换 query 之前的确认（RLC-D8）。
- `Reset` / `UnloadAll` 之前的确认。
- 库内置的"放弃修改？"对话框：回调自己用 `MessageBox`。
- 询问期间的导航排队或合并（RLC-D1）；不问的请求的优先级（RLC-D9）。
- 所有导航都先加载再拆（RLC-D6 的备选）。

## 15. 里程碑（一个 PR，分步提交）

1. docs：spec + plan。
2. 请求对象 + 按请求结算（RLC-D7）；行为不变的部分由既有用例兜住。
3. `Map(confirmLeave)` + 询问阶段 + 问完复查 + `Declined`。
4. 询问期丢弃 + `confirmLeave: false` + `ct` 与作废（不问的导航、`Reset`、拆除）+ 回调出错。
5. 问过的导航先加载再拆（RLC-D6）。
6. `TryOpen` / `TryNavigate` / `RouteOutcome`；`t.Navigate` 改用 `confirmLeave: false`。
7. PlayMode 验证项；docs：skill、router spec 更正、实施记录。

## 16. 实施记录（2026-12-12）

按 plan 分步提交，一个 PR。与正文的出入、实现中才看清的细节：

| 处 | 记录 |
|---|---|
| 顺序 | `TryOpen` / `TryNavigate` / `RouteOutcome` 与按请求结算一起落在第一步（plan Task 1）：之后每一步的测试都直接读结局。§15 的里程碑 6 只剩教程 |
| 结算 | `Reset` / 拆除截下的请求，在停用整条链**之后**才结算：等待者在主线程上内联恢复，若它接着导航，不会撞上拆到一半的链。`Reset` 时已经到达、只等 pump 空闲的请求按自己的结局（`Arrived`）结算，在跑的、待办的记 `Superseded` |
| 作废 | `AbandonPump` 先推进 epoch、再作废询问 —— 作废会内联恢复 pump，它看到 epoch 已变就返回。作废的登记在**调用回调之后**才挂：回调内部同步作废了自己的问题（用 `confirmLeave: false` 导航、调 `Reset`），登记挂在已取消的 token 上会当场回答 Voided。询问用的 `CancellationTokenSource` 不 Dispose：问题被作废之后，回调还可能往它的 token 上登记 |
| P5 | 回调里的普通导航被丢弃、立即结算，`await` 它当场返回 —— 死锁不存在了；回调里的不问导航作废自己的问题并到达。两条都有用例钉住 |
| 回调 | 返回 null 与抛异常同样处理（`InvalidOperationException`，记日志，交给请求）。错误日志用 `[PromptUGUI]` 前缀、页面根作 context，与 Prompt 失败的日志同一写法：出错的是路由，不是节点，所以不走 `UILog` |
| 预加载 | 加载完目标链之后再读一次链（加载也花了时间），才开始拆 |
| 测试替身 | 「丢弃」实现之前，排队的导航又问了一遍，替身把同一个 `AwaitableCompletionSource` 的 `.Awaitable` 交给 Router 两次，第二次在池化的 `Awaitable` 里抛 NRE（`Awaiter.IsCompleted`）。写进 §7 与 C# skill：每次询问返回新的 `Awaitable` |
| §10 待验证项 | 已验证：`RouterLeaveConfirmPlayTests`（Input System 测试夹具，只加键盘、不碰 EventSystem）—— 真实 Esc → routed Modal 的 `Back()` → 回调在按键回调里同步弹出 `MessageBox`（它的 Esc 监听在回调里建图并启用），没有 Input System 断言；再按 Esc 由对话框答 No（不走）；第三次答 Yes 回到父页 |

回归：EditMode / EditorOnly / PlayMode 全量在宿主工程中跑通，只有 `I18nFontSwapTests` 的 2 条失败 —— 测试环境里另有一份
`PromptUGUISettings` 资产时，`Instance` 取到它而不是测试自建的实例，断言的字体随之不对；该测试不经过 Router / 教程，与本改动无关。
`dotnet format --verify-no-changes --severity warn` 干净。
