using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Application.Modals;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using UnityEngine;
using UnityEngine.TestTools;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
using PScreen = PromptUGUI.Application.Screen;

namespace PromptUGUI.Tests.PlayMode.Modals
{
    internal static class ModalSettlePlayKit
    {
        public const string Head = "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>";

        public const string PageXml = Head + @"<Screen name='page'>
  <Btn id='a' anchor='center' size='40x40'>A</Btn>
  <Popover id='m'><Frame width='50' height='20'/></Popover>
</Screen></PromptUGUI>";

        public static string BoxXml(string name, bool fade)
        {
            var body = @"
        <Frame id='dialog' anchor='center' size='400x200'>
          <VStack anchor='stretch' margin='16' spacing='8'>
            <Text id='title' fontSize='20'/>
            <Text id='text'  fontSize='14'/>
            <Btn  id='ok'>OK</Btn>
            <Btn  id='cancel'>Cancel</Btn>
            <Btn  id='yes'>Yes</Btn>
            <Btn  id='no'>No</Btn>
            <Btn  id='close'>Close</Btn>
          </VStack>
        </Frame>";
            var inner = fade
                ? "<Animation id='fade' on='open' reverse-on='close' fade='0:1' duration='0.25s' easing='linear'>" +
                  "<Frame anchor='stretch'><Image id='backdrop' anchor='stretch' color='#0000007F'/>" + body +
                  "</Frame></Animation>"
                : "<Image id='backdrop' anchor='stretch' color='#0000007F'/>" + body;
            return Head + $"<Screen name='{name}'>" + inner + "</Screen></PromptUGUI>";
        }

        public static void Setup(string boxSrc, bool fade)
        {
            UI.ResetForTests();
            PopupBounds.BoundsOverride = () => new Rect(-1000f, -1000f, 2000f, 2000f);
            var files = new Dictionary<string, string> { [boxSrc] = BoxXml(boxSrc, fade) };
            UI.SourceResolver = src => AwaitableHelpers.Completed(files.TryGetValue(src, out var v) ? v : null);
            MessageBox.XmlSrc = boxSrc;
        }

        public static void TearDown()
        {
            UI.ResetForTests();
            MessageBox.XmlSrc = "PromptUGUI/Modals/MessageBox.ui";
        }

        public static PScreen OpenPage()
        {
            UI.LoadDocument("page-doc", PageXml);
            return UI.Open("page");
        }

        public static async Awaitable After<T>(Awaitable<T> task, Action<T> then) => then(await task);
    }

    /// <summary>
    /// A dialog with an exit fade (spec 2026-12-12-modal-settle-after-close §9): when its await returns, it is off the
    /// stack and fading out as a ghost, and a popover on the page opens in that same frame — and stays open.
    /// </summary>
    public class ModalSettlePlayTests
    {
        [SetUp] public void SetUp() => ModalSettlePlayKit.Setup("test/SettleFadeBox", fade: true);
        [TearDown] public void TearDown() => ModalSettlePlayKit.TearDown();

        [UnityTest]
        public IEnumerator After_a_fading_dialog_answers_the_code_after_the_await_opens_a_popover_at_once()
        {
            var page = ModalSettlePlayKit.OpenPage();
            var task = MessageBox.Open("q", MsgBtn.OK);
            for (int i = 0; i < 10 && UI.Modal.TopScreen == null; i++) yield return null;
            var dialog = UI.Modal.TopScreen;
            yield return new WaitForSeconds(0.3f);

            bool? anyOpen = null, ghost = null, popoverOpened = null;
            var popover = page.Get<Popover>("m");
            _ = ModalSettlePlayKit.After(task, _ =>
            {
                anyOpen = UI.Modal.IsAnyOpen;
                ghost = dialog.IsClosing;
                popover.Open(page.Get<Btn>("a"));
                popoverOpened = popover.IsOpen;
            });

            dialog.Get<Btn>("ok").SimulateClick();

            Assert.AreEqual(false, anyOpen, "off the stack when the await returns");
            Assert.AreEqual(true, ghost, "while it fades out behind");
            Assert.AreEqual(true, popoverOpened, "a popover opens in the same frame");
            yield return null;
            yield return null;
            Assert.IsTrue(popover.IsOpen, "and stays open in the frames after");
        }
    }

    /// <summary>
    /// A real Escape answers a dialog (spec 2026-12-12-modal-settle-after-close §12): the code after the await runs inside
    /// the key's Input System callback, and a popover it opens there opens and stays open. Real keys: FireForTests() would
    /// not run inside one.
    /// </summary>
    public class ModalSettleEscapePlayTests
#if ENABLE_INPUT_SYSTEM
        : InputTestFixture
#endif
    {
#if ENABLE_INPUT_SYSTEM
        public override void Setup()
        {
            base.Setup();
            ModalSettlePlayKit.Setup("test/SettleEscBox", fade: false);
        }

        public override void TearDown()
        {
            ModalSettlePlayKit.TearDown();
            base.TearDown();
        }
#endif

        [UnityTest]
        public IEnumerator A_real_Escape_answer_lets_the_code_after_the_await_open_a_popover()
        {
#if ENABLE_INPUT_SYSTEM
            var kb = InputSystem.AddDevice<Keyboard>();
            var page = ModalSettlePlayKit.OpenPage();
            var task = MessageBox.Open("q", MsgBtn.OK | MsgBtn.Cancel);
            yield return null;
            Assume.That(UI.Modal.IsAnyOpen, "precondition: the dialog is up");

            MsgBtn? answer = null;
            bool? popoverOpened = null;
            var popover = page.Get<Popover>("m");
            _ = ModalSettlePlayKit.After(task, r =>
            {
                answer = r;
                popover.Open(page.Get<Btn>("a"));
                popoverOpened = popover.IsOpen;
            });

            Press(kb.escapeKey);
            yield return null;
            Release(kb.escapeKey);
            yield return null;

            Assert.AreEqual(MsgBtn.Cancel, answer, "Escape answered the dialog");
            Assert.IsFalse(UI.Modal.IsAnyOpen);
            Assert.AreEqual(true, popoverOpened, "the popover opened inside the key's callback");
            Assert.IsTrue(popover.IsOpen, "and the same press did not close it");
#else
            yield break;
#endif
        }
    }
}
