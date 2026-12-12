using System;
using System.Collections.Generic;
using UnityEngine;

namespace PromptUGUI.Application
{
    public static partial class UI
    {
        public static partial class Router
        {
            private sealed class ActiveNode
            {
                public RouteNode Def;
                public string ScreenKey;                 // Page/Modal:_open 的 key(== screen 名)
                public System.Threading.CancellationTokenSource PromptCts;  // Prompt
                public bool Deactivated;                 // Prompt:reconcile 正在移除它,SelfPop 让位
            }

            private static readonly List<ActiveNode> _chain = new();
            private static readonly HashSet<string> _loadedSrcs = new();
            private static readonly Dictionary<string, string> _srcSingleScreen = new();

            public static event Action Changed;

            public static string Current =>
                _chain.Count > 0 ? _chain[_chain.Count - 1].Def.Name : null;

            public static IReadOnlyList<string> Chain
            {
                get
                {
                    var l = new List<string>(_chain.Count);
                    foreach (var a in _chain) l.Add(a.Def.Name);
                    return l;
                }
            }

            /// <summary>
            /// Navigates to the parent of <see cref="Current"/>; nothing at the root. <paramref name="confirmLeave"/>: see
            /// <see cref="Open"/>.
            /// </summary>
            public static Awaitable Back(bool confirmLeave = true)
            {
                if (_chain.Count == 0) return AwaitableHelpers.Completed();
                var parent = _chain[_chain.Count - 1].Def.Parent;
                if (parent == null) return AwaitableHelpers.Completed();   // 已在根
                return Open(parent, null, confirmLeave);
            }

            public static Awaitable Reset()
            {
                var held = AbandonPump();
                for (int i = _chain.Count - 1; i >= 0; i--) Deactivate(_chain[i]);
                _chain.Clear();
                // The ad-hoc dialogs stay: they move down to where no routed Modal is under them any more
                // (spec 2026-12-12-modal-settle-after-close §6).
                UI.Modal.Restack();
                Changed?.Invoke();
                SettleAbandoned(held, cancel: false);
                return AwaitableHelpers.Completed();
            }

            /// <summary>
            /// One navigation request and the awaitable it settles (spec 2026-12-12-router-leave-confirm §8). Each request
            /// settles with its own result: one replaced by a later request completes normally, one whose own reconcile failed
            /// throws that error, whatever the requests around it did.
            /// </summary>
            private sealed class NavRequest
            {
                public readonly string Name;
                public readonly RouteQuery Query;
                public readonly bool ConfirmLeave;                                 // false: asks nobody, voids a question
                private readonly AwaitableCompletionSource _plain;                 // Open / Navigate / Back
                private readonly AwaitableCompletionSource<RouteOutcome> _typed;   // TryOpen / TryNavigate

                /// <summary>Set when it is decided; read when it settles. Errors win over it.</summary>
                public RouteOutcome Outcome;
                public Exception Error;

                public NavRequest(string name, RouteQuery query, bool confirmLeave, bool typed)
                {
                    Name = name;
                    Query = query ?? RouteQuery.Empty;
                    ConfirmLeave = confirmLeave;
                    if (typed) _typed = new AwaitableCompletionSource<RouteOutcome>();
                    else _plain = new AwaitableCompletionSource();
                }

                public Awaitable Plain => _plain.Awaitable;
                public Awaitable<RouteOutcome> Typed => _typed.Awaitable;

                /// <summary>Settles with what it recorded. Its awaiter resumes right here (main thread, inline).</summary>
                public void Settle()
                {
                    if (Error != null) Fail(Error);
                    else Settle(Outcome);
                }

                public void Settle(RouteOutcome outcome)
                {
                    _plain?.TrySetResult();
                    _typed?.TrySetResult(outcome);
                }

                public void Fail(Exception error)
                {
                    _plain?.TrySetException(error);
                    _typed?.TrySetException(error);
                }
            }

            private static NavRequest _pending;                                  // single slot, latest wins (router spec §3.5)
            private static NavRequest _current;                                  // the one Reconcile is working on
            private static readonly List<NavRequest> _toSettle = new();          // decided; settled once the pump is idle
            private static bool _reconciling;
            private static int _epoch;

            /// <summary>
            /// Reconciles the chain to <paramref name="name"/>. A page it would take off that was mapped with
            /// <c>confirmLeave</c> is asked first; "stay" ends the navigation silently (spec 2026-12-12-router-leave-confirm).
            /// <paramref name="confirmLeave"/> false asks nobody and voids a question in progress — for navigations that
            /// must happen (signed out, a match ended). Use <see cref="TryOpen"/> to learn how the request ended.
            /// </summary>
            public static Awaitable Open(string name, RouteQuery query = null, bool confirmLeave = true)
            {
                CheckGuards(name);
                var request = new NavRequest(name, query, confirmLeave, typed: false);
                Submit(request);
                return request.Plain;
            }

            /// <summary>Parses <c>scheme://name?query</c> and <see cref="Open"/>s it.</summary>
            public static async Awaitable Navigate(string url, bool confirmLeave = true)
            {
                var (name, query) = ParseUrl(url);
                await Open(name, query, confirmLeave);
            }

            /// <summary>
            /// <see cref="Open"/>, telling how the request ended instead of returning silently: arrived, declined by a page's
            /// leave confirmation, dropped while the router was asking, or superseded. Guard rejections and route errors still
            /// throw, as they do from <see cref="Open"/>.
            /// </summary>
            public static Awaitable<RouteOutcome> TryOpen(string name, RouteQuery query = null, bool confirmLeave = true)
            {
                CheckGuards(name);
                var request = new NavRequest(name, query, confirmLeave, typed: true);
                Submit(request);
                return request.Typed;
            }

            /// <summary><see cref="Navigate"/>, telling how the request ended — see <see cref="TryOpen"/>.</summary>
            public static async Awaitable<RouteOutcome> TryNavigate(string url, bool confirmLeave = true)
            {
                var (name, query) = ParseUrl(url);
                return await TryOpen(name, query, confirmLeave);
            }

            private static void Submit(NavRequest request)
            {
                if (_askCts != null)
                {
                    // A page is being asked whether it may leave (spec 2026-12-12-router-leave-confirm §6): one question,
                    // one answer. What comes meanwhile — a back key the dialog does not take, a deep link, the callback
                    // itself navigating — is dropped at once rather than queued behind a person.
                    if (request.ConfirmLeave)
                    {
                        request.Settle(RouteOutcome.Dropped);
                        return;
                    }
                    // One that must happen voids the question. Queued first: voiding resumes the pump inline.
                    Queue(request);
                    VoidAsk();
                }
                else
                {
                    Queue(request);
                }
                if (!_reconciling && _pending != null) _ = Pump();
            }

            private static void Queue(NavRequest request)
            {
                if (_pending != null)
                {
                    _pending.Outcome = RouteOutcome.Superseded;
                    _toSettle.Add(_pending);
                }
                _pending = request;
            }

            private static async Awaitable Pump()
            {
                _reconciling = true;
                int epoch = _epoch;
                try
                {
                    while (_pending != null)
                    {
                        var request = _pending;
                        _pending = null;
                        _current = request;
                        try { request.Outcome = await Reconcile(request, epoch); }
                        catch (Exception ex) { request.Error = ex; }
                        if (epoch != _epoch) return;   // abandoned (Reset / teardown): it settled what this pump held
                        _current = null;
                        _toSettle.Add(request);
                    }
                }
                finally
                {
                    if (epoch == _epoch)
                    {
                        // Settled only now that the router is idle: an awaiter resumes inline and may navigate again.
                        _reconciling = false;
                        var done = _toSettle.ToArray();
                        _toSettle.Clear();
                        foreach (var request in done) request.Settle();
                    }
                }
            }

            // Stops the pump in flight (Reset / teardown): moves the epoch on so it returns when it resumes, and hands back
            // every request it held. The caller settles them once its own work is done — an awaiter resumes inline, and one
            // that navigates again must not find the chain half torn down.
            private static List<NavRequest> AbandonPump()
            {
                _epoch++;
                _reconciling = false;
                var held = new List<NavRequest>(_toSettle);
                _toSettle.Clear();
                if (_current != null)
                {
                    _current.Outcome = RouteOutcome.Superseded;
                    held.Add(_current);
                    _current = null;
                }
                if (_pending != null)
                {
                    _pending.Outcome = RouteOutcome.Superseded;
                    held.Add(_pending);
                    _pending = null;
                }
                // The pump resumes inline here if it was asking a page, sees the new epoch and returns.
                VoidAsk();
                return held;
            }

            // Reset: each request with what it recorded (the cut ones Superseded). Teardown: every one cancelled.
            private static void SettleAbandoned(List<NavRequest> held, bool cancel)
            {
                if (cancel)
                {
                    var torn = new OperationCanceledException("Router torn down");
                    foreach (var request in held) request.Fail(torn);
                }
                else
                {
                    foreach (var request in held) request.Settle();
                }
            }

            // reconnect 自检:运行时若有 routed Page/Modal 的 root 被外部销毁(场景重载,未走 Router)而
            // Router 未被告知,_chain 与 _open 脱节 —— reconcile 会静默拿到 null(RefreshTarget 跳过)或
            // 走错早退,表现为界面空白却无报错。这里 fail-fast 带指引,把沉默失效变成可见的 RouteException。
            private static void AssertChainNotStale()
            {
                foreach (var a in _chain)
                {
                    if (a.Def.Kind != RouteKind.Page && a.Def.Kind != RouteKind.Modal) continue;
                    var s = UI.Get(a.ScreenKey);
                    if (s == null || s.RootGameObject == null)
                        throw new RouteException(
                            $"Routed screen '{a.ScreenKey}' was destroyed outside the Router " +
                            "(typically a scene reload / reconnect). The Router's active chain is now " +
                            "stale, so navigation can't reconcile. Call UI.UnloadAll() at your reconnect " +
                            "boundary before re-registering routes and navigating again.");
                }
            }

            // The outcome of a request that ran to its end; an abandoned one returns Superseded, which nobody reads (the pump
            // sees the epoch moved on and AbandonPump already settled it).
            private static async Awaitable<RouteOutcome> Reconcile(NavRequest request, int epoch)
            {
                var query = request.Query;
                HashSet<ActiveNode> approved = null;   // pages that agreed to leave, for this request
                var preloaded = false;
                List<RouteNode> target;
                int k;
                while (true)
                {
                    AssertChainNotStale();
                    target = ResolveChain(request.Name);   // 校验 + 根→叶

                    // 完全相同的链路 = 无结构变化:跳过(后续 Task 6 的)临时模态清理,只刷新栈顶。
                    // 这条也保证"重复导航到正在显示的 Prompt"是 no-op,不会把它误关再重开。
                    if (SameChain(target))
                    {
                        if (_chain.Count > 0) RefreshTarget(_chain[_chain.Count - 1], query);
                        Changed?.Invoke();
                        return RouteOutcome.Arrived;
                    }

                    k = 0;
                    while (k < _chain.Count && k < target.Count
                           && _chain[k].Def.Name == target[k].Name) k++;

                    // The registered pages this would take off are asked before anything moves, the one on top first
                    // (spec 2026-12-12-router-leave-confirm §5). The route is resolved first: a navigation that cannot
                    // happen asks nobody.
                    var pages = request.ConfirmLeave ? PagesToAsk(k, approved) : null;
                    if (pages != null)
                    {
                        approved ??= new HashSet<ActiveNode>();
                        var answer = await Ask(pages, request.Name, approved);
                        if (epoch != _epoch) return RouteOutcome.Superseded;
                        if (answer == Answer.Stay) return RouteOutcome.Declined;
                        if (answer == Answer.Voided) return RouteOutcome.Superseded;
                        // All of them agreed. A person took their time: the chain and the route table are read again
                        // before acting on it — a page not asked yet would only appear if the table changed meanwhile.
                        continue;
                    }

                    // A navigation a page agreed to fetches the target's documents before anything is taken down: a
                    // target that fails to load leaves the player where they were, work and all (spec §5 step 5, RLC-D6).
                    // One that asked nobody keeps the order it always had.
                    if (approved != null && !preloaded)
                    {
                        preloaded = true;
                        for (int i = k; i < target.Count; i++)
                        {
                            if (target[i].Kind != RouteKind.Page && target[i].Kind != RouteKind.Modal) continue;
                            await EnsureLoaded(target[i]);
                            if (epoch != _epoch) return RouteOutcome.Superseded;
                        }
                        continue;   // that took time too: read the chain again
                    }
                    break;
                }

                // 先把尾部从 _chain 快照 + 移除,再 deactivate。这样若 deactivate(或 Task 6 的
                // 临时模态清理)同步触发了某个 Prompt 续体的 SelfPop,它看到自己已不在 _chain → no-op,
                // 不会与这里的链路改动撞车。
                var removed = new List<ActiveNode>();
                for (int i = k; i < _chain.Count; i++) removed.Add(_chain[i]);
                if (removed.Count > 0) _chain.RemoveRange(k, removed.Count);

                // §3.3:顶上压着的 ad-hoc 临时模态(不属 router)先关掉 —— 等价"用户先关弹窗再导航"。
                // 尾部已先于此移除,故即便 CloseAll 同步唤醒某 Prompt 续体,其 SelfPop 也已 no-op。
                // SameChain 早退路径不经过这里:重复导航到正在显示的同一链路不会误关其对话框。
                if (UI.Modal.IsAnyOpen) UI.Modal.CloseAll();

                for (int i = removed.Count - 1; i >= 0; i--)
                {
                    var a = removed[i];
                    if (Transition == RouteTransition.Sequential
                        && (a.Def.Kind == RouteKind.Page || a.Def.Kind == RouteKind.Modal))
                    {
                        // Let the exit finish before anything new is built. A teardown during
                        // the wait abandons this reconcile like one during a load would.
                        await UI.CloseAsync(a.ScreenKey);
                        if (epoch != _epoch) return RouteOutcome.Superseded;
                    }
                    else Deactivate(a);
                }

                for (int i = k; i < target.Count; i++)
                {
                    var active = await Activate(target[i], query, epoch);
                    // Abandoned while it loaded (Router.Reset / UI.UnloadAll): it opened nothing (spec
                    // 2026-11-23-close-reliability §5) — nothing to tear down either.
                    if (active == null) return RouteOutcome.Superseded;
                    if (epoch != _epoch)
                    {
                        // OnEnter 里同步发生了 teardown/Reset:_chain 已被清空,别再塞回陈旧节点。
                        // 关掉这个孤儿(Page/Modal 已 UI.Open),Prompt 释放其 CTS,避免泄漏。
                        if (active.Def.Kind == RouteKind.Page || active.Def.Kind == RouteKind.Modal)
                            UI.CloseImmediate(active.ScreenKey);   // teardown's tail: no exit
                        else
                            active.PromptCts?.Dispose();
                        return RouteOutcome.Superseded;
                    }
                    _chain.Add(active);
                    // A dialog the closed ones' cancelled code opened is still up: it moves above the routed Modal that just
                    // joined (spec 2026-12-12-modal-settle-after-close §6). The chain's other changes leave none to move —
                    // RemoveRange is followed by CloseAll, a teardown by the dialogs' teardown, SelfPop takes only Prompts.
                    if (active.Def.Kind == RouteKind.Modal) UI.Modal.Restack();
                    if (active.Def.Kind == RouteKind.Prompt) StartPrompt(active, query);
                }

                // 目标落在公共前缀里(Open 某个祖先)→ 刷新目标 OnEnter
                if (k == target.Count && _chain.Count > 0)
                    RefreshTarget(_chain[_chain.Count - 1], query);

                Changed?.Invoke();
                return RouteOutcome.Arrived;
            }

            private static bool SameChain(List<RouteNode> target)
            {
                if (target.Count != _chain.Count) return false;
                for (int i = 0; i < target.Count; i++)
                    if (_chain[i].Def.Name != target[i].Name) return false;
                return true;
            }

            private static async Awaitable<ActiveNode> Activate(RouteNode def, RouteQuery query, int epoch)
            {
                switch (def.Kind)
                {
                    case RouteKind.Page:
                    case RouteKind.Modal: return await ActivatePage(def, query, epoch);
                    case RouteKind.Tab: return ActivateTab(def, query);
                    case RouteKind.Prompt: return ActivatePrompt(def);
                    default:
                        throw new RouteException($"route '{def.Name}': kind not yet supported");
                }
            }

            private static void Deactivate(ActiveNode a)
            {
                switch (a.Def.Kind)
                {
                    case RouteKind.Page:
                        LowerForExit(a.ScreenKey);
                        UI.Close(a.ScreenKey);
                        break;
                    case RouteKind.Modal:
                        UI.Close(a.ScreenKey);
                        break;
                    case RouteKind.Prompt:
                        a.Deactivated = true;          // 告诉 SelfPop 让位:reconcile 负责移除
                        a.PromptCts?.Cancel();
                        a.PromptCts?.Dispose();
                        break;
                }
            }

            private static void RefreshTarget(ActiveNode a, RouteQuery query)
            {
                if (a.Def.OnEnter == null) return;
                var screen = UI.Get(a.ScreenKey);
                if (screen != null) a.Def.OnEnter(screen, query);
            }

            // —— Page / Modal ——
            // Null when the navigation was abandoned while its screen loaded: nothing opened, no layer, no OnEnter.
            private static async Awaitable<ActiveNode> ActivatePage(RouteNode def, RouteQuery query, int epoch)
            {
                var screenName = await EnsureLoaded(def);
                if (epoch != _epoch) return null;
                var role = def.Kind == RouteKind.Modal ? ScreenSfxRole.Modal : ScreenSfxRole.Screen;
                var screen = UI.OpenCore(screenName, role, cue: false);
                // Before OnEnter, so the hook sees (and may adjust) the final order. The node is not
                // in _chain yet: everything in it is this node's ancestry.
                ApplyRouteLayer(def, screen, _chain.Count);
                // Its open cue now that it is on its layer, and before OnEnter (a dialog that opens there comes after) — spec
                // 2026-11-23-ui-sfx-cues §7.10. A navigation that went stale during the load never gets here.
                screen.RaiseSfxOpen();
                def.OnEnter?.Invoke(screen, query);
                return new ActiveNode { Def = def, ScreenKey = screenName };
            }

            // —— Tab —— 宿主 = 链路里最近的已激活 Page/Modal(此刻已在 _chain 中,因 bottom-up 激活)
            private static ActiveNode ActivateTab(RouteNode def, RouteQuery query)
            {
                var hostKey = ResolveHostScreenKey(def);
                var host = UI.Get(hostKey)
                    ?? throw new RouteException(
                        $"tab route '{def.Name}': host screen '{hostKey}' not open");
                PromptUGUI.Controls.Tab tab;
                try { tab = host.Get<PromptUGUI.Controls.Tab>(def.TabId); }
                catch (Exception ex)
                {
                    throw new RouteException(
                        $"tab route '{def.Name}': tab '{def.TabId}' not found in host '{hostKey}'", ex);
                }
                tab.IsOn = true;
                def.OnEnter?.Invoke(host, query);
                return new ActiveNode { Def = def, ScreenKey = hostKey };
            }

            private static string ResolveHostScreenKey(RouteNode tabDef)
            {
                for (int i = _chain.Count - 1; i >= 0; i--)
                    if (_chain[i].Def.Kind == RouteKind.Page || _chain[i].Def.Kind == RouteKind.Modal)
                        return _chain[i].ScreenKey;
                throw new RouteException(
                    $"tab route '{tabDef.Name}': no Page/Modal host ancestor active");
            }

            // —— Prompt —— 无 src,由 run handler 支撑;入链后由 StartPrompt 起跑。
            private static ActiveNode ActivatePrompt(RouteNode def)
            {
                return new ActiveNode
                {
                    Def = def,
                    PromptCts = new System.Threading.CancellationTokenSource(),
                };
            }

            private static void StartPrompt(ActiveNode node, RouteQuery query)
            {
                _ = RunPrompt(node, query);
            }

            private static async Awaitable RunPrompt(ActiveNode node, RouteQuery query)
            {
                try
                {
                    await node.Def.Run(query, node.PromptCts.Token);
                }
                catch (OperationCanceledException) { /* 被导航走 */ }
                catch (Exception ex)
                {
                    UnityEngine.Debug.LogError($"prompt route '{node.Def.Name}' run failed: {ex}");
                }
                finally
                {
                    SelfPop(node);
                }
            }

            // run 正常结束 → 自动出栈(仅当它仍是栈顶且未被 reconcile 接管移除)。
            private static void SelfPop(ActiveNode node)
            {
                if (node.Deactivated) return;   // reconcile 正在移除它
                if (_chain.Count > 0 && _chain[_chain.Count - 1] == node)
                {
                    _chain.RemoveAt(_chain.Count - 1);
                    node.PromptCts?.Dispose();
                    Changed?.Invoke();
                }
            }

            /// <summary>
            /// A routed Modal's answer to an Escape that <see cref="EscapeChain"/> routed here (after
            /// the tutorial gate, any open popup and any ad-hoc dialog): when the top of the chain is
            /// a Modal, go back. Anything else on top — a Page, or a Tab / Prompt over a Modal — leaves
            /// the press unconsumed, as before. A guard that rejects the navigation makes
            /// <see cref="Back"/> throw synchronously; the press is still spent.
            /// </summary>
            internal static bool TryHandleEscape()
            {
                if (_chain.Count == 0 || _chain[_chain.Count - 1].Def.Kind != RouteKind.Modal) return false;
                try
                {
                    _ = Back();
                }
                catch (NavigationRejectedException)
                {
                    // A guard said no (a running tutorial does this) — nothing else should act on it.
                }
                return true;
            }

            /// <summary>Whether <paramref name="screen"/> is a routed Page in the chain (spec 2026-10-19 §4.9).</summary>
            internal static bool IsRoutedPage(Screen screen)
            {
                if (screen == null) return false;
                foreach (var node in _chain)
                    if (node.Def.Kind == RouteKind.Page && UI.Get(node.ScreenKey) == screen) return true;
                return false;
            }

            /// <summary>The highest routed Modal's Screen in the chain, or null.</summary>
            internal static Screen TopModalScreen
            {
                get
                {
                    for (var i = _chain.Count - 1; i >= 0; i--)
                        if (_chain[i].Def.Kind == RouteKind.Modal) return UI.Get(_chain[i].ScreenKey);
                    return null;
                }
            }

            // 加载 def.Src 一次,解析出要 Open 的 screen 名。
            // One load per src at a time: a navigation that comes while the same src is still loading — after a
            // Router.Reset abandoned the one that started it — waits for that load instead of loading it a second time,
            // which would find the screen already loaded (spec 2026-11-23-close-reliability §5, A6).
            private static readonly Dictionary<string, List<AwaitableCompletionSource>> _loadingSrcs = new();

            private static async Awaitable<string> EnsureLoaded(RouteNode def)
            {
                if (!_loadedSrcs.Contains(def.Src))
                {
                    if (_loadingSrcs.TryGetValue(def.Src, out var loading))
                    {
                        var mine = new AwaitableCompletionSource();
                        loading.Add(mine);
                        await mine.Awaitable;
                    }
                    else
                    {
                        var waiters = new List<AwaitableCompletionSource>();
                        _loadingSrcs[def.Src] = waiters;
                        Exception failed = null;
                        try
                        {
                            var names = await UI.LoadDocumentAsync(def.Src);
                            _loadedSrcs.Add(def.Src);
                            if (names.Count == 1) _srcSingleScreen[def.Src] = names[0];
                        }
                        catch (Exception ex)
                        {
                            failed = ex;
                            throw;
                        }
                        finally
                        {
                            // A teardown in between may have started a new load of the same src: leave that one be.
                            if (_loadingSrcs.TryGetValue(def.Src, out var current) && current == waiters)
                                _loadingSrcs.Remove(def.Src);
                            foreach (var w in waiters)
                            {
                                if (failed != null) w.TrySetException(failed);
                                else w.TrySetResult();
                            }
                        }
                    }
                }
                if (!string.IsNullOrEmpty(def.Screen)) return def.Screen;
                if (_srcSingleScreen.TryGetValue(def.Src, out var single)) return single;
                throw new RouteException(
                    $"route '{def.Name}': src '{def.Src}' has multiple screens; specify screen=");
            }

            /// <summary>
            /// A page or routed modal of the chain closed directly (<c>screen.Close()</c> / <c>Dispose()</c>, spec
            /// 2026-11-23-close-reliability §3): UI forgets it, the chain does not — say so once, at the call.
            /// </summary>
            internal static void WarnIfRouted(string screenKey, Screen screen)
            {
                foreach (var a in _chain)
                {
                    if ((a.Def.Kind != RouteKind.Page && a.Def.Kind != RouteKind.Modal) || a.ScreenKey != screenKey) continue;
                    UnityEngine.Debug.LogWarning(
                        $"[PromptUGUI] Screen '{screenKey}' is a routed page: closing it directly leaves its route in " +
                        "UI.Router's chain, and the next navigation fails. Navigate with UI.Router.Back() / " +
                        "UI.Router.Open() instead.",
                        screen.RootGameObject);
                    return;
                }
            }

            // UI.UnloadAll 调用:取消 prompt/清 router 链路;链路屏在 _open 里由 UnloadAll 的
            // _open 循环统一销毁。保留注册表(配置)。
            internal static void CancelAllForTeardown()
            {
                var held = AbandonPump();
                foreach (var a in _chain)
                {
                    a.Deactivated = true;          // 防止 SelfPop 续体在 Cancel 同步回调里修改 _chain
                    a.PromptCts?.Cancel();
                    a.PromptCts?.Dispose();
                }
                _chain.Clear();
                _loadedSrcs.Clear();
                _loadingSrcs.Clear();   // their loads end in OperationCanceledException (UI's load generation moved on)
                _srcSingleScreen.Clear();
                SettleAbandoned(held, cancel: true);
            }

            // UI.ResetForTests 调用:teardown + 清注册表 + 复位 Scheme/Changed。
            internal static void ResetForTestsInternal()
            {
                CancelAllForTeardown();
                _routes.Clear();
                _guards.Clear();
                _bypassGuardsOnce = false;
                Scheme = null;
                Changed = null;
                Transition = RouteTransition.Overlap;
                ResetLayeringForTests();
            }
        }
    }
}
