using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace PromptUGUI.Application
{
    public static partial class UI
    {
        public static partial class Router
        {
            // ── Leave confirmation (spec 2026-12-12-router-leave-confirm) ───────────────────────────────────────────
            //
            // A Page / Modal route mapped with confirmLeave is asked before a navigation takes it off the chain. Reconcile
            // asks once the target is resolved and before anything moves: a "stay" leaves the chain, the screens, open
            // dialogs and running prompts exactly as they were.

            private enum Answer { Leave, Stay, Voided }

            // Non-null while the router waits for a page's answer — the asking phase (spec §6). Cancelling it voids the
            // question: the pump goes on at once, whatever the callback does next.
            private static CancellationTokenSource _askCts;

            // Voids the question in progress, if any: the callback's token is cancelled (its dialog closes, when it was
            // given the token) and the pump stops waiting at once — the registration answers Voided, inline.
            private static void VoidAsk()
            {
                var cts = _askCts;
                if (cts == null) return;
                _askCts = null;
                cts.Cancel();
            }

            // The registered pages among the ones a navigation takes off (_chain[k..]), top-down: the one the player
            // looks at first. Null when there is nobody to ask.
            private static List<ActiveNode> PagesToAsk(int k, HashSet<ActiveNode> approved)
            {
                List<ActiveNode> pages = null;
                for (int i = _chain.Count - 1; i >= k; i--)
                {
                    var node = _chain[i];
                    if (node.Def.ConfirmLeave == null) continue;   // only Map (Page / Modal) registers one
                    if (approved != null && approved.Contains(node)) continue;
                    (pages ??= new List<ActiveNode>()).Add(node);
                }
                return pages;
            }

            // Asks each page in turn; the first "stay" ends it. Every page that agrees joins `approved`, so a page is
            // asked once per request even when Reconcile checks the chain again and asks the rest.
            private static async Awaitable<Answer> Ask(List<ActiveNode> pages, string to, HashSet<ActiveNode> approved)
            {
                var cts = new CancellationTokenSource();
                _askCts = cts;
                try
                {
                    foreach (var page in pages)
                    {
                        var answer = await AnswerOf(page, to, cts);
                        if (answer != Answer.Leave) return answer;
                        approved.Add(page);
                    }
                    return Answer.Leave;
                }
                finally
                {
                    if (_askCts == cts) _askCts = null;
                    // Not disposed: a callback that outlives a voided question may still register on its token.
                }
            }

            // One page's answer, raced against the question being voided: the router never waits on a callback it no
            // longer needs. The callback's awaitable is still awaited exactly once (Awaitable is pooled), by Observe.
            private static Awaitable<Answer> AnswerOf(ActiveNode page, string to, CancellationTokenSource cts)
            {
                var result = new AwaitableCompletionSource<Answer>();
                Awaitable<bool> pending;
                try
                {
                    pending = page.Def.ConfirmLeave(UI.Get(page.ScreenKey), to, cts.Token)
                        ?? throw new InvalidOperationException("confirmLeave returned null; return an Awaitable<bool>.");
                }
                catch (Exception ex)
                {
                    LogLeaveFailure(page, ex);
                    result.SetException(ex);
                    return result.Awaitable;
                }
                // Registered after the call: a question voided inside it (the callback reset the router) answers here.
                var voided = cts.Token.Register(() => result.TrySetResult(Answer.Voided));
                _ = Observe(pending, page, cts, result, voided);
                return result.Awaitable;
            }

            private static async Awaitable Observe(Awaitable<bool> pending, ActiveNode page, CancellationTokenSource cts,
                AwaitableCompletionSource<Answer> result, CancellationTokenRegistration voided)
            {
                try
                {
                    var leave = await pending;
                    result.TrySetResult(leave ? Answer.Leave : Answer.Stay);
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    // Voided: answered already.
                }
                catch (OperationCanceledException)
                {
                    // Its dialog was closed from elsewhere (UI.Modal.CloseAll): no answer is no permission to leave.
                    result.TrySetResult(Answer.Stay);
                }
                catch (Exception ex)
                {
                    LogLeaveFailure(page, ex);
                    result.TrySetException(ex);
                }
                finally
                {
                    voided.Dispose();
                }
            }

            // A navigation that fires and forgets (Escape's `_ = Back()`, a button) would lose the error: it is logged
            // here as well as handed to the request.
            private static void LogLeaveFailure(ActiveNode page, Exception ex)
            {
                var root = UI.Get(page.ScreenKey)?.RootGameObject;
                Debug.LogError(
                    $"[PromptUGUI] Route '{page.Def.Name}': its confirmLeave failed, so the navigation does not happen.\n{ex}",
                    root);
            }
        }
    }
}
