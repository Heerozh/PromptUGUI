using System.Collections.Generic;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using R3;
using UnityEngine;

namespace PromptUGUI.Tests.Router
{
    /// <summary>
    /// A popup opened on a page that another routed Page sits over (spec 2026-10-19 §18). A child page that does not
    /// fill the screen leaves its parent's controls in reach; what opens from one of them sorts above the page on top —
    /// two above its own page would put it under that one, opened and not seen. Whether a layer appearing later covers
    /// it still goes by its own page, so a page switch closes it as before.
    /// </summary>
    public class PopupPageLayerTests
    {
        private const string HomeXml = @"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='home'>
  <Btn id='info' anchor='top-left' size='40x40'>i</Btn>
  <Btn id='more' anchor='top-right' size='40x40'>m</Btn>
  <Popover id='tip' on='click@info'><Btn id='deeper' width='60' height='20'>d</Btn></Popover>
  <Popover id='sub' on='click@deeper'><Frame width='40' height='20'/></Popover>
  <Popover id='menu' on='click@more' dismiss='block'><Frame width='60' height='40'/></Popover>
  <TabMenu id='tabs' anchor='bottom-left' transition='0'><Tab id='x' text='X' isOn='true'/><Tab id='y' text='Y'/></TabMenu>
</Screen></PromptUGUI>";

        private const string ShopXml = @"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='shop'>
  <Btn id='buy' anchor='center' size='40x40'>b</Btn>
  <Popover id='note' on='click@buy'><Frame width='60' height='20'/></Popover>
</Screen></PromptUGUI>";

        private const string BattleXml = @"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='battle'><Image id='bg' anchor='stretch'/></Screen></PromptUGUI>";

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            PopupBounds.BoundsOverride = () => new Rect(-1000f, -1000f, 2000f, 2000f);
            var files = new Dictionary<string, string>
            {
                ["home"] = HomeXml,
                ["shop"] = ShopXml,
                ["battle"] = BattleXml,
            };
            UI.SourceResolver = src => AwaitableHelpers.Completed(files.TryGetValue(src, out var v) ? v : null);
            // home ─┬─ shop
            //       └─ battle
            UI.Router.Map("home", "home");
            UI.Router.Map("shop", "shop", parent: "home");
            UI.Router.Map("battle", "battle", parent: "home");
        }

        [TearDown] public void TearDown() => UI.ResetForTests();

        private static void Open(string route) => UI.Router.Open(route).GetAwaiter().GetResult();

        private static int PageOrder(string screen) => UI.Get(screen).RootGameObject.GetComponent<Canvas>().sortingOrder;

        private static int Order(Popover p) => p.GameObject.GetComponent<Canvas>().sortingOrder;

        [Test]
        public void A_popover_opened_under_a_child_page_sorts_above_it()
        {
            Open("shop");   // home (0) / shop (10): shop leaves home's buttons in reach

            UI.Get("home").Get<Btn>("info").SimulateClick();

            var tip = UI.Get("home").Get<Popover>("tip");
            Assert.IsTrue(tip.IsOpen, "precondition: its trigger was in reach");
            Assert.AreEqual(PageOrder("shop") + PopupChain.SortingOffset, Order(tip),
                "two above its own page is under the page on top: opened, and not seen");
        }

        [Test]
        public void Its_catcher_goes_up_with_it()
        {
            Open("shop");

            UI.Get("home").Get<Btn>("more").SimulateClick();

            var menu = UI.Get("home").Get<Popover>("menu");
            Assert.IsTrue(menu.IsOpen, "precondition");
            var catcher = UI.Get("home").RootGameObject.transform.Find(PopupCore.BlockerName);
            Assert.IsNotNull(catcher, "precondition: dismiss='block' hangs a catcher on its root canvas");
            var order = catcher.GetComponent<Canvas>().sortingOrder;
            Assert.AreEqual(Order(menu) - 1, order, "just below its panel");
            Assert.Greater(order, PageOrder("shop"), "a press on the page on top is a press outside, too");
        }

        [Test]
        public void A_popover_opened_from_a_lifted_one_stacks_above_it()
        {
            Open("shop");
            UI.Get("home").Get<Btn>("info").SimulateClick();

            UI.Get("home").Get<Btn>("deeper").SimulateClick();

            var sub = UI.Get("home").Get<Popover>("sub");
            Assert.IsTrue(sub.IsOpen, "precondition");
            Assert.AreEqual(2, PopupChain.Count, "precondition: sub is tip's child");
            Assert.AreEqual(PageOrder("shop") + PopupChain.SortingOffset + 2, Order(sub), "one level up, two orders up");
        }

        [Test]
        public void A_TabMenu_opened_under_a_child_page_sorts_above_it()
        {
            Open("shop");
            var tabs = UI.Get("home").Get<TabMenu>("tabs");

            tabs.Expand();

            Assert.IsTrue(tabs.IsExpanded, "precondition");
            var panel = tabs.RectTransform.Find("Popup").GetComponent<Canvas>();
            Assert.AreEqual(PageOrder("shop") + PopupChain.SortingOffset, panel.sortingOrder,
                "every popup sorts by the same rule");
        }

        [Test]
        public void On_the_top_page_it_sorts_two_above_that_page()
        {
            Open("shop");

            UI.Get("shop").Get<Btn>("buy").SimulateClick();

            var note = UI.Get("shop").Get<Popover>("note");
            Assert.IsTrue(note.IsOpen, "precondition");
            Assert.AreEqual(PageOrder("shop") + PopupChain.SortingOffset, Order(note));
        }

        [Test]
        public void With_no_page_over_its_own_it_sorts_two_above_its_own()
        {
            Open("home");

            UI.Get("home").Get<Btn>("info").SimulateClick();

            Assert.AreEqual(PageOrder("home") + PopupChain.SortingOffset, Order(UI.Get("home").Get<Popover>("tip")));
        }

        [Test]
        public void A_page_appearing_still_closes_it_as_covered()
        {
            Open("shop");
            UI.Get("home").Get<Btn>("info").SimulateClick();
            var tip = UI.Get("home").Get<Popover>("tip");
            var closes = new List<PopoverCloseReason>();
            tip.OnClosed.Subscribe(closes.Add);

            Open("battle");   // a sibling takes shop's place, over home again

            Assert.IsFalse(tip.IsOpen, "a new page still covers it by its own page");
            CollectionAssert.AreEqual(new[] { PopoverCloseReason.Covered }, closes);
        }
    }
}
