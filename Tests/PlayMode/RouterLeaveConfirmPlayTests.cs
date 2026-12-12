using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Application.Modals;
using UnityEngine.TestTools;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace PromptUGUI.Tests.PlayMode
{
    /// <summary>
    /// A real Escape on a routed Modal that confirms before it leaves (spec 2026-12-12-router-leave-confirm §10): the
    /// press becomes Back(), Back() asks, and the confirmation opens its dialog right there — inside the Input System
    /// callback the routed Modal's listener runs in, so the dialog's own listener builds and enables its action map in
    /// that callback. Real keys: FireForTests() would not run inside one. No EventSystem is touched.
    /// </summary>
    public class RouterLeaveConfirmPlayTests
#if ENABLE_INPUT_SYSTEM
        : InputTestFixture
#endif
    {
        private const string Head = "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>";

        private const string BoxXml = Head + @"<Screen name='test/LeavePlayBox'>
  <Image id='backdrop' anchor='stretch' color='#0000007F'/>
  <Frame id='dialog' anchor='center' size='400x300'>
    <VStack anchor='stretch' margin='16' spacing='8'>
      <Text id='title' fontSize='20'/>
      <Text id='text'  fontSize='14'/>
      <Btn  id='ok'>OK</Btn>
      <Btn  id='cancel'>Cancel</Btn>
      <Btn  id='yes'>Yes</Btn>
      <Btn  id='no'>No</Btn>
      <Btn  id='close'>Close</Btn>
    </VStack>
  </Frame>
</Screen></PromptUGUI>";

        private int _asked;

#if ENABLE_INPUT_SYSTEM
        public override void Setup()
        {
            base.Setup();
            UI.ResetForTests();
            MessageBox.XmlSrc = "test/LeavePlayBox";
            var files = new Dictionary<string, string>
            {
                ["test/LeavePlayBox"] = BoxXml,
                ["home"] = Head + "<Screen name='home'><Frame id='f'/></Screen></PromptUGUI>",
                ["settings"] = Head + "<Screen name='settings'><Image id='backdrop' anchor='stretch' color='#0000007F'/>" +
                               "</Screen></PromptUGUI>",
            };
            UI.SourceResolver = src => AwaitableHelpers.Completed(files.TryGetValue(src, out var v) ? v : null);
            _asked = 0;
            UI.Router.Map("home", "home");
            UI.Router.Map("settings", "settings", present: RoutePresent.Modal, parent: "home",
                confirmLeave: async (s, to, ct) =>
                {
                    _asked++;
                    return await MessageBox.Open("Leave the settings?", MsgBtn.Yes | MsgBtn.No, ct: ct) == MsgBtn.Yes;
                });
        }

        public override void TearDown()
        {
            UI.ResetForTests();
            MessageBox.XmlSrc = "PromptUGUI/Modals/MessageBox.ui";
            base.TearDown();
        }
#endif

        [UnityTest]
        public IEnumerator A_real_Escape_asks_and_the_dialog_opens_inside_the_key_callback()
        {
#if ENABLE_INPUT_SYSTEM
            var kb = InputSystem.AddDevice<Keyboard>();
            UI.Router.Open("settings").GetAwaiter().GetResult();
            yield return null;

            // Escape on the routed Modal: Back() asks, and the dialog opens inside the key's callback.
            Press(kb.escapeKey);
            yield return null;
            Release(kb.escapeKey);
            yield return null;
            Assert.AreEqual(1, _asked);
            Assert.IsTrue(UI.Modal.IsAnyOpen, "the confirmation's dialog is up");
            CollectionAssert.AreEqual(new[] { "home", "settings" }, UI.Router.Chain.ToList(), "nothing moved yet");

            // Escape again: the dialog takes it (No) — stay.
            Press(kb.escapeKey);
            yield return null;
            Release(kb.escapeKey);
            yield return null;
            Assert.IsFalse(UI.Modal.IsAnyOpen, "the dialog answered the press");
            Assert.AreEqual(1, _asked, "one press, one question");
            CollectionAssert.AreEqual(new[] { "home", "settings" }, UI.Router.Chain.ToList(), "stayed");

            // Once more, and Yes this time: back to the parent.
            Press(kb.escapeKey);
            yield return null;
            Release(kb.escapeKey);
            yield return null;
            Assert.AreEqual(2, _asked);
            Assume.That(UI.Modal.IsAnyOpen, "precondition: asked again");
            UI.Modal.TopScreen.Get<PromptUGUI.Controls.Btn>("yes").SimulateClick();
            yield return null;

            CollectionAssert.AreEqual(new[] { "home" }, UI.Router.Chain.ToList());
            Assert.IsFalse(UI.Modal.IsAnyOpen);
            Assert.IsNull(UI.Get("settings"));
#else
            yield break;
#endif
        }
    }
}
