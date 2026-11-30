using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using R3;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Text = PromptUGUI.Controls.Text;

namespace PromptUGUI.Tests.Perf
{
    /// <summary>
    /// A card grid — the case the grid virtualization spec was written for (2026-11-30
    /// scrolllist-grid-virtualization §1 / §8): four columns of cards shaped like an inventory's, a dozen nodes
    /// each. Per item count and list kind, the median cost of opening (the first push), of pushing the same items
    /// again, and of scrolling one row — each with the list's own tick and the canvas update after it. Each test
    /// logs a table.
    /// <para>Its own assembly, like <see cref="ScrollListVirtualBenchmark"/>: run a test by its full name. The plain
    /// grid holds the editor for a while at N = 1000.</para>
    /// <para>The canvas update covers layout, the clipping pass and the meshes; the batching that follows at render
    /// time is not in it.</para>
    /// </summary>
    [Explicit, Category("Perf")]
    public class ScrollListVirtualGridBenchmark
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        // An inventory card: rarity glow at the foot, a name band, a bright line, a halo, a rim, the picture, a corner
        // letter, a state tag, the name, and the selected / dimmed overlays.
        private const string CardTemplate =
            "<Template name='Card'><Btn>"
            + "<Frame id='foot' anchor='bottom-stretch' height='34' radius='0,0,2,2' color='#3366ff/0.3'/>"
            + "<Frame id='band' anchor='bottom-stretch' height='12' color='#000/0.85'/>"
            + "<Frame id='line' anchor='bottom-stretch' height='0.5' margin='_,1,12,1'"
            + " color='to right, #88ccff, #4488cc 25%, #4488cc 75%, #88ccff'/>"
            + "<Frame id='halo' anchor='stretch' radius='2' glow='2' glowColor='#ffd700/0.5' hidden='true'/>"
            + "<Frame id='rim' anchor='stretch' radius='2' borderWidth='0.6' borderColor='to right, #ffffff, #4488cc 55%'"
            + " innerGlow='3' innerGlowColor='#4488cc/0.15'/>"
            + "<Image id='icon' anchor='stretch' margin='2,2,13,2' color='#3366ff'/>"
            + "<Text id='size' anchor='top-left' margin='1,_,_,3' height='13' fontSize='10' hidden='true'>S</Text>"
            + "<Frame id='state' anchor='top-right' size='10x7' margin='2,2,_,_' radius='1.5' color='#3366ff/0.55' hidden='true'>"
            + "<Text id='stateText' anchor='center-stretch' align='center' fontSize='6'>x</Text></Frame>"
            + "<Text id='name' anchor='bottom-stretch' margin='_,2,0,2' height='10' fontSize='6' align='center'"
            + " wrap='false' overflow='ellipsis'>card</Text>"
            + "<Frame id='sel' anchor='stretch' radius='2' borderWidth='0.8' borderColor='#e6f8ff' glow='4'"
            + " glowColor='#006cff/0.75' hidden='true'/>"
            + "<Frame id='dim' anchor='stretch' radius='2' color='#000/0.65' hidden='true'/>"
            + "</Btn></Template>";

        private const float CellHeight = 80f;
        private const float Spacing = 4f;

        private sealed class Item
        {
            public readonly int Id;
            public readonly string Name;

            public Item(int id)
            {
                Id = id;
                Name = "Card #" + id;
            }
        }

        private const string Legend =
            "ScrollList grid, 4 columns of 60x80 cards — median ms. open = first push + tick + canvas update; "
            + "re-push = the same items pushed again + tick + canvas update; scroll = one row down + tick + canvas update\n";

        [Test, Timeout(900000)]
        public void Plain_grid_open_repush_scroll()
        {
            var table = new StringBuilder(Legend);
            table.AppendLine("     N | open    | re-push | scroll  | cells");
            foreach (var n in new[] { 100, 1000 })
            {
                var r = Measure(virtualize: false, n, opens: 3, repeats: 10);
                table.AppendLine($"{n,6} | {r.Open,7:F1} | {r.Repush,7:F2} | {r.Scroll,7:F2} | {r.Cells}");
            }
            Debug.Log(table.ToString());
        }

        [Test, Timeout(900000)]
        public void Virtual_grid_open_repush_scroll()
        {
            var table = new StringBuilder(Legend);
            table.AppendLine("     N | open    | re-push | scroll  | cells");
            foreach (var n in new[] { 100, 1000, 10000 })
            {
                var r = Measure(virtualize: true, n, opens: 5, repeats: 30);
                table.AppendLine($"{n,6} | {r.Open,7:F1} | {r.Repush,7:F2} | {r.Scroll,7:F2} | {r.Cells}");
            }
            Debug.Log(table.ToString());
        }

        private struct Result
        {
            public double Open;
            public double Repush;
            public double Scroll;
            public int Cells;
        }

        private static Result Measure(bool virtualize, int n, int opens, int repeats)
        {
            var items = new List<Item>(n);
            for (var i = 0; i < n; i++) items.Add(new Item(i));

            var openTimes = new double[opens];
            var watch = new Stopwatch();
            ScrollList list = null;
            Subject<IReadOnlyList<Item>> feed = null;
            for (var o = 0; o < opens; o++)
            {
                (list, feed) = OpenGrid(virtualize);
                System.GC.Collect();
                watch.Restart();
                feed.OnNext(items);
                ((IScrollTickHost)list).OnScrollLateUpdate();   // what LateUpdate does in Play mode
                Canvas.ForceUpdateCanvases();
                openTimes[o] = watch.Elapsed.TotalMilliseconds;
            }

            // The last opened grid stays: warm it up, then time the same items pushed again.
            for (var i = 0; i < 3; i++)
            {
                feed.OnNext(new List<Item>(items));
                ((IScrollTickHost)list).OnScrollLateUpdate();
                Canvas.ForceUpdateCanvases();
            }
            var repushTimes = new double[repeats];
            for (var i = 0; i < repeats; i++)
            {
                var again = new List<Item>(items);
                watch.Restart();
                feed.OnNext(again);
                ((IScrollTickHost)list).OnScrollLateUpdate();
                Canvas.ForceUpdateCanvases();
                repushTimes[i] = watch.Elapsed.TotalMilliseconds;
            }

            // One row per step, from the top: every step brings one row into the window and sends one out of it.
            var content = (RectTransform)list.GameObject.transform.Find("Viewport/Content");
            var scrollTimes = new double[repeats];
            for (var i = 0; i < repeats; i++)
            {
                watch.Restart();
                var p = content.anchoredPosition;
                content.anchoredPosition = new Vector2(p.x, p.y + CellHeight + Spacing);
                ((IScrollTickHost)list).OnScrollLateUpdate();
                Canvas.ForceUpdateCanvases();
                scrollTimes[i] = watch.Elapsed.TotalMilliseconds;
            }

            var cells = content.childCount;
            if (virtualize)
                Assert.Less(cells, 60, "a virtual grid holds a window of cells, whatever N is");
            return new Result
            {
                Open = Median(openTimes),
                Repush = Median(repushTimes),
                Scroll = Median(scrollTimes),
                Cells = cells,
            };
        }

        private static (ScrollList List, Subject<IReadOnlyList<Item>> Feed) OpenGrid(bool virtualize)
        {
            UI.ResetForTests();
            var xml = "<?xml version='1.0' encoding='utf-8'?>\n<PromptUGUI version='1'>" + CardTemplate
                    + "<Screen name='S'><Frame anchor='top-left' width='270' height='360'>"
                    + "<ScrollList id='grid' anchor='stretch' itemTemplate='Card' columns='4' cellSize='60x80'"
                    + $" spacing='{Spacing}' padding='4' virtualize='{(virtualize ? "true" : "false")}'/>"
                    + "</Frame></Screen></PromptUGUI>";
            UI.LoadDocument("bench", xml);
            var list = UI.Open("S").Get<ScrollList>("grid");
            Canvas.ForceUpdateCanvases();
            var feed = new Subject<IReadOnlyList<Item>>();
            list.BindItems(feed, (IControl card, Item it) => Bind(card, it), key: it => it.Id);
            return (list, feed);
        }

        private static void Bind(IControl card, Item it)
        {
            card.Get<Text>("name").TextValue = it.Name;
            card.Get<Frame>("sel").Hidden = it.Id % 50 != 0;
            card.Get<Frame>("dim").Hidden = it.Id % 7 != 0;
            card.Get<Frame>("halo").Hidden = it.Id % 5 != 0;
            if (card is Btn btn) btn.OnClick.Subscribe(_ => { }).AddTo(card);
        }

        private static double Median(double[] values)
        {
            System.Array.Sort(values);
            var mid = values.Length / 2;
            return values.Length % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2;
        }
    }
}
