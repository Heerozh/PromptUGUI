using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using R3;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;
using Text = PromptUGUI.Controls.Text;

namespace PromptUGUI.Tests.PlayMode.Perf
{
    /// <summary>
    /// A table against a plain virtual list of the same data (spec 2026-12-09-scrolllist-table §8): 8 columns of 80, the
    /// first frozen, 1000 rows of 24 in a 400 × 504 list (20 rows in view under a 24 header). The plain list shows the same
    /// 8 texts per row in an <c>&lt;HStack&gt;</c> — no header, no sideways scrolling, no sorting of its own (its host
    /// sorts and pushes again). Per round, each list on a Screen of its own, the two alternating: open, first push (and
    /// the canvas update after it), a second push in another order, a sort, one frame of sideways scrolling, one row of
    /// scrolling down, and the batches of a rendered frame. Then the draw calls once more with a <c>&lt;Btn&gt;</c> in every
    /// scrolled cell (a material the frozen text column does not have). Logs medians. Explicit: run it by its full name.
    /// </summary>
    [Explicit, Category("Perf")]
    [NoAutoStaticsCleanup]
    public class ScrollListTableBenchmark
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const int Rows = 1000;
        private const int Columns = 8;
        private const float RowHeight = 24f;

        private static string Cells(string attrs)
        {
            var sb = new System.Text.StringBuilder();
            for (var c = 0; c < Columns; c++)
                sb.Append($"<Text id='c{c}' {attrs} fontSize='12' wrap='false' overflow='ellipsis'>x</Text>");
            return sb.ToString();
        }

        // The first cell text (frozen in the table), the others buttons: a surface and a label each.
        private static string ButtonCells(string attrs)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append($"<Text id='c0' {attrs} fontSize='12' wrap='false'>x</Text>");
            for (var c = 1; c < Columns; c++)
                sb.Append($"<Btn id='c{c}' {attrs} fontSize='12'>x</Btn>");
            return sb.ToString();
        }

        private static string HeaderColumns()
        {
            var sb = new System.Text.StringBuilder();
            for (var c = 0; c < Columns; c++)
                sb.Append($"<Column cell='c{c}' width='80' sort='{(c == 0 ? "asc" : "desc")}' fontSize='12'>Col {c}</Column>");
            return sb.ToString();
        }

        private static readonly string Document =
            "<?xml version='1.0' encoding='utf-8'?>\n<PromptUGUI version='1'>"
            + $"<Template name='TableRow'><Frame width='stretch' height='{RowHeight}'>"
            + "<Frame anchor='bottom-stretch' height='1' color='#ffffff/0.1'/>"
            + Cells("anchor='stretch' margin='0,4'") + "</Frame></Template>"
            + $"<Template name='PlainRow'><HStack width='stretch' height='{RowHeight}' spacing='0'>"
            + Cells("width='80'") + "</HStack></Template>"
            + $"<Template name='TableBtnRow'><Frame width='stretch' height='{RowHeight}'>"
            + ButtonCells("anchor='stretch' margin='2,4'") + "</Frame></Template>"
            + $"<Template name='PlainBtnRow'><HStack width='stretch' height='{RowHeight}' spacing='0'>"
            + ButtonCells("width='80' height='20'") + "</HStack></Template>"
            + "<Screen name='Table'><Frame anchor='stretch'>"
            + $"<ScrollList id='l' anchor='top-left' width='400' height='{RowHeight * 21}' itemTemplate='TableRow' virtualize='true'"
            + $" headerHeight='{RowHeight}' frozenColumns='1' mask=''>" + HeaderColumns()
            + "<Scrollbar overlay='true'/><Scrollbar axis='horizontal' overlay='true'/></ScrollList>"
            + "</Frame></Screen>"
            + "<Screen name='Plain'><Frame anchor='stretch'>"
            + $"<ScrollList id='l' anchor='top-left' width='400' height='{RowHeight * 20}' itemTemplate='PlainRow' virtualize='true' mask=''>"
            + "<Scrollbar overlay='true'/></ScrollList>"
            + "</Frame></Screen>"
            + "<Screen name='TableBtn'><Frame anchor='stretch'>"
            + $"<ScrollList id='l' anchor='top-left' width='400' height='{RowHeight * 21}' itemTemplate='TableBtnRow' virtualize='true'"
            + $" headerHeight='{RowHeight}' frozenColumns='1' mask=''>" + HeaderColumns()
            + "<Scrollbar overlay='true'/><Scrollbar axis='horizontal' overlay='true'/></ScrollList>"
            + "</Frame></Screen>"
            + "<Screen name='PlainBtn'><Frame anchor='stretch'>"
            + $"<ScrollList id='l' anchor='top-left' width='400' height='{RowHeight * 20}' itemTemplate='PlainBtnRow' virtualize='true' mask=''>"
            + "<Scrollbar overlay='true'/></ScrollList>"
            + "</Frame></Screen></PromptUGUI>";

        private sealed class Member
        {
            public readonly int Id;
            public readonly string[] Values = new string[Columns];
            public readonly int Score;

            public Member(int id)
            {
                Id = id;
                Score = (id * 7919) % 1000;
                for (var c = 0; c < Columns; c++) Values[c] = ((id * (c + 3) * 2654435761L) % 100000).ToString();
            }
        }

        private static void Bind(IControl row, Member m)
        {
            for (var c = 0; c < Columns; c++) row.Get<Text>("c" + c).TextValue = m.Values[c];
        }

        private sealed class Round
        {
            public double Open, Push, Canvas, Repush, Sort, Sideways, Down;
            public long Batches;
        }

        private static IEnumerator Measure(string screenName, bool table, List<Member> members, Round round)
        {
            var watch = new Stopwatch();
            System.GC.Collect();
            watch.Restart();
            var screen = UI.Open(screenName);
            round.Open = watch.Elapsed.TotalMilliseconds;

            var list = screen.Get<ScrollList>("l");
            var tick = (IScrollTickHost)list;
            if (table)
                for (var c = 0; c < Columns; c++)
                {
                    var column = c;
                    list.SortKey<Member, string>("c" + c, m => m.Values[column]);
                }
            var feed = new Subject<IReadOnlyList<Member>>();
            list.BindItems(feed, (IControl row, Member m) => Bind(row, m), key: m => m.Id);

            watch.Restart();
            feed.OnNext(members);
            tick.OnScrollLateUpdate();
            round.Push = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            Canvas.ForceUpdateCanvases();
            round.Canvas = watch.Elapsed.TotalMilliseconds;

            var reversed = Enumerable.Reverse(members).ToList();
            watch.Restart();
            feed.OnNext(reversed);
            tick.OnScrollLateUpdate();
            Canvas.ForceUpdateCanvases();
            round.Repush = watch.Elapsed.TotalMilliseconds;

            // A sort: the table's header click; the plain list's host sorts and pushes again.
            watch.Restart();
            if (table) list.Table.Columns[3].SimulateClick();
            else feed.OnNext(members.OrderByDescending(m => m.Values[3]).ToList());
            tick.OnScrollLateUpdate();
            Canvas.ForceUpdateCanvases();
            round.Sort = watch.Elapsed.TotalMilliseconds;

            if (table)
            {
                watch.Restart();
                list.Table.HorizontalOffset = 37f;
                tick.OnScrollLateUpdate();
                Canvas.ForceUpdateCanvases();
                round.Sideways = watch.Elapsed.TotalMilliseconds;
            }

            yield return null;
            var content = list.ContentRect;
            watch.Restart();
            content.anchoredPosition = new Vector2(content.anchoredPosition.x, content.anchoredPosition.y + RowHeight);
            list.RefreshWindow();
            tick.OnScrollLateUpdate();
            Canvas.ForceUpdateCanvases();
            round.Down = watch.Elapsed.TotalMilliseconds;

            // The draw calls of a rendered frame with the window in view: the editor's render stats (UnityStats.drawCalls),
            // read by reflection — this assembly also builds for players, where there are none: -1. 0 = no frame was drawn.
            yield return new WaitForEndOfFrame();
            yield return new WaitForEndOfFrame();
            round.Batches = EditorBatches();

            UI.Close(screenName);
            yield return null;
        }

        private static readonly System.Reflection.PropertyInfo s_batches = System.AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("UnityEditor.UnityStats")).FirstOrDefault(t => t != null)
            ?.GetProperty("drawCalls", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);

        private static long EditorBatches() => s_batches != null ? System.Convert.ToInt64(s_batches.GetValue(null)) : -1;

        // Only the draw calls of a rendered frame (the rows with buttons): opened, pushed, scrolled sideways a little.
        private static IEnumerator MeasureDrawCalls(string screenName, List<Member> members, long[] result)
        {
            var screen = UI.Open(screenName);
            var list = screen.Get<ScrollList>("l");
            var tick = (IScrollTickHost)list;
            var feed = new Subject<IReadOnlyList<Member>>();
            list.BindItems(feed, (IControl row, Member m) =>
            {
                row.Get<Text>("c0").TextValue = m.Values[0];
                for (var c = 1; c < Columns; c++) row.Get<Btn>("c" + c).Text = m.Values[c];
            }, key: m => m.Id);
            feed.OnNext(members);
            tick.OnScrollLateUpdate();
            if (list.Table != null) list.Table.HorizontalOffset = 37f;
            tick.OnScrollLateUpdate();
            Canvas.ForceUpdateCanvases();
            yield return null;
            yield return new WaitForEndOfFrame();
            yield return new WaitForEndOfFrame();
            result[0] = EditorBatches();
            UI.Close(screenName);
            yield return null;
        }

        [UnityTest, Timeout(600000)]
        public IEnumerator Table_against_a_plain_virtual_list()
        {
            const int rounds = 5;
            var members = new List<Member>();
            for (var i = 0; i < Rows; i++) members.Add(new Member(i));
            UI.LoadDocument("bench", Document);
            var tables = new List<Round>();
            var plains = new List<Round>();
            // A warm-up of each, then the rounds, alternating so drift in the machine falls on both alike.
            for (var r = -1; r < rounds; r++)
            {
                var t = new Round();
                yield return Measure("Table", table: true, members, t);
                var p = new Round();
                yield return Measure("Plain", table: false, members, p);
                if (r < 0) continue;
                tables.Add(t);
                plains.Add(p);
            }
            var tableBtn = new long[1];
            var plainBtn = new long[1];
            yield return MeasureDrawCalls("TableBtn", members, tableBtn);
            yield return MeasureDrawCalls("PlainBtn", members, plainBtn);
            Debug.Log($"Table vs plain virtual list — {Rows} rows × {Columns} columns, median of {rounds} rounds, ms\n"
                      + Line("open", tables, plains, x => x.Open)
                      + Line("first push + window", tables, plains, x => x.Push)
                      + Line("canvas update after it", tables, plains, x => x.Canvas)
                      + Line("second push (reversed)", tables, plains, x => x.Repush)
                      + Line("sort (header click / host re-push)", tables, plains, x => x.Sort)
                      + Line("one frame sideways", tables, plains, x => x.Sideways)
                      + Line("one row down", tables, plains, x => x.Down)
                      + $"draw calls of a frame: table {Median(tables.Select(x => (double)x.Batches))} | "
                      + $"plain {Median(plains.Select(x => (double)x.Batches))}\n"
                      + $"draw calls, a button in every scrolled cell: table {tableBtn[0]} | plain {plainBtn[0]}");
        }

        private static string Line(string what, List<Round> tables, List<Round> plains, System.Func<Round, double> pick)
            => $"{what}: table {Median(tables.Select(pick)):F2} | plain {Median(plains.Select(pick)):F2}\n";

        private static double Median(IEnumerable<double> values)
        {
            var copy = values.ToArray();
            System.Array.Sort(copy);
            var mid = copy.Length / 2;
            return copy.Length % 2 == 1 ? copy[mid] : (copy[mid - 1] + copy[mid]) / 2;
        }
    }
}
