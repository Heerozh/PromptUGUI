using System;
using System.Threading;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Application.Modals;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using UnityEngine;
using PScreen = PromptUGUI.Application.Screen;

namespace PromptUGUI.Tests.Modals
{
    /// <summary>
    /// Ad-hoc dialogs sort above the routed Modals, one apart, whatever left the stack or joined the chain since they came
    /// up (spec 2026-12-12-modal-settle-after-close §6): a layer leaving the middle, a navigation whose cancelled code
    /// reopened a dialog before a routed Modal arrived, a Router.Reset under dialogs that stay.
    /// </summary>
    public class ModalRestackTests : ModalTestFixture
    {
        private const string Head = "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>";

        private const string MenuBoxXml = Head + @"<Screen name='test/MenuBox'>
  <Image id='backdrop' anchor='stretch' color='#0000007F'/>
  <Btn id='a' anchor='center' size='40x40'>A</Btn>
  <Popover id='p'><Frame width='50' height='20'/></Popover>
</Screen></PromptUGUI>";

        private sealed class FakeRequest : ModalRequest<int>
        {
            public string Src = "test/Box1";
            public bool EscapeAnswers;
            public Action<IScreen, Action<int>> OnBind;
            public override string XmlSrc => Src;
            public override void Bind(IScreen screen, Action<int> close) => OnBind?.Invoke(screen, close);

            public override bool TryEscape(out int result)
            {
                result = -1;
                return EscapeAnswers;
            }
        }

        public override void SetUp()
        {
            base.SetUp();
            UI.Modal.SortingOrderBase = 1000;
            PopupBounds.BoundsOverride = () => new Rect(-1000f, -1000f, 2000f, 2000f);
            Files["test/MenuBox"] = MenuBoxXml;
            Files["home"] = Head + "<Screen name='home'><Frame id='f'/></Screen></PromptUGUI>";
            Files["settings"] = Head + "<Screen name='settings'><Frame id='f'/></Screen></PromptUGUI>";
            Files["advanced"] = Head + "<Screen name='advanced'><Frame id='f'/></Screen></PromptUGUI>";
            UI.Router.Map("home", "home");
            UI.Router.Map("settings", "settings", present: RoutePresent.Modal, parent: "home");
            UI.Router.Map("advanced", "advanced", present: RoutePresent.Modal, parent: "settings");
        }

        private static void Navigate(string route) => UI.Router.Open(route).GetAwaiter().GetResult();

        private static int Order(PScreen screen) => screen.RootGameObject.GetComponent<Canvas>().sortingOrder;

        private static async Awaitable Then<T>(Awaitable<T> task, Action then)
        {
            try { await task; }
            catch (OperationCanceledException) { }
            then();
        }

        [Test]
        public void A_dialog_reopened_by_code_a_navigation_cancelled_sorts_above_the_routed_Modal_it_brought()
        {
            Navigate("home");
            var first = UI.Modal.OpenAsync(new FakeRequest());
            Action<int> closeAgain = null;
            _ = Then(first, () => UI.Modal.OpenAsync(new FakeRequest
            {
                EscapeAnswers = true,
                OnBind = (_, c) => closeAgain = c,
            }));

            Navigate("settings");   // closes the ad-hoc stack, then activates the routed Modal

            Assume.That(closeAgain, Is.Not.Null, "precondition: the cancelled code opened a dialog, and it stayed");
            var dialog = UI.Modal.TopScreen;
            Assert.Greater(Order(dialog), Order(UI.Get("settings")), "it sorts above the routed Modal that arrived after it");

            dialog.RootGameObject.GetComponent<ModalEscapeListener>().FireForTests();
            Assert.IsFalse(UI.Modal.IsAnyOpen, "Escape went to the dialog on top");
            Assert.IsNotNull(UI.Get("settings"), "not to the routed Modal under it");
        }

        [Test]
        public void A_dialog_moved_up_closes_the_popup_open_in_it()
        {
            Navigate("home");
            var first = UI.Modal.OpenAsync(new FakeRequest());
            Popover popover = null;
            _ = Then(first, () =>
            {
                UI.Modal.OpenAsync(new FakeRequest { Src = "test/MenuBox" });
                var box = UI.Modal.TopScreen;
                popover = box.Get<Popover>("p");
                popover.Open(box.Get<Btn>("a"));
            });

            Navigate("settings");

            Assume.That(popover, Is.Not.Null, "precondition: the reopened dialog came up");
            Assert.IsFalse(popover.IsOpen, "its panel was placed against the old value: it closes when the dialog moves up");
        }

        [Test]
        public void After_Router_Reset_a_new_dialog_sorts_above_the_ones_left([Values("settings", "advanced")] string route)
        {
            Navigate(route);   // one or two routed Modals
            UI.Modal.OpenAsync(new FakeRequest());
            var left = UI.Modal.TopScreen;

            UI.Router.Reset();
            UI.Modal.OpenAsync(new FakeRequest());

            Assert.AreEqual(1000, Order(left), "the dialog left takes the first value again");
            Assert.Greater(Order(UI.Modal.TopScreen), Order(left), "the new one sorts above it");
        }

        [Test]
        public void A_dialog_opened_after_a_lower_layer_left_sorts_above_the_top()
        {
            using var cts = new CancellationTokenSource();
            UI.Modal.OpenAsync(new FakeRequest(), ct: cts.Token);
            UI.Modal.OpenAsync(new FakeRequest());
            var top = UI.Modal.TopScreen;

            cts.Cancel();   // the bottom one leaves
            UI.Modal.OpenAsync(new FakeRequest());

            Assert.AreEqual(1000, Order(top), "the dialog left moves down to the first value");
            Assert.AreEqual(1001, Order(UI.Modal.TopScreen), "the new one sorts above it, not level with it");
        }
    }
}
