using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PromptUGUI.Application;
using UnityEngine;

namespace PromptUGUI.Tests.Router
{
    /// <summary>
    /// Every navigation request settles with its own result (spec 2026-12-12-router-leave-confirm §8, RLC-D7): one
    /// replaced by a later request completes normally even when the later one fails, one that failed throws its own
    /// error even when a later one succeeds, and <see cref="UI.Router.TryOpen"/> reports how each one ended.
    /// </summary>
    public class RouterSettlementTests
    {
        private const string Head = "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>";
        private readonly Dictionary<string, string> _files = new();
        private readonly Dictionary<string, List<AwaitableCompletionSource<string>>> _gates = new();
        private readonly HashSet<string> _gated = new();

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            _files.Clear();
            _gates.Clear();
            _gated.Clear();
            UI.SourceResolver = src =>
            {
                if (!_gated.Contains(src)) return AwaitableHelpers.Completed(_files.TryGetValue(src, out var v) ? v : null);
                var acs = new AwaitableCompletionSource<string>();
                if (!_gates.TryGetValue(src, out var list)) _gates[src] = list = new List<AwaitableCompletionSource<string>>();
                list.Add(acs);
                return acs.Awaitable;
            };
            foreach (var name in new[] { "home", "shop", "battle" })
                _files[name] = Head + $"<Screen name='{name}'><Frame id='f'/></Screen></PromptUGUI>";
            UI.Router.Map("home", "home");
            UI.Router.Map("shop", "shop", parent: "home");
            UI.Router.Map("battle", "battle", parent: "home");
            UI.Router.Open("home").GetAwaiter().GetResult();
        }

        [TearDown]
        public void TearDown()
        {
            // A gate still shut would leave its fetch in flight for the next fixture.
            foreach (var src in _gates.Keys.ToList()) Release(src);
            UI.ResetForTests();
        }

        private void Release(string src)
        {
            if (!_gates.TryGetValue(src, out var list)) return;
            _gates.Remove(src);
            foreach (var acs in list) acs.SetResult(_files[src]);
        }

        private void Fail(string src, Exception error)
        {
            var list = _gates[src];
            _gates.Remove(src);
            foreach (var acs in list) acs.SetException(error);
        }

        private static List<string> Chain() => UI.Router.Chain.ToList();

        [Test]
        public void A_request_replaced_by_one_that_fails_completes_normally()
        {
            _gated.Add("shop");
            var running = UI.Router.Open("shop");
            var replaced = UI.Router.Open("battle");
            var failing = UI.Router.Open("nowhere");   // not mapped: replaces "battle", then throws
            Release("shop");

            Assert.DoesNotThrow(() => running.GetAwaiter().GetResult(), "it arrived");
            Assert.DoesNotThrow(() => replaced.GetAwaiter().GetResult(), "replaced: not the later request's error");
            Assert.Throws<RouteException>(() => failing.GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "home", "shop" }, Chain());
        }

        [Test]
        public void A_replaced_TryOpen_is_Superseded()
        {
            _gated.Add("shop");
            var running = UI.Router.TryOpen("shop");
            var replaced = UI.Router.TryOpen("battle");
            var failing = UI.Router.TryOpen("nowhere");
            Release("shop");

            Assert.AreEqual(RouteOutcome.Arrived, running.GetAwaiter().GetResult());
            Assert.AreEqual(RouteOutcome.Superseded, replaced.GetAwaiter().GetResult());
            Assert.Throws<RouteException>(() => failing.GetAwaiter().GetResult());
        }

        [Test]
        public void A_request_that_failed_throws_its_own_error_after_a_later_one_succeeded()
        {
            _gated.Add("shop");
            var failing = UI.Router.Open("shop");
            var later = UI.Router.Open("battle");
            var error = new InvalidOperationException("the document could not be fetched");
            Fail("shop", error);

            var thrown = Assert.Catch(() => failing.GetAwaiter().GetResult(), "its own load failed");
            Assert.AreSame(error, thrown);
            Assert.DoesNotThrow(() => later.GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "home", "battle" }, Chain());
        }

        [Test]
        public void TryOpen_and_TryNavigate_report_Arrived()
        {
            Assert.AreEqual(RouteOutcome.Arrived, UI.Router.TryOpen("shop").GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "home", "shop" }, Chain());
            Assert.AreEqual(RouteOutcome.Arrived, UI.Router.TryOpen("shop").GetAwaiter().GetResult(),
                "already there: the target is refreshed");
            Assert.AreEqual(RouteOutcome.Arrived, UI.Router.TryNavigate("battle?x=1").GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "home", "battle" }, Chain());
        }

        [Test]
        public void TryOpen_still_throws_what_Open_throws()
        {
            Assert.Throws<RouteException>(() => UI.Router.TryOpen("nowhere").GetAwaiter().GetResult());
            Func<string, bool> rejectAll = _ => false;
            UI.Router.AddGuard(rejectAll);
            Assert.Throws<NavigationRejectedException>(() => UI.Router.TryOpen("shop"));
        }

        [Test]
        public void Reset_during_a_load_supersedes_the_request([Values] bool tryOpen)
        {
            _gated.Add("shop");
            Awaitable plain = tryOpen ? null : UI.Router.Open("shop");
            Awaitable<RouteOutcome> typed = tryOpen ? UI.Router.TryOpen("shop") : null;

            UI.Router.Reset();
            Release("shop");

            if (tryOpen) Assert.AreEqual(RouteOutcome.Superseded, typed.GetAwaiter().GetResult());
            else Assert.DoesNotThrow(() => plain.GetAwaiter().GetResult());
            Assert.IsNull(UI.Get("shop"));
        }

        [Test]
        public void UnloadAll_during_a_load_cancels_the_request()
        {
            _gated.Add("shop");
            var typed = UI.Router.TryOpen("shop");

            UI.UnloadAll();
            Release("shop");

            Assert.Throws<OperationCanceledException>(() => typed.GetAwaiter().GetResult());
        }

        [Test]
        public void A_request_that_skips_the_confirmation_can_still_be_replaced_while_another_loads()
        {
            _gated.Add("shop");
            var running = UI.Router.TryOpen("shop");
            var forced = UI.Router.TryOpen("battle", confirmLeave: false);
            var later = UI.Router.TryOpen("home");   // latest wins, whoever it replaces (spec RLC-D9)
            Release("shop");

            Assert.AreEqual(RouteOutcome.Arrived, running.GetAwaiter().GetResult());
            Assert.AreEqual(RouteOutcome.Superseded, forced.GetAwaiter().GetResult());
            Assert.AreEqual(RouteOutcome.Arrived, later.GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "home" }, Chain());
        }

        [Test]
        public void Reset_keeps_the_outcome_of_a_request_that_already_arrived()
        {
            _gated.Add("shop");
            _gated.Add("battle");
            var arrived = UI.Router.TryOpen("shop");
            var loading = UI.Router.TryOpen("battle");
            Release("shop");   // "shop" lands; "battle" starts its load
            Assume.That(arrived.GetAwaiter().IsCompleted, Is.False,
                "precondition: a request settles once the router is idle");

            UI.Router.Reset();
            Release("battle");

            Assert.AreEqual(RouteOutcome.Arrived, arrived.GetAwaiter().GetResult());
            Assert.AreEqual(RouteOutcome.Superseded, loading.GetAwaiter().GetResult());
        }
    }
}
