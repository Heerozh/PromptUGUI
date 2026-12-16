using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using R3;
using UnityEngine;
using UnityEngine.TestTools;
using PromptScreen = PromptUGUI.Application.Screen;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// Disposing a control disposes every control under it, each exactly once. Every way a subtree goes away does
    /// this: a list row retired, the placeholder rows a first push replaces, an instance disposed through its root,
    /// a Screen closing. Before, only the root's own <c>Dispose</c> ran. The controls inside kept what their own
    /// <c>Dispose</c> releases, such as their slot in the locale-font set, for as long as the process lived.
    /// </summary>
    public class ControlDisposeCascadeTests
    {
        /// <summary>Counts the calls to its <c>Dispose</c>; can be told to throw from it.</summary>
        public sealed class DisposeProbe : Control
        {
            public int Disposals;
            public bool Throw;

            public override void OnAttached() { }

            public override void Dispose()
            {
                Disposals++;
                if (Throw) throw new System.InvalidOperationException("probe threw");
                base.Dispose();
            }
        }

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            UI.Registry.Register<DisposeProbe>("DisposeProbe", null);
        }

        [TearDown] public void TearDown() => UI.ResetForTests();

        private const string Doc = @"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'>
  <Template name='Row'>
    <Frame height='30'>
      <DisposeProbe id='a'/>
      <Frame><DisposeProbe id='b'/></Frame>
    </Frame>
  </Template>
  <Screen name='S'>
    <Frame id='layer' anchor='stretch'/>
    <Frame id='tree' anchor='stretch'>
      <DisposeProbe id='s1'/>
      <Frame><DisposeProbe id='s2'/></Frame>
    </Frame>
    <ScrollList id='list' size='100x300' itemTemplate='Row'>
      <Row id='ph'/>
    </ScrollList>
  </Screen>
</PromptUGUI>";

        private static PromptScreen Open()
        {
            UI.LoadDocument("test", Doc);
            return UI.Open("S");
        }

        private static List<IControl> Push(ScrollList list, ReactiveProperty<IReadOnlyList<int>> items)
        {
            var rows = new List<IControl>();
            list.BindItems(items, (IControl row, int _) => rows.Add(row));
            Canvas.ForceUpdateCanvases();
            return rows;
        }

        [Test]
        public void Disposing_an_instance_root_disposes_every_control_inside_it_once()
        {
            var screen = Open();
            var root = screen.Instantiate("Row", screen.Get("layer"));
            var a = root.Get<DisposeProbe>("a");
            var b = root.Get<DisposeProbe>("b");
            var go = root.GameObject;

            root.Dispose();

            Assert.AreEqual(1, a.Disposals, "a direct child");
            Assert.AreEqual(1, b.Disposals, "a grandchild");
            Assert.IsTrue(go == null, "the instance is destroyed");
        }

        [Test]
        public void A_row_the_list_retires_disposes_the_controls_inside_it()
        {
            var screen = Open();
            var list = screen.Get<ScrollList>("list");
            var items = new ReactiveProperty<IReadOnlyList<int>>(new[] { 1, 2, 3 });
            var rows = Push(list, items);
            var kept = rows[0].Get<DisposeProbe>("a");
            var retired = new[] { rows[1].Get<DisposeProbe>("a"), rows[2].Get<DisposeProbe>("b") };

            items.Value = new[] { 1 };

            Assert.AreEqual(0, kept.Disposals, "the row still in the list stays");
            Assert.AreEqual(1, retired[0].Disposals);
            Assert.AreEqual(1, retired[1].Disposals);
        }

        [Test]
        public void The_first_push_disposes_the_controls_inside_the_placeholder_rows()
        {
            var screen = Open();
            var placeholder = screen.Get<DisposeProbe>("ph/b");

            Push(screen.Get<ScrollList>("list"), new ReactiveProperty<IReadOnlyList<int>>(new[] { 1 }));

            Assert.AreEqual(1, placeholder.Disposals);
        }

        [Test]
        public void Closing_the_screen_disposes_each_control_once()
        {
            var screen = Open();
            var list = screen.Get<ScrollList>("list");
            var placeholder = screen.Get<DisposeProbe>("ph/a");
            var rows = Push(list, new ReactiveProperty<IReadOnlyList<int>>(new[] { 1, 2 }));
            var instance = screen.Instantiate("Row", screen.Get("layer"));
            var probes = new Dictionary<string, DisposeProbe>
            {
                ["static child"] = screen.Get<DisposeProbe>("s1"),
                ["static grandchild"] = screen.Get<DisposeProbe>("s2"),
                ["placeholder (already gone with the first push)"] = placeholder,
                ["row 1"] = rows[0].Get<DisposeProbe>("b"),
                ["row 2"] = rows[1].Get<DisposeProbe>("a"),
                ["instance child"] = instance.Get<DisposeProbe>("a"),
                ["instance grandchild"] = instance.Get<DisposeProbe>("b"),
            };

            UI.Close("S");

            foreach (var kv in probes) Assert.AreEqual(1, kv.Value.Disposals, kv.Key);
        }

        [Test]
        public void A_control_disposed_on_its_own_is_not_disposed_again_with_its_parent()
        {
            var screen = Open();
            var root = screen.Instantiate("Row", screen.Get("layer"));
            var a = root.Get<DisposeProbe>("a");

            a.Dispose();
            root.Dispose();

            Assert.AreEqual(1, a.Disposals);
        }

        [Test]
        public void A_control_moved_out_of_its_parent_is_still_destroyed()
        {
            var screen = Open();
            var root = screen.Instantiate("Row", screen.Get("layer"));
            var a = root.Get<DisposeProbe>("a");
            var moved = a.GameObject;
            moved.transform.SetParent(screen.Get("layer").RectTransform, false);

            root.Dispose();

            Assert.AreEqual(1, a.Disposals);
            Assert.IsTrue(moved == null, "the parent's destroy no longer takes it, so it destroys itself");
        }

        [Test]
        public void A_child_that_throws_does_not_stop_the_others()
        {
            var screen = Open();
            var root = screen.Instantiate("Row", screen.Get("layer"));
            root.Get<DisposeProbe>("a").Throw = true;
            var b = root.Get<DisposeProbe>("b");
            var go = root.GameObject;
            LogAssert.Expect(LogType.Error, new Regex("DisposeProbe.Dispose threw: .*probe threw"));

            root.Dispose();

            Assert.AreEqual(1, b.Disposals, "the sibling after it");
            Assert.IsTrue(go == null, "the root is still destroyed");
        }
    }
}
