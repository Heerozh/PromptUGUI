using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using R3;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Text = PromptUGUI.Controls.Text;

namespace PromptUGUI.Tests.Perf
{
    /// <summary>
    /// A feed whose rows come in four forms — a header, a card, a line, a group summary (spec 2026-12-16-virtual-list-rows
    /// §1). Written the two ways a virtual list allows: one row template holding every form, the bind hiding three of them,
    /// and one template per form picked per item. Median cost of the first push and of a scroll step (the list's own
    /// sync, then the canvas update) per item count. Each test logs a table.
    /// <para>The first test only uses API that predates the per-item templates, so it runs on an older version for an A/B.</para>
    /// </summary>
    [Explicit, Category("Perf")]
    public class ScrollListRowFormsBenchmark
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const string Header =
            "<HStack id='header' width='stretch' height='20' spacing='4'><Image size='12x12'/>"
            + "<Text id='headerLabel' width='stretch' fontSize='14'/><Text fontSize='12'>3</Text></HStack>";

        private const string Ship =
            "<Frame size='28x28'><Image anchor='stretch'/><Image anchor='top-left' size='8x8'/>"
            + "<Text anchor='bottom-right' fontSize='10'>2</Text></Frame>";

        private const string Card =
            "<VStack id='card' width='stretch' spacing='2' padding='4'>"
            + "<HStack width='stretch' spacing='4'><Image size='16x16'/><Text id='cardTitle' width='stretch' fontSize='14'/>"
            + "<Text fontSize='12'>12:00</Text></HStack>"
            + "<HStack width='stretch' spacing='4'><Frame size='32x32'><Image anchor='stretch'/></Frame>"
            + Ship + Ship + Ship + "<Text fontSize='12'>VS</Text>" + Ship + Ship + Ship
            + "<Frame size='32x32'><Image anchor='stretch'/></Frame></HStack>"
            + "<HStack width='stretch'><Frame width='stretch' height='1'/><Btn size='60x18'>More</Btn></HStack>"
            + "</VStack>";

        private const string Line =
            "<HStack id='line' width='stretch' height='24' spacing='4'><Frame size='4x24'/>"
            + "<Text id='lineLabel' width='stretch' fontSize='12'/><Image size='16x16'/><Image size='16x16'/><Image size='16x16'/>"
            + "</HStack>";

        private const string Group =
            "<HStack id='group' width='stretch' height='36' spacing='4'><Image size='28x28'/>"
            + "<VStack width='stretch' spacing='2'><Text id='groupLabel' fontSize='14'/><Progress width='stretch' height='4' value='0.5'/>"
            + "</VStack><Text fontSize='12'>9</Text></HStack>";

        private static readonly string[] FormNames = { "FeedHeader", "FeedCard", "FeedLine", "FeedGroup" };
        private static readonly string[] FormIds = { "header", "card", "line", "group" };

        private static string Templates() =>
            $"<Template name='FeedHeader'>{Header}</Template><Template name='FeedCard'>{Card}</Template>"
            + $"<Template name='FeedLine'>{Line}</Template><Template name='FeedGroup'>{Group}</Template>"
            + $"<Template name='FeedAll'><VStack width='stretch'>{Header}{Card}{Line}{Group}</VStack></Template>";

        private sealed class Item
        {
            public readonly int Id;
            public readonly int Form;
            public readonly string Label;

            public Item(int id)
            {
                Id = id;
                Form = id % 8 == 0 ? 0 : id % 13 == 0 ? 3 : id % 5 < 2 ? 2 : 1;
                Label = "#" + id;
            }
        }

        private static List<Item> Items(int count)
        {
            var items = new List<Item>(count);
            for (var i = 0; i < count; i++) items.Add(new Item(i));
            return items;
        }

        private static ScrollList Open(string itemTemplate)
        {
            UI.LoadDocument("bench", "<?xml version='1.0' encoding='utf-8'?>\n<PromptUGUI version='1'>" + Templates()
                + "<Screen name='S'><Frame anchor='top-left' width='600' height='800'>"
                + $"<ScrollList id='sl' width='300' height='500' itemTemplate='{itemTemplate}' virtualize='true' spacing='2'/>"
                + "</Frame></Screen></PromptUGUI>");
            var list = UI.Open("S").Get<ScrollList>("sl");
            Canvas.ForceUpdateCanvases();
            return list;
        }

        // One template: show the item's form, hide the other three, then fill it.
        private static void BindAll(IControl row, Item item)
        {
            for (var f = 0; f < 4; f++) row.Get(FormIds[f]).Hidden = f != item.Form;
            Fill(row, item);
        }

        private static void Fill(IControl row, Item item)
        {
            switch (item.Form)
            {
                case 0: row.Get<Text>("headerLabel").TextValue = item.Label; break;
                case 1: row.Get<Text>("cardTitle").TextValue = item.Label; break;
                case 2: row.Get<Text>("lineLabel").TextValue = item.Label; break;
                default: row.Get<Text>("groupLabel").TextValue = item.Label; break;
            }
        }

        private static RectTransform ContentOf(ScrollList list) =>
            (RectTransform)list.GameObject.transform.Find("Viewport/Content");

        private static double Median(List<double> values)
        {
            values.Sort();
            return values[values.Count / 2];
        }

        private delegate void Bind(ScrollList list, List<Item> items);

        private static (double push, double sync, double canvas) Measure(string itemTemplate, Bind bind, int count)
        {
            var pushes = new List<double>();
            var syncs = new List<double>();
            var canvases = new List<double>();
            for (var round = 0; round < 3; round++)
            {
                UI.ResetForTests();
                var list = Open(itemTemplate);
                var items = Items(count);
                var sw = Stopwatch.StartNew();
                bind(list, items);
                Canvas.ForceUpdateCanvases();
                pushes.Add(sw.Elapsed.TotalMilliseconds);

                var content = ContentOf(list);
                var s = 0f;
                for (var step = 0; step < 240; step++)
                {
                    s += 37f;
                    content.anchoredPosition = new Vector2(content.anchoredPosition.x, s);
                    sw.Restart();
                    list.RefreshWindow();
                    var sync = sw.Elapsed.TotalMilliseconds;
                    sw.Restart();
                    Canvas.ForceUpdateCanvases();
                    var canvas = sw.Elapsed.TotalMilliseconds;
                    if (step < 80) continue;   // the pools fill up first
                    syncs.Add(sync);
                    canvases.Add(canvas);
                }
            }
            return (Median(pushes), Median(syncs), Median(canvases));
        }

        private const string Legend =
            "Virtual list of four row forms — median ms. push = first push + canvas update; step = a 37 px scroll: "
            + "sync = the list's window sync (bind / build), canvas = Canvas.ForceUpdateCanvases (layout + meshes)\n";

        [Test]
        public void One_template_with_hidden_forms()
        {
            var table = new StringBuilder(Legend);
            table.AppendLine("     N |  push | step sync | step canvas");
            foreach (var n in new[] { 200, 2000 })
            {
                var (push, sync, canvas) = Measure("FeedAll",
                    (list, items) => list.BindItems(Observable.Return<IReadOnlyList<Item>>(items),
                        (IControl row, Item item) => BindAll(row, item), item => item.Id), n);
                table.AppendLine($"{n,6} | {push,5:F1} | {sync,9:F2} | {canvas,11:F2}");
                Debug.Log($"[RowForms] one template, N={n}: push {push:F1} ms, step sync {sync:F2} ms, step canvas {canvas:F2} ms");
            }
            Debug.Log("One template with hidden forms\n" + table);
        }

        [Test]
        public void A_template_per_form()
        {
            var table = new StringBuilder(Legend);
            table.AppendLine("     N |  push | step sync | step canvas");
            foreach (var n in new[] { 200, 2000 })
            {
                var (push, sync, canvas) = Measure(string.Join(" ", FormNames),
                    (list, items) => list.BindItems(Observable.Return<IReadOnlyList<Item>>(items),
                        item => FormNames[item.Form], (IControl row, Item item) => Fill(row, item), item => item.Id), n);
                table.AppendLine($"{n,6} | {push,5:F1} | {sync,9:F2} | {canvas,11:F2}");
                Debug.Log($"[RowForms] a template per form, N={n}: push {push:F1} ms, step sync {sync:F2} ms, step canvas {canvas:F2} ms");
            }
            Debug.Log("A template per form\n" + table);
        }
    }
}
