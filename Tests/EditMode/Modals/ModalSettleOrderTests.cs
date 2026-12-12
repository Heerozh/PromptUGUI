using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Application.Modals;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using PromptUGUI.Tests.EditMode.Controls;
using UnityEngine;
using UnityEngine.TestTools;
using PScreen = PromptUGUI.Application.Screen;

namespace PromptUGUI.Tests.Modals
{
    /// <summary>
    /// A dialog's await resumes inside the call that settles it, so it settles only once the dialog has left the stack
    /// (spec 2026-12-12-modal-settle-after-close §3 / §4): the code after the await sees the layer under it.
    /// </summary>
    public class ModalSettleOrderTests : ModalTestFixture
    {
        private const string Head = "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>";

        private sealed class FakeRequest : ModalRequest<int>
        {
            public string Src = "test/Box1";
            public Action<IScreen, Action<int>> OnBind;
            public override string XmlSrc => Src;
            public override void Bind(IScreen screen, Action<int> close) => OnBind?.Invoke(screen, close);
        }

        private PScreen _page;
        private List<SfxCue> _cues;

        public override void SetUp()
        {
            base.SetUp();
            UI.Modal.SortingOrderBase = 1000;
            PopupBounds.BoundsOverride = () => new Rect(-1000f, -1000f, 2000f, 2000f);
            UI.LoadDocument("page", Head + @"<Screen name='page'>
  <Btn id='a' anchor='center' size='40x40'>A</Btn>
  <Popover id='m'><Frame width='50' height='20'/></Popover>
</Screen></PromptUGUI>");
            _page = UI.Open("page");
            _cues = SfxTestKit.Record(screens: true);
        }

        public override void TearDown()
        {
            UI.Modal.OnTakeOffForTests = null;
            base.TearDown();
            MessageBox.XmlSrc = "PromptUGUI/Modals/MessageBox.ui";
            InputBox.XmlSrc = "PromptUGUI/Modals/InputBox.ui";
            MarkdownBox.XmlSrc = "PromptUGUI/Modals/MarkdownBox.ui";
        }

        // ── helpers ────────────────────────────────────────────────────────────────────────

        private Popover Pop => _page.Get<Popover>("m");
        private Btn Anchor => _page.Get<Btn>("a");

        private static string Box(string name) => MinimalMboxXml.Replace("test/Box1", name);

        // A source that loads only when the test says so: the awaiter is attached before the dialog is built.
        private AwaitableCompletionSource<string> Gate(string src)
        {
            var gate = new AwaitableCompletionSource<string>();
            var files = Files;
            UI.SourceResolver = s =>
                s == src ? gate.Awaitable : AwaitableHelpers.Completed(files.TryGetValue(s, out var v) ? v : null);
            return gate;
        }

        private static void Escape() =>
            UI.Modal.TopScreen.RootGameObject.GetComponent<ModalEscapeListener>().FireForTests();

        /// <summary>What the code right after the await saw.</summary>
        private sealed class Seen
        {
            public bool Resumed;
            public object Result;
            public Exception Error;
            public bool AnyOpen;
            public PScreen Top;
            public bool PopoverOpened;
        }

        // Awaits once (an Awaitable is pooled): records the outcome and the dialog system as the continuation found it.
        private Seen Watch<T>(Awaitable<T> task, bool openPopover = false)
        {
            var seen = new Seen();
            _ = Record(task, seen, openPopover);
            return seen;
        }

        private async Awaitable Record<T>(Awaitable<T> task, Seen seen, bool openPopover)
        {
            try { seen.Result = await task; }
            catch (Exception e) { seen.Error = e; }
            seen.Resumed = true;
            seen.AnyOpen = UI.Modal.IsAnyOpen;
            seen.Top = UI.Modal.TopScreen;
            if (!openPopover) return;
            Pop.Open(Anchor);
            seen.PopoverOpened = Pop.IsOpen;
        }

        private static void AssertOffTheStack(Seen seen)
        {
            Assert.IsTrue(seen.Resumed, "the await resumed inside the call that settled it");
            Assert.IsFalse(seen.AnyOpen, "the dialog has left the stack when the await returns");
            Assert.IsNull(seen.Top);
        }

        // ── answers ────────────────────────────────────────────────────────────────────────

        [Test]
        public void A_button_answer_resumes_with_the_dialog_off_the_stack()
        {
            var seen = Watch(MessageBox.Open("q", MsgBtn.OK), openPopover: true);

            UI.Modal.TopScreen.Get<Btn>("ok").SimulateClick();

            AssertOffTheStack(seen);
            Assert.AreEqual(MsgBtn.OK, seen.Result);
            Assert.IsTrue(seen.PopoverOpened, "nothing covers the page: a popover opens in the same frame");
        }

        [Test]
        public void An_Escape_answer_resumes_with_the_dialog_off_the_stack()
        {
            var seen = Watch(MessageBox.Open("q", MsgBtn.OK | MsgBtn.Cancel), openPopover: true);

            Escape();

            AssertOffTheStack(seen);
            Assert.AreEqual(MsgBtn.Cancel, seen.Result);
            Assert.IsTrue(seen.PopoverOpened);
        }

        [Test]
        public void Answering_the_upper_of_two_resumes_with_the_lower_on_top()
        {
            UI.Modal.OpenAsync(new FakeRequest());
            var lower = UI.Modal.TopScreen;
            Action<int> closeUpper = null;
            var upper = UI.Modal.OpenAsync(new FakeRequest { OnBind = (_, c) => closeUpper = c });
            PScreen top = null;
            bool? lowerListens = null;
            _ = Then(upper, () =>
            {
                top = UI.Modal.TopScreen;
                lowerListens = lower.RootGameObject.GetComponent<ModalEscapeListener>().enabled;
            });

            closeUpper(1);

            Assert.AreSame(lower, top, "the code after the await sees the lower dialog on top");
            Assert.AreEqual(true, lowerListens, "and its Escape listener is already on");
        }

        private static async Awaitable Then<T>(Awaitable<T> task, Action then)
        {
            try { await task; }
            catch (OperationCanceledException) { }
            then();
        }

        [Test]
        public void A_dialog_opened_after_the_await_takes_the_first_order_and_sounds_after_the_close()
        {
            Action<int> closeA = null;
            var a = UI.Modal.OpenAsync(new FakeRequest { OnBind = (_, c) => closeA = c });
            PScreen b = null;
            _ = Then(a, () => UI.Modal.OpenAsync(new FakeRequest { OnBind = (s, __) => b = (PScreen)s }));
            _cues.Clear();

            closeA(1);

            Assert.IsNotNull(b, "the next dialog opened from the continuation");
            Assert.AreEqual("[modal.close→modal.close, modal.open→modal.open]", SfxTestKit.Describe(_cues),
                "the first one's close sounds before the next one's open");
            Assert.AreEqual(1000, b.RootGameObject.GetComponent<Canvas>().sortingOrder, "it is the only dialog up");
            UI.Modal.OpenAsync(new FakeRequest());
            Assert.AreEqual(1001, UI.Modal.TopScreen.RootGameObject.GetComponent<Canvas>().sortingOrder,
                "the one after it sorts above it, not level with it");
        }

        [Test]
        public void InputBox_resumes_with_the_dialog_off_the_stack()
        {
            InputBox.XmlSrc = "PromptUGUI/Modals/InputBox.ui";
            var seen = Watch(InputBox.Open("name?", initial: "x"));

            UI.Modal.TopScreen.Get<Btn>("ok").SimulateClick();

            AssertOffTheStack(seen);
            Assert.AreEqual("x", seen.Result);
        }

        [Test]
        public void MarkdownBox_resumes_with_the_dialog_off_the_stack()
        {
            MarkdownBox.XmlSrc = "PromptUGUI/Modals/MarkdownBox.ui";
            var seen = Watch(UI.Modal.OpenAsync(new MarkdownBoxRequest { Text = "# hi" }));

            UI.Modal.TopScreen.Get<Btn>("close").SimulateClick();

            AssertOffTheStack(seen);
        }

        [Test]
        public void CenteredSlideBox_resumes_with_the_dialog_off_the_stack()
        {
            var seen = Watch(UI.Modal.OpenAsync(new CenteredSlideBoxRequest<string>
            {
                Items = new[] { "x", "y" },
                BindCard = (_, __) => { },
                XmlSrcOverride = "PromptUGUI/Modals/CenteredSlideBox.ui",
            }));

            Escape();

            AssertOffTheStack(seen);
        }

        // ── cancellations and failures ─────────────────────────────────────────────────────

        [Test]
        public void A_token_cancel_resumes_with_the_dialog_off_the_stack()
        {
            using var cts = new CancellationTokenSource();
            var seen = Watch(MessageBox.Open("q", MsgBtn.OK, ct: cts.Token));

            cts.Cancel();

            AssertOffTheStack(seen);
            Assert.IsInstanceOf<OperationCanceledException>(seen.Error);
        }

        [Test]
        public void A_failed_open_resumes_with_the_dialog_off_the_stack()
        {
            var gate = Gate("test/slow");
            MessageBox.XmlSrc = "test/slow";
            var seen = Watch(MessageBox.Open("q", MsgBtn.OK, configure: _ => throw new InvalidOperationException("boom")));
            LogAssert.Expect(LogType.Error, new Regex("failed to open"));

            gate.SetResult(Box("test/slow"));

            AssertOffTheStack(seen);
            Assert.IsInstanceOf<InvalidOperationException>(seen.Error);
        }

        [Test]
        public void A_dialog_answered_inside_Bind_resumes_with_it_off_the_stack()
        {
            var gate = Gate("test/slow");
            var seen = Watch(UI.Modal.OpenAsync(new FakeRequest { Src = "test/slow", OnBind = (_, close) => close(7) }));

            gate.SetResult(Box("test/slow"));

            AssertOffTheStack(seen);
            Assert.AreEqual(7, seen.Result);
            Assert.IsFalse(UI.Modal.IsAnyOpen);
        }

        [Test]
        public void A_dialog_closed_through_its_configure_screen_resumes_with_it_off_the_stack()
        {
            IScreen captured = null;
            var seen = Watch(MessageBox.Open("q", MsgBtn.OK, configure: s => captured = s));

            _ = captured.CloseAsync();

            AssertOffTheStack(seen);
            Assert.IsInstanceOf<OperationCanceledException>(seen.Error);
        }

        [Test]
        public void A_throwing_clean_up_still_settles_and_promotes()
        {
            Action<int> close = null;
            var first = UI.Modal.OpenAsync(new FakeRequest { OnBind = (_, c) => close = c });
            var queuedShown = false;
            UI.Modal.OpenAsync(new FakeRequest { OnBind = (_, __) => queuedShown = true }, ModalMode.Queued);
            UI.Modal.OnTakeOffForTests = _ => throw new InvalidOperationException("boom");

            Assert.Throws<InvalidOperationException>(() => close(3), "the clean-up's exception comes out");
            UI.Modal.OnTakeOffForTests = null;

            Assert.AreEqual(3, first.GetAwaiter().GetResult(), "the await got its answer anyway");
            Assert.IsTrue(queuedShown, "and the queued dialog came up");
        }

        // ── the waiting queue (spec §5) ────────────────────────────────────────────────────

        [Test]
        public void A_queued_dialog_opened_after_the_await_waits_behind_the_ones_already_waiting()
        {
            Action<int> closeA = null;
            var a = UI.Modal.OpenAsync(new FakeRequest { OnBind = (_, c) => closeA = c });
            var shown = new List<string>();
            UI.Modal.OpenAsync(new FakeRequest { OnBind = (_, __) => shown.Add("X") }, ModalMode.Queued);
            _ = Then(a, () => UI.Modal.OpenAsync(new FakeRequest { OnBind = (_, __) => shown.Add("Y") }, ModalMode.Queued));

            closeA(1);

            CollectionAssert.AreEqual(new[] { "X" }, shown, "X was waiting first: X comes up, Y waits behind it");
        }

        [Test]
        public void A_popup_dialog_opened_after_the_await_comes_up_at_once_and_the_queued_one_waits_for_it()
        {
            Action<int> closeA = null, closeZ = null;
            var a = UI.Modal.OpenAsync(new FakeRequest { OnBind = (_, c) => closeA = c });
            var xShown = false;
            UI.Modal.OpenAsync(new FakeRequest { OnBind = (_, __) => xShown = true }, ModalMode.Queued);
            _ = Then(a, () => UI.Modal.OpenAsync(new FakeRequest { OnBind = (_, c) => closeZ = c }));

            closeA(1);

            Assert.IsNotNull(closeZ, "a Popup dialog comes up at once");
            Assert.IsFalse(xShown, "the queued one waits for the stack to empty");
            closeZ(2);
            Assert.IsTrue(xShown);
        }

        [Test]
        public void A_waiting_dialog_cancelled_by_its_token_is_no_longer_counted()
        {
            UI.Modal.OpenAsync(new FakeRequest());
            using var cts = new CancellationTokenSource();
            var waiting = UI.Modal.OpenAsync(new FakeRequest(), ModalMode.Queued, cts.Token);
            Assume.That(UI.Modal.QueuedCount, Is.EqualTo(2), "precondition: one up, one waiting");
            int? counted = null;
            _ = Then(waiting, () => counted = UI.Modal.QueuedCount);

            cts.Cancel();

            Assert.AreEqual(1, counted, "the code after the await no longer counts the cancelled one");
            Assert.AreEqual(1, UI.Modal.QueuedCount);
        }

        // ── CloseAll and teardown (spec §4.1 / §4.2) ───────────────────────────────────────

        [Test]
        public void A_dialog_opened_by_code_CloseAll_cancelled_stays_up_and_answers()
        {
            var first = UI.Modal.OpenAsync(new FakeRequest());
            Action<int> closeAgain = null;
            Seen again = null;
            _ = Then(first, () => again = Watch(UI.Modal.OpenAsync(new FakeRequest { OnBind = (_, c) => closeAgain = c })));

            UI.Modal.CloseAll();

            Assert.IsNotNull(closeAgain, "the code CloseAll cancelled opened another dialog (its document is cached)");
            Assert.IsTrue(UI.Modal.IsAnyOpen, "it is on the stack, not swept by the same CloseAll");
            Assert.IsFalse(again.Resumed, "and its await is not cancelled");
            var screen = UI.Modal.TopScreen;
            closeAgain(5);
            Assert.AreEqual(5, again.Result);
            Assert.IsFalse(UI.Modal.IsAnyOpen);
            Assert.IsNull(screen.RootGameObject, "answering it closes it");
        }

        [Test]
        public void A_dialog_opened_by_code_CloseAll_cancelled_loads_and_comes_up()
        {
            var first = UI.Modal.OpenAsync(new FakeRequest());
            var gate = Gate("test/slow");
            Action<int> closeAgain = null;
            Seen again = null;
            _ = Then(first, () => again = Watch(UI.Modal.OpenAsync(
                new FakeRequest { Src = "test/slow", OnBind = (_, c) => closeAgain = c })));

            UI.Modal.CloseAll();
            Assert.IsFalse(again.Resumed, "the CloseAll that cancelled the code that opened it does not cancel it");

            gate.SetResult(Box("test/slow"));

            Assert.IsNotNull(closeAgain, "it came up once its document loaded");
            Assert.IsTrue(UI.Modal.IsAnyOpen);
            closeAgain(6);
            Assert.AreEqual(6, again.Result);
        }

        [Test]
        public void UnloadAll_settles_its_cancellations_once_it_has_finished()
        {
            var first = UI.Modal.OpenAsync(new FakeRequest());
            var firstScreen = UI.Modal.TopScreen;
            bool? anyOpen = null, oldGone = null;
            Seen reopened = null;
            _ = Then(first, () =>
            {
                anyOpen = UI.Modal.IsAnyOpen;
                oldGone = firstScreen.RootGameObject == null;
                reopened = Watch(UI.Modal.OpenAsync(new FakeRequest()));
            });

            Assert.DoesNotThrow(() => UI.UnloadAll());

            Assert.AreEqual(false, anyOpen, "the code after the await runs once the stack is empty");
            Assert.AreEqual(true, oldGone, "and once the teardown has destroyed the old dialog");
            Assert.IsTrue(UI.Modal.IsAnyOpen, "a dialog it opens comes up: the resolver survives UnloadAll");
            Assert.IsFalse(reopened.Resumed, "and it is not cancelled");
        }

        [Test]
        public void ResetForTests_settles_its_cancellations_once_it_has_finished()
        {
            var first = UI.Modal.OpenAsync(new FakeRequest());
            using var cts = new CancellationTokenSource();
            UI.Modal.OpenAsync(new FakeRequest(), ct: cts.Token);
            bool? anyOpen = null;
            _ = Then(first, () => anyOpen = UI.Modal.IsAnyOpen);

            Assert.DoesNotThrow(() => UI.ResetForTests());

            Assert.AreEqual(false, anyOpen, "the code after the await runs once the stack is empty");
            Assert.AreEqual(0, UI.Modal.TokenRegistrationsForTests, "the token registrations went with the teardown");
        }
    }
}
