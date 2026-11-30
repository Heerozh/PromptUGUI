using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using R3;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;
using Text = PromptUGUI.Controls.Text;

namespace PromptUGUI.Tests.PlayMode.Perf
{
    /// <summary>
    /// Opening a large, styled Screen: an inventory-and-details panel of a few hundred nodes — a virtual card grid on the
    /// left, sockets and action buttons in the middle, a column of stat rows, chips and a collapsible on the right, all
    /// skinned through <c>&lt;Style&gt;</c> classes and templates. Per round: parse + expand the document, open the
    /// Screen, push 100 items into the grid (its first window of cards), and the canvas update after it; then the same
    /// Screen closed and opened again from the already-loaded document. Logs medians.
    /// <para>Play mode, not Edit Mode: outside Play mode the editor adds work of its own to a first layout of nested
    /// layout groups (twenty HStack rows of text in a VStack: about 50 ms there, 1.3 ms in Play mode), which buried the
    /// library's costs (spec 2026-11-30 screen-open-cost §3.5). Explicit: run it by its full name.</para>
    /// </summary>
    [Explicit, Category("Perf")]
    public class ScreenOpenBenchmark
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const string Styles =
            "<Style name='panel' radius='6' color='#101820/0.92' borderWidth='1' borderColor='#3a5070'/>"
            + "<Style name='card' sprite='none' radius='2' color='#203040' hoverColor='#304050' pressedColor='#101820'"
            + " pressedOffset='0,-0.5' disabledModulate='#8d95a3'/>"
            + "<Style name='title' fontSize='16' color='#e6f0ff'/>"
            + "<Style name='label' fontSize='11' color='#9fb3c8'/>"
            + "<Style name='value' fontSize='11' color='#ffffff' align='right'/>"
            + "<Style name='chip' radius='3' color='#2a3a50' hoverColor='#34465f'/>"
            + "<Style name='tab' color='#1a2433' selectedColor='#2f4a6a'/>"
            + "<Style name='action' radius='4' color='#2f5f8f' hoverColor='#3a70a8' pressedColor='#244a70'"
            + " pressedOffset='0,-1'/>";

        private const string Templates =
            // The inventory card: 13 nodes.
            "<Template name='Card'><Btn class='card'>"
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
            + "</Btn></Template>"
            // A stat row: 5 nodes.
            + "<Template name='StatRow'><Param name='label' default='x'/><Param name='value' default='0'/>"
            + "<HStack height='18' spacing='4'><Image size='12x12' color='#77ffaa'/>"
            + "<Text class='label' width='stretch'>{{label}}</Text><Text class='value' width='60'>{{value}}</Text>"
            + "<Text class='label' width='40'>+0</Text></HStack></Template>"
            // A socket: 3 nodes.
            + "<Template name='Socket'><Param name='label' default='S'/>"
            + "<Btn class='card' size='56x56'><Image anchor='stretch' margin='6,6,16,6' color='#556677'/>"
            + "<Text anchor='bottom-stretch' height='14' fontSize='9' align='center'>{{label}}</Text></Btn></Template>";

        private static string Rows(int n, string prefix)
        {
            var sb = new System.Text.StringBuilder();
            for (var i = 0; i < n; i++) sb.Append($"<StatRow label='{prefix} {i}' value='{100 + i * 7}'/>");
            return sb.ToString();
        }

        private static string Sockets(int n)
        {
            var sb = new System.Text.StringBuilder();
            for (var i = 0; i < n; i++)
                sb.Append($"<Socket label='S{i}' anchor='top-left' margin='{20 + (i / 4) * 70},_,_,{20 + (i % 4) * 70}'/>");
            return sb.ToString();
        }

        private static string Chips(int n)
        {
            var sb = new System.Text.StringBuilder();
            for (var i = 0; i < n; i++) sb.Append($"<Btn class='chip' width='64' height='20'>Tag {i}</Btn>");
            return sb.ToString();
        }

        private static readonly string Document =
            "<?xml version='1.0' encoding='utf-8'?>\n<PromptUGUI version='1'>" + Styles + Templates
            + "<Screen name='S'><Frame anchor='stretch'>"
            // Left: the library.
            + "<Frame id='left' class='panel' anchor='stretch-left' width='300' margin='10,_,10,10'>"
            + "<Text class='title' anchor='top-stretch' height='24' margin='8,8,_,8'>Inventory</Text>"
            + "<TabBar id='kinds' anchor='top-stretch' height='26' margin='36,8,_,8'>"
            + "<Tab class='tab' isOn='true'>Items</Tab><Tab class='tab'>Gear</Tab><Tab class='tab'>New</Tab></TabBar>"
            + "<TabBar id='filters' anchor='top-stretch' height='22' margin='66,8,_,8'>"
            + "<Tab class='tab' isOn='true'>All</Tab><Tab class='tab'>Rare</Tab><Tab class='tab'>Common</Tab><Tab class='tab'>Misc</Tab></TabBar>"
            + "<ScrollList id='grid' anchor='stretch' margin='94,8,30,8' itemTemplate='Card' columns='4' cellSize='64x84'"
            + " spacing='4' padding='4' virtualize='true'/>"
            + "<Text class='label' anchor='bottom-stretch' height='20' margin='_,8,6,8'>27 / 60</Text></Frame>"
            // Middle: sockets and actions.
            + "<Frame id='center' anchor='stretch' margin='10,330,10,330'>" + Sockets(8)
            + "<HStack anchor='bottom-stretch' height='44' spacing='12' margin='_,20,20,20'>"
            + "<Btn class='action' width='stretch'>Equip</Btn><Btn class='action' width='stretch'>Sell</Btn></HStack></Frame>"
            // Right: details.
            + "<Frame id='right' class='panel' anchor='stretch-right' width='300' margin='10,10,10,_'>"
            + "<VStack anchor='stretch' margin='8,8,8,8' spacing='6'>"
            + "<HStack height='48' spacing='8'><Image size='48x48' color='#334455'/>"
            + "<VStack width='stretch' height='48'><Text class='title' height='24'>Name</Text>"
            + "<Text class='label' height='18'>Type · Level</Text></VStack></HStack>"
            + "<Text class='title' height='20'>Stats</Text>" + Rows(20, "Stat")
            + "<Progress value='0.7' height='6' fillColor='#4caf50'/>"
            + "<Text class='title' height='20'>Tags</Text>"
            + "<HStack height='20' spacing='4'>" + Chips(4) + "</HStack>"
            + "<Collapsible text='More stats' transition='0'>" + Rows(10, "More") + "</Collapsible>"
            + "<Toggle isOn='true' height='20'>Compare</Toggle>"
            + "</VStack></Frame>"
            + "</Frame></Screen></PromptUGUI>";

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

        private static void Bind(IControl card, Item it)
        {
            card.Get<Text>("name").TextValue = it.Name;
            card.Get<Frame>("sel").Hidden = it.Id % 50 != 0;
            card.Get<Frame>("dim").Hidden = it.Id % 7 != 0;
            card.Get<Frame>("halo").Hidden = it.Id % 5 != 0;
        }

        [UnityTest, Timeout(600000)]
        public IEnumerator Open_a_large_styled_screen()
        {
            const int rounds = 9;
            var items = new List<Item>();
            for (var i = 0; i < 100; i++) items.Add(new Item(i));
            var load = new double[rounds];
            var open = new double[rounds];
            var push = new double[rounds];
            var canvas = new double[rounds];
            var reopen = new double[rounds];
            int nodes = 0, cards = 0;
            var watch = new Stopwatch();
            for (var r = 0; r < rounds; r++)
            {
                yield return null;   // each round on a frame of its own, after the last one's destroys
                UI.ResetForTests();
                System.GC.Collect();
                watch.Restart();
                UI.LoadDocument("bench", Document);
                load[r] = watch.Elapsed.TotalMilliseconds;

                watch.Restart();
                var screen = UI.Open("S");
                open[r] = watch.Elapsed.TotalMilliseconds;

                var list = screen.Get<ScrollList>("grid");
                var feed = new Subject<IReadOnlyList<Item>>();
                list.BindItems(feed, (IControl card, Item it) => Bind(card, it), key: it => it.Id);
                watch.Restart();
                feed.OnNext(items);
                ((IScrollTickHost)list).OnScrollLateUpdate();
                push[r] = watch.Elapsed.TotalMilliseconds;

                watch.Restart();
                Canvas.ForceUpdateCanvases();
                canvas[r] = watch.Elapsed.TotalMilliseconds;

                nodes = screen.RootGameObject.GetComponentsInChildren<Transform>(true).Length;
                cards = list.GameObject.transform.Find("Viewport/Content").childCount;

                // Closed and opened again: the document is loaded, only the build is paid.
                UI.Close("S");
                watch.Restart();
                var again = UI.Open("S");
                reopen[r] = watch.Elapsed.TotalMilliseconds;
                UI.Close("S");
            }
            Debug.Log($"Large styled screen ({nodes} transforms incl. {cards} cards) — median of {rounds} rounds, ms\n"
                      + $"load (parse + expand) {Median(load):F2} | open {Median(open):F2} | first push of 100 items {Median(push):F2}"
                      + $" | canvas update {Median(canvas):F2} | reopen {Median(reopen):F2}\n"
                      + "opens: " + string.Join(" ", System.Array.ConvertAll(open, v => v.ToString("F1")))
                      + "\ncanvas updates: " + string.Join(" ", System.Array.ConvertAll(canvas, v => v.ToString("F1"))));
        }

        private static readonly Unity.Profiling.ProfilerMarker s_load = new("Bench.Load");
        private static readonly Unity.Profiling.ProfilerMarker s_open = new("Bench.Open");
        private static readonly Unity.Profiling.ProfilerMarker s_push = new("Bench.Push");
        private static readonly Unity.Profiling.ProfilerMarker s_canvas = new("Bench.Canvas");

        /// <summary>One warm-up round, then one round with each stage in its own profiler marker — for a profiler capture.</summary>
        [UnityTest, Timeout(600000)]
        public IEnumerator One_marked_round_for_the_profiler()
        {
            yield return null;
            var items = new List<Item>();
            for (var i = 0; i < 100; i++) items.Add(new Item(i));
            for (var r = 0; r < 2; r++)
            {
                var marked = r == 1;
                UI.ResetForTests();
                System.GC.Collect();
                if (marked) s_load.Begin();
                UI.LoadDocument("bench", Document);
                if (marked) s_load.End();

                if (marked) s_open.Begin();
                var screen = UI.Open("S");
                if (marked) s_open.End();

                var list = screen.Get<ScrollList>("grid");
                var feed = new Subject<IReadOnlyList<Item>>();
                list.BindItems(feed, (IControl card, Item it) => Bind(card, it), key: it => it.Id);
                if (marked) s_push.Begin();
                feed.OnNext(items);
                ((IScrollTickHost)list).OnScrollLateUpdate();
                if (marked) s_push.End();

                if (marked) s_canvas.Begin();
                Canvas.ForceUpdateCanvases();
                if (marked) s_canvas.End();
            }
        }

        private static double Median(double[] values)
        {
            var copy = (double[])values.Clone();
            System.Array.Sort(copy);
            var mid = copy.Length / 2;
            return copy.Length % 2 == 1 ? copy[mid] : (copy[mid - 1] + copy[mid]) / 2;
        }
    }
}
