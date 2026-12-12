using System;
using System.Threading;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Application.Modals;
using PromptUGUI.Controls;
using UnityEngine;
using UnityEngine.EventSystems;
using Object = UnityEngine.Object;
using PScreen = PromptUGUI.Application.Screen;

namespace PromptUGUI.Tests.Modals
{
    /// <summary>
    /// Keyboard / gamepad focus around a dialog leaving the stack (spec 2026-12-12-modal-settle-after-close §7): it goes back
    /// before the await resumes, so what the code after the await selects stays selected; a layer under the top one leaving
    /// moves nothing; a dialog gone inside its own Bind is not caged afterwards.
    /// </summary>
    public class ModalSettleFocusTests : ModalTestFixture
    {
        private const string Head = "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>";

        private sealed class FakeRequest : ModalRequest<int>
        {
            public string Src = "test/Box1";
            public Action<IScreen, Action<int>> OnBind;
            public override string XmlSrc => Src;
            public override void Bind(IScreen screen, Action<int> close) => OnBind?.Invoke(screen, close);
        }

        private GameObject _ownEs;
        private PScreen _page;

        public override void SetUp()
        {
            base.SetUp();
            if (Object.FindAnyObjectByType<EventSystem>() == null)
                _ownEs = new GameObject("EventSystem", typeof(EventSystem));
            UI.UseGamepadNavigation();
            UI.LoadDocument("page", Head + @"<Screen name='page'>
  <Btn id='a' anchor='center' size='40x40'>A</Btn>
  <Btn id='b' anchor='top-left' size='40x40'>B</Btn>
</Screen></PromptUGUI>");
            _page = UI.Open("page");
            Es.SetSelectedGameObject(A);
        }

        public override void TearDown()
        {
            base.TearDown();
            if (_ownEs != null) Object.DestroyImmediate(_ownEs);
            MessageBox.XmlSrc = "PromptUGUI/Modals/MessageBox.ui";
        }

        private static EventSystem Es => Object.FindAnyObjectByType<EventSystem>();
        private GameObject A => _page.Get<Btn>("a").GameObject;
        private GameObject B => _page.Get<Btn>("b").GameObject;
        private static GameObject Selected => Es.currentSelectedGameObject;

        private static bool Inside(GameObject go, PScreen screen) =>
            go != null && screen?.RootGameObject != null && go.transform.IsChildOf(screen.RootGameObject.transform);

        private static string Box(string name) => MinimalMboxXml.Replace("test/Box1", name);

        private AwaitableCompletionSource<string> Gate(string src)
        {
            var gate = new AwaitableCompletionSource<string>();
            var files = Files;
            UI.SourceResolver = s =>
                s == src ? gate.Awaitable : AwaitableHelpers.Completed(files.TryGetValue(s, out var v) ? v : null);
            return gate;
        }

        private static async Awaitable Then<T>(Awaitable<T> task, Action then)
        {
            try { await task; }
            catch (OperationCanceledException) { }
            then();
        }

        [Test]
        public void Focus_set_after_the_await_stays()
        {
            Action<int> close = null;
            var task = UI.Modal.OpenAsync(new FakeRequest { OnBind = (_, c) => close = c });
            Assume.That(Inside(Selected, UI.Modal.TopScreen), "precondition: the dialog took the focus");
            _ = Then(task, () => Es.SetSelectedGameObject(B));

            close(1);

            Assert.AreSame(B, Selected, "the focus the code after the await chose is not put back to A");
            Assert.IsNull(UI.Navigation.ContainmentRoot, "no cage left");
        }

        [Test]
        public void A_dialog_opened_after_the_await_holds_the_focus_and_gives_back_the_page_one()
        {
            Action<int> closeA = null, closeB = null;
            var a = UI.Modal.OpenAsync(new FakeRequest { OnBind = (_, c) => closeA = c });
            _ = Then(a, () => UI.Modal.OpenAsync(new FakeRequest { OnBind = (_, c) => closeB = c }));

            closeA(1);

            Assume.That(closeB, Is.Not.Null, "precondition: the next dialog opened");
            Assert.IsTrue(Inside(Selected, UI.Modal.TopScreen), "the next dialog holds the focus, not the page behind it");
            closeB(2);
            Assert.AreSame(A, Selected, "closing it gives back the focus from before the first one");
        }

        [Test]
        public void A_layer_under_the_top_one_leaving_moves_no_focus()
        {
            using var cts = new CancellationTokenSource();
            UI.Modal.OpenAsync(new FakeRequest(), ct: cts.Token);
            Action<int> closeTop = null;
            UI.Modal.OpenAsync(new FakeRequest { OnBind = (_, c) => closeTop = c });
            var top = UI.Modal.TopScreen;
            Assume.That(Inside(Selected, top), "precondition: the top dialog has the focus");

            cts.Cancel();

            Assert.IsTrue(Inside(Selected, top), "the focus stays in the dialog still up");
            Assert.AreSame(top.RootGameObject, UI.Navigation.ContainmentRoot);
            closeTop(1);
            Assert.AreSame(A, Selected, "the top one gives back the focus from before the first dialog");
        }

        [Test]
        public void A_dialog_answered_inside_Bind_leaves_the_focus_set_after_the_await()
        {
            var gate = Gate("test/slow");
            var task = UI.Modal.OpenAsync(new FakeRequest { Src = "test/slow", OnBind = (_, close) => close(7) });
            _ = Then(task, () => Es.SetSelectedGameObject(B));

            gate.SetResult(Box("test/slow"));

            Assert.AreSame(B, Selected, "nothing cages or refocuses a dialog that is already gone");
            Assert.IsNull(UI.Navigation.ContainmentRoot);
        }

        [Test]
        public void A_dialog_closed_from_configure_leaves_the_focus_set_after_the_await()
        {
            var gate = Gate("test/slow");
            MessageBox.XmlSrc = "test/slow";
            var task = MessageBox.Open("q", MsgBtn.OK, configure: s => { _ = s.CloseAsync(); });
            _ = Then(task, () => Es.SetSelectedGameObject(B));

            gate.SetResult(Box("test/slow"));

            Assert.AreSame(B, Selected);
            Assert.IsNull(UI.Navigation.ContainmentRoot);
        }

        [Test]
        public void CloseAll_takes_the_cage_away_and_gives_back_the_focus_from_before_the_first_dialog()
        {
            UI.Modal.OpenAsync(new FakeRequest());
            UI.Modal.OpenAsync(new FakeRequest());
            Assume.That(Inside(Selected, UI.Modal.TopScreen), "precondition: the top dialog has the focus");

            UI.Modal.CloseAll();

            Assert.IsTrue(ReferenceEquals(UI.Navigation.ContainmentRoot, null), "no cage on a dialog that is gone");
            Assert.AreSame(A, Selected);
        }
    }
}
