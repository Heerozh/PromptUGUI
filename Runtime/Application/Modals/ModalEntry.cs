using System;
using PromptUGUI.Application;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace PromptUGUI.Application.Modals
{
    // Non-generic queue entry interface — lets UI.Modal.cs work without referencing
    // the generic ModalRequest<TResult> type.
    //
    // An outcome goes in two steps (spec 2026-12-12-modal-settle-after-close §2 / §10). It is first recorded: the entry is
    // Resolved, its token let go, the answer or the exception kept. It is settled — handed to the awaiter — only once
    // UI.Modal has taken the dialog off the stack: the awaiting code resumes inside the settle call, and must find the
    // dialog gone.
    internal interface IModalEntry
    {
        public string XmlSrc { get; }

        /// <summary>
        /// Runs the request's Bind, then the caller's Configure. The request's close callback records the answer and calls
        /// <paramref name="onAnswered"/>; it settles nothing.
        /// </summary>
        public void RunBind(IScreen screen, Action onAnswered);

        /// <summary>Records the request's answer to Escape. False when it refuses Escape or already has an outcome.</summary>
        public bool TryEscape();

        /// <summary>Records a cancellation. False when the entry already has an outcome.</summary>
        public bool MarkCancelled(Exception ex);

        /// <summary>Hands the recorded outcome to the awaiter, once. Nothing recorded yet, or handed already: nothing.</summary>
        public void Settle();

        public bool Resolved { get; }
        /// <summary>The registration on the caller's CancellationToken: disposed when this entry's outcome is recorded.</summary>
        public void HoldTokenRegistration(System.Threading.CancellationTokenRegistration registration);
    }

    // How many token registrations dialogs hold right now (test seam: a long-lived token must not collect them).
    [NoAutoStaticsCleanup]
    internal static class ModalTokenRegistrations
    {
        internal static int Live;
    }

    internal sealed class ModalEntry<TResult> : IModalEntry
    {
        private readonly ModalRequest<TResult> _request;
        private readonly AwaitableCompletionSource<TResult> _tcs = new();

        public bool Resolved { get; private set; }
        public string XmlSrc => _request.XmlSrc;
        public Awaitable<TResult> Awaitable => _tcs.Awaitable;

        private ModalEntry(ModalRequest<TResult> request) { _request = request; }

        private System.Threading.CancellationTokenRegistration _tokenRegistration;
        private bool _holdsToken;

        public void HoldTokenRegistration(System.Threading.CancellationTokenRegistration registration)
        {
            // Already settled: a token cancelled before the dialog was asked for runs its callback inside Register.
            if (Resolved)
            {
                registration.Dispose();
                return;
            }
            _tokenRegistration = registration;
            _holdsToken = true;
            ModalTokenRegistrations.Live++;
        }

        // Settled, whichever way: a long-lived token keeps no callback for a dialog that is gone.
        private void ReleaseToken()
        {
            if (!_holdsToken) return;
            _holdsToken = false;
            var registration = _tokenRegistration;
            _tokenRegistration = default;
            ModalTokenRegistrations.Live--;
            registration.Dispose();
        }

        internal static (IModalEntry entry, Awaitable<TResult> awaitable) Create(
            ModalRequest<TResult> request)
        {
            var e = new ModalEntry<TResult>(request);
            return (e, e._tcs.Awaitable);
        }

        // The recorded outcome: an answer, or the exception it settles with.
        private TResult _answer;
        private Exception _error;
        private bool _settled;

        public void RunBind(IScreen screen, Action onAnswered)
        {
            _request.Bind(screen, result =>
            {
                if (!Record(result, null)) return;
                onAnswered?.Invoke();
            });
            // Caller customization layers on top of (after) the request's own Bind.
            _request.Configure?.Invoke(screen);
        }

        public bool TryEscape()
        {
            if (Resolved) return false;
            return _request.TryEscape(out var r) && Record(r, null);
        }

        public bool MarkCancelled(Exception ex) => Record(default, ex);

        // Resolved from here on: a second answer is ignored, the queues skip it. The token is let go now, not at the
        // settle: a teardown settles later, and the registration count must not wait for it.
        private bool Record(TResult answer, Exception error)
        {
            if (Resolved) return false;
            Resolved = true;
            _answer = answer;
            _error = error;
            ReleaseToken();
            return true;
        }

        public void Settle()
        {
            if (!Resolved || _settled) return;
            _settled = true;
            if (_error != null) _tcs.TrySetException(_error);
            else _tcs.TrySetResult(_answer);
        }
    }
}
