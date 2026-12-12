using System;
using System.Collections.Generic;
using PromptUGUI.Application.Modals;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace PromptUGUI.Application
{
    public static partial class UI
    {
        [NoAutoStaticsCleanup]
        public static class Modal
        {
            private sealed class Slot
            {
                public readonly IModalEntry Entry;
                public readonly Screen Screen;
                public readonly string Key;
                public ModalEscapeListener Escape;
                public UnityEngine.GameObject PrevSelected;
                public Slot(IModalEntry entry, Screen screen, string key)
                {
                    Entry = entry; Screen = screen; Key = key;
                }
            }

            private static readonly List<Slot> _stack = new();           // 自底向上
            private static readonly Queue<IModalEntry> _waiting = new();  // Queued,等栈空
            private static readonly Queue<IModalEntry> _pending = new();  // 待实例化
            private static bool _materializing;
            private static IModalEntry _inFlight;
            // 每次 teardown（CancelAllForTeardown / CloseAll）自增。MaterializePump 启动时
            // 快照一份；快照与当前值不符即说明自己已被 teardown 抛弃，必须立刻退出、不再触碰
            // 任何共享状态，把所有权让给 teardown 之后新起的 pump。
            private static int _materializeEpoch;
            // What the last teardown cancelled: settled once UI.UnloadAll / UI.ResetForTests has finished (spec
            // 2026-12-12-modal-settle-after-close §4.2), so the cancelled code finds a UI that is torn down, not half of one.
            private static readonly List<IModalEntry> _tornDown = new();

            public static int SortingOrderBase { get; set; } = 1000;

            // A queued entry already settled (its token cancelled it while it waited) is skipped when its turn comes:
            // it is not counted (spec 2026-12-12-modal-settle-after-close MSC-D8).
            public static int QueuedCount =>
                _stack.Count + Live(_waiting) + Live(_pending) + (_inFlight is { Resolved: false } ? 1 : 0);

            private static int Live(IEnumerable<IModalEntry> entries)
            {
                var n = 0;
                foreach (var entry in entries)
                    if (!entry.Resolved) n++;
                return n;
            }

            public static bool IsAnyOpen => _stack.Count > 0;

            /// <summary>测试 / 诊断用:当前栈顶 modal 的 Screen,无则 null。</summary>
            internal static Screen TopScreen =>
                _stack.Count > 0 ? _stack[_stack.Count - 1].Screen : null;

            public static Awaitable<TResult> OpenAsync<TResult>(
                ModalRequest<TResult> request, ModalMode mode = ModalMode.Popup,
                System.Threading.CancellationToken ct = default)
            {
                if (request == null) throw new ArgumentNullException(nameof(request));
                var (entry, awaitable) = ModalEntry<TResult>.Create(request);
                if (ct.CanBeCanceled)
                {
                    // The token may be cancelled on any thread — CancelAfter's timer, a worker — and the dialog closes on the
                    // main thread (spec 2026-11-23-close-reliability §4). Cancelled on the main thread, it still closes at once.
                    // Compared by thread, not by context: the token runs its callbacks in the ExecutionContext captured at
                    // Register, which carries a copy of the synchronization context rather than this one.
                    var main = System.Threading.SynchronizationContext.Current;
                    var mainThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
                    entry.HoldTokenRegistration(ct.Register(() =>
                    {
                        var cancelled = new OperationCanceledException(ct);
                        if (main == null || System.Threading.Thread.CurrentThread.ManagedThreadId == mainThread)
                            CancelEntry(entry, cancelled);
                        else
                            main.Post(_ => CancelEntry(entry, cancelled), null);
                    }));
                }
                if (mode == ModalMode.Queued)
                {
                    // Behind every dialog already waiting, and PromoteWaiting decides — also for one opened by the code
                    // after an await, which runs while the stack is empty and the queue not yet promoted (spec
                    // 2026-12-12-modal-settle-after-close §5; modal-layering spec §3.3's idle includes an empty queue).
                    _waiting.Enqueue(entry);
                    PromoteWaiting();
                }
                else
                {
                    QueueForMaterialize(entry);
                }
                return awaitable;
            }

            internal static int TokenRegistrationsForTests => ModalTokenRegistrations.Live;

            /// <summary>Tests: runs while a dialog leaves the stack, before its Screen closes — a clean-up that throws.</summary>
            internal static Action<Screen> OnTakeOffForTests;

            // 取消某个 entry,不论它在 stack / pending / inflight / waiting 哪一态(spec 2026-12-12-modal-settle-after-close §4)。
            // 在 stack 上 → 同 close:记下 → 收尾(弹栈、关 Screen、还原导航)→ 结算 → 提升等待队列。
            // 其余态 → 记下即结算;pump 与 PromoteWaiting 出队时跳过 Resolved。
            internal static void CancelEntry(IModalEntry entry, Exception ex)
            {
                if (!entry.MarkCancelled(ex)) return;
                var slot = SlotOf(entry);
                if (slot != null) Retire(slot, closeScreen: true);
                else entry.Settle();
            }

            private static Slot SlotOf(IModalEntry entry)
            {
                foreach (var slot in _stack)
                    if (slot.Entry == entry) return slot;
                return null;
            }

            // dialog 系统完全空闲:无在屏、无待实例化、无 in-flight、pump 未运行。
            private static bool IsIdle() =>
                _stack.Count == 0 && _pending.Count == 0 && _inFlight == null && !_materializing;

            private static void QueueForMaterialize(IModalEntry entry)
            {
                _pending.Enqueue(entry);
                if (!_materializing) _ = MaterializePump();
            }

            private static async Awaitable MaterializePump()
            {
                if (_materializing) return;
                _materializing = true;
                int epoch = _materializeEpoch;
                try
                {
                    while (_pending.Count > 0)
                    {
                        // await 期间若发生过 teardown，本 pump 已被抛弃 —— 立刻退出：
                        // 既不消费新 entry，也不在下面的 finally 里清共享状态。
                        if (epoch != _materializeEpoch) return;

                        var entry = _pending.Dequeue();
                        if (entry.Resolved) continue;       // CloseAll 在实例化前取消
                        _inFlight = entry;
                        Slot slot = null;
                        try
                        {
                            // 不变量:这是 pump 里唯一的 await,且必须在 _stack.Add 之前。
                            // CloseAll / CancelAllForTeardown 取消 _inFlight 时靠这点保证
                            // 被取消的 entry 此刻还没建出 slot/screen —— 在 _stack.Add 之后
                            // 再加 await 会让被取消的 slot 漏在栈里、泄漏 GameObject。
                            await ModalDocCache.EnsureLoaded(entry.XmlSrc);
                            if (entry.Resolved) continue;   // CloseAll 在 await 期间取消

                            // A dialog appearing over an open popup closes it (spec 2026-10-18 §4.5) —
                            // before the selection is captured, so the dialog remembers the popup's
                            // handle rather than a row of a panel that is about to go.
                            Controls.Internal.PopupChain.DismissBelow(
                                SortingOrderBase + Router.RoutedModalCount + _stack.Count);
                            // A host reacting to that close may have torn the stack down.
                            if (epoch != _materializeEpoch) return;
                            if (entry.Resolved) continue;

                            // Capture the pre-open selection BEFORE screen.Open() runs
                            // ApplyInitialFocus() and changes EventSystem.currentSelectedGameObject.
                            UnityEngine.GameObject prevSelected = null;
                            if (UI.Navigation.IsEnabled)
                            {
                                // EventSystem.current is null in EditMode (no game loop);
                                // mirror the Screen.FindEventSystem / UI.Navigation fallback.
                                var esNow = UnityEngine.EventSystems.EventSystem.current
                                            ?? UnityEngine.Object.FindAnyObjectByType<UnityEngine.EventSystems.EventSystem>();
                                prevSelected = esNow != null ? esNow.currentSelectedGameObject : null;
                            }

                            var (screen, key) = OpenModalScreen(entry.XmlSrc);
                            // Remembered before Bind: a dialog answered, cancelled or closed inside its own Bind /
                            // configure gives the focus back like any other (spec 2026-12-12-modal-settle-after-close §7).
                            slot = new Slot(entry, screen, key) { PrevSelected = prevSelected };
                            _stack.Add(slot);

                            // Above every routed Modal too (router spec §12): those take the band's
                            // first values. Restack keeps every dialog there when the stack or the
                            // routed Modals change (spec 2026-12-12-modal-settle-after-close §6).
                            var canvas = screen.RootGameObject.GetComponent<Canvas>();
                            canvas.overrideSorting = true;
                            canvas.sortingOrder = SortingOrderBase + Router.RoutedModalCount + _stack.Count - 1;

                            var capturedSlot = slot;
                            // A key source only: what the press does is EscapeChain's decision.
                            slot.Escape = screen.RootGameObject.AddComponent<ModalEscapeListener>();

                            // A dialog, now that it is on the modal band (spec 2026-11-23-ui-sfx-cues §7.10). The other
                            // users of OpenModalScreen — Loading, toasts, the tutorial overlay — stay silent.
                            screen.SfxRole = ScreenSfxRole.Modal;
                            screen.RaiseSfxOpen();

                            entry.RunBind(screen, () => Retire(capturedSlot, closeScreen: true));
                            // Answered, cancelled or closed inside Bind / configure: it has left the stack already, and
                            // there is nothing to cage or focus (spec §7).
                            if (!_stack.Contains(slot)) continue;

                            if (UI.Navigation.IsEnabled)
                            {
                                // Cage directional nav inside this modal — Bind has finalized which
                                // buttons are shown, so the geometric neighbours wire up correctly.
                                // Without this, uGUI's scene-wide search lets a modal button's
                                // neighbour be a control on the page behind it (focus escapes, then
                                // the trap snaps back to the first button → "stuck on OK").
                                screen.ConfineNavigationToSelf();
                                // Re-apply after RunBind: Bind may show/hide buttons, so the
                                // initial focus set by screen.Open() might be on a now-hidden
                                // control. This ensures the first *visible* focusable is selected.
                                screen.ApplyInitialFocus();
                                UI.Navigation.ContainmentRoot = screen.RootGameObject;  // trap 到本模态
                            }

                            RefreshTopListener();   // 激活刚压入的新栈顶,禁用原栈顶的 ESC listener
                        }
                        catch (Exception ex)
                        {
                            // The Open(...) awaitable is faulted below (MarkCancelled), but callers commonly
                            // await fire-and-forget (or in an async void), and an unobserved Awaitable drops
                            // its exception silently — so the modal just "never opens" with no diagnostic.
                            // Surface it. Cancellation is normal control flow, not a failure, so skip it.
                            if (ex is not OperationCanceledException)
                                Debug.LogError($"[PromptUGUI] Modal '{entry.XmlSrc}' failed to open; its " +
                                               $"Open(...) awaitable is faulted with this exception:\n{ex}");
                            entry.MarkCancelled(ex);
                            // Off the stack first, settled after (spec §4); a slot Bind already took off is left alone.
                            if (slot != null) Retire(slot, closeScreen: true);
                            else entry.Settle();
                        }
                        finally
                        {
                            // epoch 不符 = 已被 teardown 抛弃，_inFlight 现归新 pump，别动。
                            if (epoch == _materializeEpoch) _inFlight = null;
                        }
                    }
                }
                finally
                {
                    // 只有仍持有当前 epoch 的 pump 才负责清 latch —— 被抛弃的 pump 去清会
                    // 误伤 teardown 之后新起 pump 的状态。
                    if (epoch == _materializeEpoch)
                    {
                        _materializing = false;
                        PromoteWaiting();
                    }
                }
            }

            /// <summary>
            /// The top dialog's answer to an Escape that <see cref="EscapeChain"/> routed here (after
            /// the tutorial gate and any open popup). False when no dialog is open. A dialog that
            /// refuses to close (an OK-only box) still owns the press.
            /// </summary>
            internal static bool TryHandleEscape()
            {
                if (_stack.Count == 0) return false;
                var slot = _stack[_stack.Count - 1];
                if (slot.Entry.TryEscape()) Retire(slot, closeScreen: true);
                return true;
            }

            // A dialog leaves (spec 2026-12-12-modal-settle-after-close §3): its slot comes off the stack, its Screen
            // closes, navigation goes back, the Escape listeners follow — and only then does the awaiter get the outcome
            // recorded on the entry, because it resumes inside that call and must find the dialog gone. The waiting queue
            // moves last. Settling and promoting sit in finally blocks: a clean-up that throws leaves no await hanging
            // and no queued dialog stuck.
            private static void Retire(Slot slot, bool closeScreen)
            {
                try
                {
                    TakeOff(slot, closeScreen);
                }
                finally
                {
                    try
                    {
                        slot.Entry.Settle();
                    }
                    finally
                    {
                        PromoteWaiting();
                    }
                }
            }

            // Takes a slot off the stack: its Screen closes (unless it is closing already), navigation goes back, the
            // listeners follow. A slot no longer on the stack is left alone.
            private static void TakeOff(Slot slot, bool closeScreen)
            {
                var index = _stack.IndexOf(slot);
                if (index < 0) return;
                var wasTop = index == _stack.Count - 1;
                _stack.RemoveAt(index);
                OnTakeOffForTests?.Invoke(slot.Screen);
                if (closeScreen) CloseModalScreen(slot.Key);   // 销毁 Screen GameObject(有退场动画则成幽灵)
                AfterSlotGone(slot, index, wasTop);
                RefreshTopListener();
                Restack();
            }

            /// <summary>
            /// Puts every dialog on the value its place gives it: above the routed Modals, one apart (spec
            /// 2026-12-12-modal-settle-after-close §6). A value is right only when it is computed: a layer leaving the
            /// middle, a routed Modal joining or leaving the chain under dialogs that stay, left them level or upside down.
            /// The router calls it when its chain changes.
            /// </summary>
            internal static void Restack()
            {
                var bottom = SortingOrderBase + Router.RoutedModalCount;
                for (int i = 0; i < _stack.Count; i++)
                {
                    var root = _stack[i].Screen.RootGameObject;
                    if (root == null) continue;
                    var canvas = root.GetComponent<Canvas>();
                    var order = bottom + i;
                    if (canvas.sortingOrder == order) continue;
                    var up = order > canvas.sortingOrder;
                    canvas.sortingOrder = order;
                    // A popup open in it was placed against the old value: moved up, its catcher would sit level with
                    // the dialog. Moving down leaves it above.
                    if (up)
                        Controls.Internal.PopupChain.DismissUnder(root.transform,
                            Controls.Internal.PopupCloseReason.Covered);
                }
            }

            /// <summary>
            /// A dialog's Screen was closed by something other than the dialog — <c>screen.CloseAsync()</c> / <c>Dispose()</c>
            /// on the <c>IScreen</c> a <c>configure</c> hook got, or its root destroyed (spec 2026-11-23-close-reliability §3).
            /// Its await settles as cancelled, like <see cref="CloseAll"/>, and its slot goes without closing the Screen again.
            /// </summary>
            /// <remarks>
            /// Called from the Screen's own close, before it seals or destroys anything: the stack, the navigation and the
            /// listeners are put right before the await settles, but the Screen is still closing then (spec
            /// 2026-12-12-modal-settle-after-close MSC-D6).
            /// </remarks>
            internal static void OnScreenClosedOutside(Screen screen)
            {
                Slot slot = null;
                foreach (var s in _stack)
                    if (ReferenceEquals(s.Screen, screen)) { slot = s; break; }
                if (slot == null) return;
                slot.Entry.MarkCancelled(new OperationCanceledException("The dialog's Screen was closed directly"));
                Retire(slot, closeScreen: false);   // it is being closed already
            }

            // The tail of a slot leaving the stack: navigation back to the dialog under it, or to the page. A layer under
            // the top one moves nothing — the focus is in the dialog still up — but what the layer above it remembered was
            // inside it, so that one takes over its memory (spec 2026-12-12-modal-settle-after-close §7).
            private static void AfterSlotGone(Slot slot, int index, bool wasTop)
            {
                if (!UI.Navigation.IsEnabled) return;
                if (!wasTop)
                {
                    if (index < _stack.Count) _stack[index].PrevSelected = slot.PrevSelected;
                    return;
                }
                RestoreNavigation(slot.PrevSelected);
            }

            // The cage goes to the new top (or away), the focus back to where it was before the dialog that left came up.
            private static void RestoreNavigation(GameObject prevSelected)
            {
                if (!UI.Navigation.IsEnabled) return;
                UI.Navigation.ContainmentRoot = _stack.Count > 0
                    ? _stack[_stack.Count - 1].Screen.RootGameObject : null;  // 还原到新栈顶或解除
                // EventSystem.current is null in EditMode; mirror Screen.FindEventSystem fallback.
                var es = UnityEngine.EventSystems.EventSystem.current
                         ?? UnityEngine.Object.FindAnyObjectByType<UnityEngine.EventSystems.EventSystem>();
                if (es != null && prevSelected != null)
                    es.SetSelectedGameObject(prevSelected);
            }

            private static void RefreshTopListener()
            {
                for (int i = 0; i < _stack.Count; i++)
                {
                    var esc = _stack[i].Escape;
                    if (esc != null) esc.enabled = (i == _stack.Count - 1);
                }
            }

            // 栈彻底空了 → 从等待队列拉下一个 Queued modal 作新栈底。
            private static void PromoteWaiting()
            {
                if (!IsIdle()) return;
                while (_waiting.Count > 0)
                {
                    var next = _waiting.Dequeue();
                    if (next.Resolved) continue;
                    QueueForMaterialize(next);
                    return;
                }
            }

            // teardown 收尾：此刻可能还有一个 MaterializePump 挂在它唯一的 await 上。自增
            // epoch 让那个 pump 恢复时立刻退出；清掉 latch / _inFlight，使 teardown 之后的
            // QueueForMaterialize 能正常起一个新 pump。调用方须已清空 _pending / _waiting / _stack。
            private static void AbandonInFlightPump()
            {
                _materializeEpoch++;
                _materializing = false;
                _inFlight = null;
            }

            /// <remarks>
            /// Everything is taken down first — the stack emptied, the queues cleared, the Screens closed, the navigation given
            /// back — and every await settles after that (spec 2026-12-12-modal-settle-after-close §4.1): a dialog the
            /// cancelled code opens is a new one, and stays.
            /// </remarks>
            public static void CloseAll()
            {
                var slots = _stack.ToArray();
                var taken = TakeAll(new OperationCanceledException("Modal cancelled (CloseAll)"));
                try
                {
                    // Top first, as they always closed. A dialog opened meanwhile (by an OnClosing hook) keeps its cage.
                    for (int i = slots.Length - 1; i >= 0; i--) CloseModalScreen(slots[i].Key);
                    if (slots.Length > 0 && _stack.Count == 0) RestoreNavigation(slots[0].PrevSelected);
                }
                finally
                {
                    SettleAll(taken);
                }
            }

            // UI.UnloadAll / UI.ResetForTests 调用:记下取消、清空,但不关 Screen —— modal Screen 在 UI._open 里,由 teardown
            // 的 _open 循环统一关。结算由 SettleTornDown 在 teardown 的最后做(spec 2026-12-12-modal-settle-after-close §4.2)。
            internal static void CancelAllForTeardown()
            {
                var hadStack = _stack.Count > 0;
                _tornDown.AddRange(TakeAll(new OperationCanceledException("Modal cancelled (UI teardown)")));
                // The pages go too: no focus to give back, but no cage left on a dialog that is gone.
                if (hadStack) UI.Navigation.ContainmentRoot = null;
            }

            /// <summary>Settles what the teardown cancelled. UI.UnloadAll / UI.ResetForTests call it last.</summary>
            internal static void SettleTornDown()
            {
                if (_tornDown.Count == 0) return;
                var taken = new List<IModalEntry>(_tornDown);
                _tornDown.Clear();
                SettleAll(taken);
            }

            // Records every dialog still owed an outcome as cancelled — the stack from the top, then the one loading, the
            // ones about to load, the ones waiting: the order they were always cancelled in — and empties the system.
            // Nothing settles here.
            private static List<IModalEntry> TakeAll(Exception ex)
            {
                var taken = new List<IModalEntry>();
                for (int i = _stack.Count - 1; i >= 0; i--) Take(_stack[i].Entry);
                if (_inFlight != null) Take(_inFlight);
                foreach (var entry in _pending) Take(entry);
                foreach (var entry in _waiting) Take(entry);
                _stack.Clear();
                _pending.Clear();
                _waiting.Clear();
                AbandonInFlightPump();
                return taken;

                void Take(IModalEntry entry)
                {
                    if (entry.MarkCancelled(ex)) taken.Add(entry);
                }
            }

            // In order, each once. One that throws (a continuation keeps its own exception, so it should not) does not keep
            // the rest waiting.
            private static void SettleAll(List<IModalEntry> taken)
            {
                foreach (var entry in taken)
                {
                    try
                    {
                        entry.Settle();
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }
                }
            }

#if UNITY_EDITOR
            internal static void InvalidateCacheForEditor(string src) =>
                ModalDocCache.Invalidate(src);
#endif
        }
    }
}
