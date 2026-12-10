using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using R3;
using Unity.Scripting.LifecycleManagement;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// The sort behind a table's headers (spec 2026-12-09-scrolllist-table §5.7): a value per column registered by the host,
    /// compared alone — equal values keep the host's order, in both directions.
    /// </summary>
    [NoAutoStaticsCleanup]
    public class ListSorterTests
    {
        private class Member
        {
            public string Name;
            public int Level;
            public long Score;
            public override string ToString() => Name;
        }

        private sealed class Officer : Member { }

        // The host's order: by level descending, then by score descending.
        private static readonly Member[] Roster =
        {
            new() { Name = "a", Level = 3, Score = 50 },
            new() { Name = "b", Level = 2, Score = 90 },
            new() { Name = "c", Level = 2, Score = 10 },
            new() { Name = "d", Level = 1, Score = 70 },
            new() { Name = "e", Level = 1, Score = 30 },
        };

        private ListSorter _sorter;

        [SetUp] public void SetUp() => _sorter = new ListSorter();
        [TearDown] public void TearDown() => _sorter.Dispose();

        private string Order(IReadOnlyList<Member> items = null)
        {
            var buffer = new List<Member>();
            var sorted = _sorter.Apply(items ?? Roster, buffer, out _);
            return string.Concat(sorted.Select(m => m.Name));
        }

        [Test]
        public void Ascending_and_descending_by_the_registered_value()
        {
            _sorter.Register<Member, long>("score", m => m.Score, null);
            _sorter.Set(new ListSort("score", SortDirection.Ascending));
            Assert.AreEqual("ceadb", Order());
            _sorter.Set(new ListSort("score", SortDirection.Descending));
            Assert.AreEqual("bdaec", Order());
        }

        [Test]
        public void Equal_values_keep_the_hosts_order_in_both_directions()
        {
            _sorter.Register<Member, int>("level", m => m.Level, null);
            _sorter.Set(new ListSort("level", SortDirection.Descending));
            Assert.AreEqual("abcde", Order(), "descending by level = the host's own order back");
            _sorter.Set(new ListSort("level", SortDirection.Ascending));
            Assert.AreEqual("debca", Order(), "ascending: levels reversed, the order inside a level is still the host's");
        }

        [Test]
        public void A_comparer_given_with_the_value_is_used()
        {
            var items = new[]
            {
                new Member { Name = "x", Level = 0 }, new Member { Name = "B", Level = 1 }, new Member { Name = "a", Level = 2 },
            };
            _sorter.Register<Member, string>("name", m => m.Name, StringComparer.OrdinalIgnoreCase);
            _sorter.Set(new ListSort("name", SortDirection.Ascending));
            Assert.AreEqual("aBx", Order(items));
        }

        [Test]
        public void Registering_the_same_cell_again_replaces_its_value()
        {
            _sorter.Register<Member, int>("k", m => m.Level, null);
            _sorter.Register<Member, long>("k", m => m.Score, null);
            _sorter.Set(new ListSort("k", SortDirection.Descending));
            Assert.AreEqual("bdaec", Order());
        }

        [Test]
        public void Unsorted_returns_the_pushed_list_itself()
        {
            var buffer = new List<Member>();
            Assert.AreSame(Roster, _sorter.Apply(Roster, buffer, out var missing));
            Assert.IsNull(missing);
        }

        [Test]
        public void A_column_without_a_value_keeps_the_hosts_order_and_says_which()
        {
            _sorter.Set(new ListSort("score", SortDirection.Ascending));
            var buffer = new List<Member>();
            Assert.AreSame(Roster, _sorter.Apply(Roster, buffer, out var missing));
            Assert.AreEqual("score", missing);
        }

        [Test]
        public void A_value_registered_for_another_item_type_throws_naming_both()
        {
            _sorter.Register<string, int>("score", s => s.Length, null);
            _sorter.Set(new ListSort("score", SortDirection.Ascending));
            var ex = Assert.Throws<InvalidOperationException>(() => _sorter.Apply(Roster, new List<Member>(), out _));
            StringAssert.Contains("String", ex.Message);
            StringAssert.Contains("Member", ex.Message);
        }

        [Test]
        public void A_value_registered_for_a_base_type_sorts_derived_items()
        {
            var items = new Member[] { new Officer { Name = "o", Score = 2 }, new Officer { Name = "p", Score = 1 } };
            _sorter.Register<Member, long>("score", m => m.Score, null);
            _sorter.Set(new ListSort("score", SortDirection.Ascending));
            var sorted = _sorter.Apply<Member>(items, new List<Member>(), out _);
            Assert.AreEqual("po", string.Concat(sorted.Select(m => m.Name)));
        }

        [Test]
        public void Toggle_sorts_a_new_column_its_first_way_and_flips_the_current_one()
        {
            Assert.IsTrue(_sorter.Toggle("score", SortDirection.Descending));
            Assert.AreEqual(new ListSort("score", SortDirection.Descending), _sorter.State);
            Assert.IsTrue(_sorter.Toggle("score", SortDirection.Descending));
            Assert.AreEqual(new ListSort("score", SortDirection.Ascending), _sorter.State);
            Assert.IsTrue(_sorter.Toggle("name", SortDirection.Ascending));
            Assert.AreEqual(new ListSort("name", SortDirection.Ascending), _sorter.State);
        }

        [Test]
        public void OnChanged_replays_the_current_sort_and_skips_equal_ones()
        {
            _sorter.Set(new ListSort("level", SortDirection.Descending));
            var seen = new List<ListSort>();
            using var sub = _sorter.OnChanged.Subscribe(seen.Add);
            Assert.IsFalse(_sorter.Set(new ListSort("level", SortDirection.Descending)));
            Assert.IsTrue(_sorter.Set(ListSort.None));
            Assert.AreEqual(2, seen.Count);
            Assert.AreEqual("level", seen[0].Cell);
            Assert.IsFalse(seen[1].IsSorted);
        }

        [Test]
        public void ListSort_without_a_cell_is_none_whatever_its_direction()
        {
            Assert.AreEqual(ListSort.None, new ListSort(null, SortDirection.Descending));
            Assert.AreEqual(ListSort.None, new ListSort("", SortDirection.Ascending));
            Assert.AreNotEqual(new ListSort("a", SortDirection.Ascending), new ListSort("a", SortDirection.Descending));
        }

        [Test]
        public void A_thousand_items_sort_stably()
        {
            var items = Enumerable.Range(0, 1000).Select(i => new Member { Name = i.ToString(), Level = i % 3 }).ToArray();
            _sorter.Register<Member, int>("level", m => m.Level, null);
            _sorter.Set(new ListSort("level", SortDirection.Ascending));
            var sorted = _sorter.Apply(items, new List<Member>(), out _);
            for (var i = 1; i < sorted.Count; i++)
            {
                var a = sorted[i - 1];
                var b = sorted[i];
                Assert.LessOrEqual(a.Level, b.Level);
                if (a.Level == b.Level) Assert.Less(int.Parse(a.Name), int.Parse(b.Name), "ties keep the pushed order");
            }
        }
    }
}
