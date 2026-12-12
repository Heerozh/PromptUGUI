using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Application.Modals;
using UnityEngine;
using UnityEngine.TestTools;

namespace PromptUGUI.Tests.Router
{
    /// <summary>
    /// A routed page's leave confirmation (spec 2026-12-12-router-leave-confirm): every navigation that would take it off
    /// the chain waits for its answer; "stay" ends the navigation silently; navigations that keep it never ask.
    /// </summary>
    public class RouterLeaveConfirmTests
    {
        private const string Head = "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>";

        private const string BoxXml = Head + @"<Screen name='test/LeaveBox'>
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

        /// <summary>One page's confirmLeave: records each question and answers it at once, through a gate, or by hand.</summary>
        private sealed class Asker
        {
            public readonly List<(IScreen Screen, string To, CancellationToken Ct)> Calls = new();
            public bool Answer = true;
            public AwaitableCompletionSource<bool> Gate;
            public RouteLeaveConfirm Custom;

            public Awaitable<bool> Ask(IScreen screen, string to, CancellationToken ct)
            {
                Calls.Add((screen, to, ct));
                if (Custom != null) return Custom(screen, to, ct);
                if (Gate != null) return Gate.Awaitable;
                return AwaitableHelpers.Completed(Answer);
            }
        }

        private Asker _editor, _inspector, _settings;
        private int _changed;
        private RouteQuery _shopQuery;
        private AwaitableCompletionSource _promptBox;
        private CancellationToken _promptCt;

        private readonly Dictionary<string, string> _files = new();
        private readonly HashSet<string> _gated = new();
        private readonly Dictionary<string, AwaitableCompletionSource<string>> _gates = new();

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            MessageBox.XmlSrc = "test/LeaveBox";
            _files.Clear();
            _gated.Clear();
            _gates.Clear();
            _files["test/LeaveBox"] = BoxXml;
            foreach (var name in new[] { "home", "editor", "palette", "palette2", "inspector", "shop", "settings" })
                _files[name] = Head + $"<Screen name='{name}'><Frame id='f'/></Screen></PromptUGUI>";
            UI.SourceResolver = src =>
            {
                if (!_gated.Contains(src)) return AwaitableHelpers.Completed(_files.TryGetValue(src, out var v) ? v : null);
                var gate = _gates[src] = new AwaitableCompletionSource<string>();
                return gate.Awaitable;
            };

            _editor = new Asker();
            _inspector = new Asker();
            _settings = new Asker();
            _changed = 0;
            _shopQuery = null;
            _promptBox = null;
            _promptCt = default;

            UI.Router.Map("home", "home");
            UI.Router.Map("editor", "editor", parent: "home", confirmLeave: _editor.Ask);
            UI.Router.Map("palette", "palette", parent: "editor");
            UI.Router.Map("palette2", "palette2", parent: "editor");
            UI.Router.Map("inspector", "inspector", parent: "editor", confirmLeave: _inspector.Ask);
            UI.Router.Map("shop", "shop", parent: "home", onEnter: (s, q) => _shopQuery = q);
            UI.Router.Map("settings", "settings", present: RoutePresent.Modal, parent: "home",
                confirmLeave: _settings.Ask);
            UI.Router.MapPrompt("rename", parent: "editor", run: async (q, ct) =>
            {
                var box = _promptBox = new AwaitableCompletionSource();
                _promptCt = ct;
                using (ct.Register(() => box.TrySetResult())) await box.Awaitable;
            });
            UI.Router.Changed += () => _changed++;
        }

        [TearDown]
        public void TearDown()
        {
            _editor.Gate?.TrySetResult(false);
            _inspector.Gate?.TrySetResult(false);
            _settings.Gate?.TrySetResult(false);
            // A load still gated would stay in flight for the next fixture.
            foreach (var src in _gates.Keys.ToList()) Release(src);
            UI.ResetForTests();
            MessageBox.XmlSrc = "PromptUGUI/Modals/MessageBox.ui";
        }

        private void Release(string src)
        {
            if (!_gates.Remove(src, out var gate)) return;
            gate.TrySetResult(_files[src]);
        }

        private void FailLoad(string src, Exception error)
        {
            _gates.Remove(src, out var gate);
            gate.SetException(error);
        }

        private static List<string> Chain() => UI.Router.Chain.ToList();

        // Navigates where nothing is asked, then forgets what the setup did.
        private void Go(string name)
        {
            UI.Router.Open(name).GetAwaiter().GetResult();
            _editor.Calls.Clear();
            _inspector.Calls.Clear();
            _settings.Calls.Clear();
            _changed = 0;
        }

        private static RouteQuery Query(string key, string value) =>
            new RouteQuery(new Dictionary<string, string> { [key] = value });

        // ───── answering ─────

        [Test]
        public void An_answer_given_at_once_keeps_the_navigation_synchronous([Values] bool leave)
        {
            Go("editor");
            _editor.Answer = leave;

            var nav = UI.Router.Open("shop");

            Assert.IsTrue(nav.GetAwaiter().IsCompleted, "no new yield point when the page answers at once");
            Assert.AreEqual(1, _editor.Calls.Count);
            CollectionAssert.AreEqual(leave ? new[] { "home", "shop" } : new[] { "home", "editor" }, Chain());
        }

        [Test]
        public void Leave_goes_on_with_the_original_query()
        {
            Go("editor");
            var editor = UI.Get("editor");
            _editor.Gate = new AwaitableCompletionSource<bool>();

            var nav = UI.Router.TryOpen("shop", Query("id", "7"));

            Assert.AreEqual(1, _editor.Calls.Count);
            Assert.AreSame(editor, _editor.Calls[0].Screen, "the page's live instance");
            Assert.AreEqual("shop", _editor.Calls[0].To);
            Assert.IsFalse(nav.GetAwaiter().IsCompleted, "it waits for the answer");
            CollectionAssert.AreEqual(new[] { "home", "editor" }, Chain(), "nothing moves while it asks");
            Assert.AreEqual(0, _changed);

            _editor.Gate.SetResult(true);

            Assert.AreEqual(RouteOutcome.Arrived, nav.GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "home", "shop" }, Chain());
            Assert.AreEqual("7", _shopQuery?["id"]);
            Assert.AreEqual(1, _changed);
        }

        [Test]
        public void Stay_changes_nothing_and_ends_silently([Values] bool tryOpen)
        {
            Go("editor");
            var editor = UI.Get("editor");
            _ = MessageBox.Open("a dialog the player had open", MsgBtn.OK);
            Assume.That(UI.Modal.IsAnyOpen, "precondition: a dialog is open");
            _editor.Gate = new AwaitableCompletionSource<bool>();

            Awaitable plain = tryOpen ? null : UI.Router.Open("shop");
            Awaitable<RouteOutcome> typed = tryOpen ? UI.Router.TryOpen("shop") : null;
            _editor.Gate.SetResult(false);

            if (tryOpen) Assert.AreEqual(RouteOutcome.Declined, typed.GetAwaiter().GetResult());
            else Assert.DoesNotThrow(() => plain.GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "home", "editor" }, Chain());
            Assert.AreSame(editor, UI.Get("editor"), "the same page, untouched");
            Assert.IsNull(UI.Get("shop"));
            Assert.IsTrue(UI.Modal.IsAnyOpen, "the dialog that was open is still open");
            Assert.AreEqual(0, _changed);
        }

        [Test]
        public void Stay_leaves_a_running_prompt_running()
        {
            Go("editor");
            Go("rename");
            Assume.That(Chain(), Is.EqualTo(new[] { "home", "editor", "rename" }));
            _editor.Gate = new AwaitableCompletionSource<bool>();

            var nav = UI.Router.Open("shop");
            _editor.Gate.SetResult(false);
            nav.GetAwaiter().GetResult();

            CollectionAssert.AreEqual(new[] { "home", "editor", "rename" }, Chain());
            Assert.IsFalse(_promptCt.IsCancellationRequested, "the prompt was not navigated away from");
        }

        // ───── what asks ─────

        [Test]
        public void Navigations_that_take_the_page_off_ask_it([Values("back", "sibling", "ancestor", "url")] string how)
        {
            Go("editor");
            _editor.Gate = new AwaitableCompletionSource<bool>();

            var nav = how switch
            {
                "back" => UI.Router.Back(),
                "sibling" => UI.Router.Open("shop"),
                "ancestor" => UI.Router.Open("home"),
                _ => UI.Router.Navigate("shop?from=link"),
            };

            Assert.AreEqual(1, _editor.Calls.Count, "asked");
            Assert.IsFalse(nav.GetAwaiter().IsCompleted);
            _editor.Gate.SetResult(false);
            Assert.IsTrue(nav.GetAwaiter().IsCompleted);
            CollectionAssert.AreEqual(new[] { "home", "editor" }, Chain());
        }

        [Test]
        public void From_a_child_page_the_page_below_is_asked()
        {
            Go("palette");
            Assume.That(Chain(), Is.EqualTo(new[] { "home", "editor", "palette" }));
            _editor.Gate = new AwaitableCompletionSource<bool>();

            var nav = UI.Router.Open("shop");

            Assert.AreEqual(1, _editor.Calls.Count);
            Assert.AreEqual("shop", _editor.Calls[0].To);
            _editor.Gate.SetResult(true);
            nav.GetAwaiter().GetResult();
            CollectionAssert.AreEqual(new[] { "home", "shop" }, Chain());
        }

        [Test]
        public void Escape_on_a_routed_modal_asks_it()
        {
            Go("settings");
            _settings.Gate = new AwaitableCompletionSource<bool>();

            Assert.IsTrue(EscapeChain.Dispatch(EscapeKey.Escape, EscapeChain.NextTestPress()), "the press is spent");

            Assert.AreEqual(1, _settings.Calls.Count);
            Assert.AreEqual("home", _settings.Calls[0].To);
            _settings.Gate.SetResult(false);
            CollectionAssert.AreEqual(new[] { "home", "settings" }, Chain());
        }

        [Test]
        public void Navigations_that_keep_the_page_do_not_ask(
            [Values("child", "between children", "same chain", "back to it", "reset")] string how)
        {
            Go(how == "between children" || how == "back to it" ? "palette" : "editor");
            _editor.Answer = false;   // it would refuse

            string[] expected;
            switch (how)
            {
                case "child":
                    UI.Router.Open("palette").GetAwaiter().GetResult();
                    expected = new[] { "home", "editor", "palette" };
                    break;
                case "between children":
                    UI.Router.Open("palette2").GetAwaiter().GetResult();
                    expected = new[] { "home", "editor", "palette2" };
                    break;
                case "same chain":
                    UI.Router.Open("editor", Query("id", "8")).GetAwaiter().GetResult();
                    expected = new[] { "home", "editor" };
                    break;
                case "back to it":
                    UI.Router.Back().GetAwaiter().GetResult();
                    expected = new[] { "home", "editor" };
                    break;
                default:
                    UI.Router.Reset().GetAwaiter().GetResult();
                    expected = new string[0];
                    break;
            }

            Assert.AreEqual(0, _editor.Calls.Count, "not asked");
            CollectionAssert.AreEqual(expected, Chain());
        }

        [Test]
        public void An_unmapped_target_throws_before_asking()
        {
            Go("editor");
            _editor.Answer = false;

            Assert.Throws<RouteException>(() => UI.Router.Open("nowhere").GetAwaiter().GetResult());

            Assert.AreEqual(0, _editor.Calls.Count, "no question for a navigation that cannot happen");
        }

        [Test]
        public void Pages_are_asked_top_down_and_the_first_stay_ends_it()
        {
            Go("inspector");
            Assume.That(Chain(), Is.EqualTo(new[] { "home", "editor", "inspector" }));
            var order = new List<string>();
            _editor.Custom = (s, to, ct) => { order.Add("editor"); return AwaitableHelpers.Completed(true); };
            _inspector.Custom = (s, to, ct) => { order.Add("inspector"); return AwaitableHelpers.Completed(false); };

            UI.Router.Open("shop").GetAwaiter().GetResult();

            CollectionAssert.AreEqual(new[] { "inspector" }, order, "the one on top first; its stay ends it");
            CollectionAssert.AreEqual(new[] { "home", "editor", "inspector" }, Chain());

            order.Clear();
            _inspector.Custom = (s, to, ct) => { order.Add("inspector"); return AwaitableHelpers.Completed(true); };
            UI.Router.Open("shop").GetAwaiter().GetResult();

            CollectionAssert.AreEqual(new[] { "inspector", "editor" }, order, "both agree before it goes");
            CollectionAssert.AreEqual(new[] { "home", "shop" }, Chain());
        }

        // ───── when the confirmation goes wrong ─────

        private static async Awaitable<bool> ThrowAfter(AwaitableCompletionSource<bool> gate, Exception error)
        {
            await gate.Awaitable;
            throw error;
        }

        [Test]
        public void A_confirmation_that_throws_stops_the_navigation_and_is_logged([Values] bool afterAwait)
        {
            Go("editor");
            var boom = new InvalidOperationException("the confirmation blew up");
            var gate = new AwaitableCompletionSource<bool>();
            _editor.Custom = afterAwait
                ? (s, to, ct) => ThrowAfter(gate, boom)
                : (s, to, ct) => throw boom;
            LogAssert.Expect(LogType.Error, new Regex("editor.*confirmLeave"));

            var nav = UI.Router.Open("shop");
            gate.SetResult(true);

            Assert.AreSame(boom, Assert.Catch(() => nav.GetAwaiter().GetResult()));
            CollectionAssert.AreEqual(new[] { "home", "editor" }, Chain());
        }

        [Test]
        public void A_dialog_closed_from_elsewhere_counts_as_stay()
        {
            Go("editor");
            _editor.Gate = new AwaitableCompletionSource<bool>();

            var nav = UI.Router.TryOpen("shop");
            _editor.Gate.SetException(new OperationCanceledException("Modal cancelled (CloseAll)"));

            Assert.AreEqual(RouteOutcome.Declined, nav.GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "home", "editor" }, Chain());
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void A_confirmation_that_returns_null_is_an_error()
        {
            Go("editor");
            _editor.Custom = (s, to, ct) => null;
            LogAssert.Expect(LogType.Error, new Regex("editor.*confirmLeave"));

            Assert.Throws<InvalidOperationException>(() => UI.Router.Open("shop").GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "home", "editor" }, Chain());
        }

        // ───── after the answer ─────

        [Test]
        public void A_prompt_that_ended_while_the_page_was_asked_is_already_gone()
        {
            Go("editor");
            Go("rename");
            _editor.Gate = new AwaitableCompletionSource<bool>();

            var nav = UI.Router.Open("shop");
            _promptBox.SetResult();   // the prompt's run ends meanwhile: it pops itself
            Assume.That(Chain(), Is.EqualTo(new[] { "home", "editor" }));
            _editor.Gate.SetResult(true);
            nav.GetAwaiter().GetResult();

            CollectionAssert.AreEqual(new[] { "home", "shop" }, Chain());
        }

        [Test]
        public void The_route_table_is_read_again_after_the_answer()
        {
            Go("editor");
            _editor.Gate = new AwaitableCompletionSource<bool>();

            var nav = UI.Router.Open("shop");
            UI.Router.Clear();   // re-registered while the player was deciding
            _editor.Gate.SetResult(true);

            Assert.Throws<RouteException>(() => nav.GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "home", "editor" }, Chain(), "nothing was taken down");
        }

        // ───── while it asks (spec §6) ─────

        private static bool Press() => EscapeChain.Dispatch(EscapeKey.Escape, EscapeChain.NextTestPress());

        [Test]
        public void Navigations_while_it_asks_are_dropped()
        {
            Go("editor");
            _editor.Gate = new AwaitableCompletionSource<bool>();
            var asked = UI.Router.TryOpen("shop");

            var open = UI.Router.TryOpen("palette");
            var url = UI.Router.TryNavigate("settings");
            var back = UI.Router.Back();

            Assert.AreEqual(RouteOutcome.Dropped, open.GetAwaiter().GetResult(), "settled at once");
            Assert.AreEqual(RouteOutcome.Dropped, url.GetAwaiter().GetResult());
            Assert.IsTrue(back.GetAwaiter().IsCompleted);
            Assert.AreEqual(1, _editor.Calls.Count, "one question");

            _editor.Gate.SetResult(true);

            Assert.AreEqual(RouteOutcome.Arrived, asked.GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "home", "shop" }, Chain(), "the answer was about this navigation");
        }

        [Test]
        public void Stay_does_not_ask_again_for_what_came_meanwhile()
        {
            Go("editor");
            _editor.Gate = new AwaitableCompletionSource<bool>();
            var asked = UI.Router.Open("shop");

            UI.Router.Back();   // a back key pressed on the dialog: the dialog does not take B
            _editor.Gate.SetResult(false);
            asked.GetAwaiter().GetResult();

            Assert.AreEqual(1, _editor.Calls.Count, "asked once");
            CollectionAssert.AreEqual(new[] { "home", "editor" }, Chain());
        }

        [Test]
        public void Escape_while_it_asks_is_spent_and_does_nothing()
        {
            Go("settings");
            _settings.Gate = new AwaitableCompletionSource<bool>();
            Assume.That(Press(), Is.True, "precondition: the first press asks");

            Assert.IsTrue(Press(), "spent");

            Assert.AreEqual(1, _settings.Calls.Count);
            _settings.Gate.SetResult(true);
            CollectionAssert.AreEqual(new[] { "home" }, Chain());
        }

        [Test]
        public void A_navigation_that_skips_the_confirmation_asks_nobody(
            [Values("open", "url", "back", "try open", "try url")] string how)
        {
            Go("editor");
            _editor.Answer = false;   // it would refuse

            switch (how)
            {
                case "open": UI.Router.Open("shop", confirmLeave: false).GetAwaiter().GetResult(); break;
                case "url": UI.Router.Navigate("shop", confirmLeave: false).GetAwaiter().GetResult(); break;
                case "back": UI.Router.Back(confirmLeave: false).GetAwaiter().GetResult(); break;
                case "try open":
                    Assert.AreEqual(RouteOutcome.Arrived,
                        UI.Router.TryOpen("shop", confirmLeave: false).GetAwaiter().GetResult());
                    break;
                default:
                    Assert.AreEqual(RouteOutcome.Arrived,
                        UI.Router.TryNavigate("shop", confirmLeave: false).GetAwaiter().GetResult());
                    break;
            }

            Assert.AreEqual(0, _editor.Calls.Count);
            CollectionAssert.AreEqual(how == "back" ? new[] { "home" } : new[] { "home", "shop" }, Chain());
        }

        [Test]
        public void Skipping_the_confirmation_voids_the_question_in_progress()
        {
            Go("editor");
            _editor.Gate = new AwaitableCompletionSource<bool>();
            var asked = UI.Router.TryOpen("shop");
            var token = _editor.Calls[0].Ct;

            var forced = UI.Router.TryOpen("settings", confirmLeave: false);

            Assert.IsTrue(token.IsCancellationRequested, "the page's question is voided");
            Assert.AreEqual(RouteOutcome.Superseded, asked.GetAwaiter().GetResult());
            Assert.AreEqual(RouteOutcome.Arrived, forced.GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "home", "settings" }, Chain());

            _editor.Gate.SetResult(false);   // the answer comes too late
            CollectionAssert.AreEqual(new[] { "home", "settings" }, Chain(), "and changes nothing");
        }

        [Test]
        public void A_dialog_left_by_a_voided_question_is_closed_by_the_navigation()
        {
            Go("editor");
            // Does not pass the token on: the dialog outlives the question.
            _editor.Custom = async (s, to, ct) =>
                await MessageBox.Open("Discard your changes?", MsgBtn.Yes | MsgBtn.No) == MsgBtn.Yes;
            var asked = UI.Router.TryOpen("shop");
            Assume.That(UI.Modal.IsAnyOpen, "precondition: its dialog is up");

            UI.Router.Open("shop", confirmLeave: false).GetAwaiter().GetResult();

            Assert.IsFalse(UI.Modal.IsAnyOpen, "the navigation closes what is in the way (router spec §3.3)");
            Assert.AreEqual(RouteOutcome.Superseded, asked.GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "home", "shop" }, Chain());
        }

        [Test]
        public void Reset_while_it_asks_voids_the_question()
        {
            Go("editor");
            _editor.Custom = async (s, to, ct) =>
                await MessageBox.Open("Discard your changes?", MsgBtn.Yes | MsgBtn.No, ct: ct) == MsgBtn.Yes;
            var asked = UI.Router.TryOpen("shop");
            Assume.That(UI.Modal.IsAnyOpen, "precondition: its dialog is up");

            UI.Router.Reset();

            Assert.AreEqual(RouteOutcome.Superseded, asked.GetAwaiter().GetResult());
            Assert.IsTrue(_editor.Calls[0].Ct.IsCancellationRequested);
            Assert.IsFalse(UI.Modal.IsAnyOpen, "the dialog was given the token");
            Assert.AreEqual(RouteOutcome.Arrived, UI.Router.TryOpen("shop").GetAwaiter().GetResult(),
                "nothing is being asked any more: navigations go through");
        }

        [Test]
        public void UnloadAll_while_it_asks_cancels_the_request()
        {
            Go("editor");
            _editor.Gate = new AwaitableCompletionSource<bool>();
            var asked = UI.Router.TryOpen("shop");

            UI.UnloadAll();

            Assert.Throws<OperationCanceledException>(() => asked.GetAwaiter().GetResult());
            Assert.IsTrue(_editor.Calls[0].Ct.IsCancellationRequested);
        }

        [Test]
        public void Navigating_from_the_confirmation_returns_at_once()
        {
            Go("editor");
            RouteOutcome inner = default;
            var innerDone = false;
            _editor.Custom = async (s, to, ct) =>
            {
                inner = await UI.Router.TryOpen("palette");
                innerDone = true;
                return true;
            };

            var asked = UI.Router.TryOpen("shop");

            Assert.IsTrue(innerDone, "no deadlock: it was dropped at once");
            Assert.AreEqual(RouteOutcome.Dropped, inner);
            Assert.AreEqual(RouteOutcome.Arrived, asked.GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "home", "shop" }, Chain());
        }

        [Test]
        public void A_navigation_from_the_confirmation_that_skips_it_voids_its_own_question()
        {
            Go("editor");
            _editor.Custom = async (s, to, ct) =>
            {
                await UI.Router.TryOpen("settings", confirmLeave: false);
                return false;   // too late: the question is gone
            };

            var asked = UI.Router.TryOpen("shop");

            Assert.AreEqual(RouteOutcome.Superseded, asked.GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "home", "settings" }, Chain());
        }

        // ───── after "leave": the target first (spec §5 step 5, RLC-D6) ─────

        [Test]
        public void After_leave_a_target_that_fails_to_load_takes_nothing_down()
        {
            Go("editor");
            var editor = UI.Get("editor");
            _gated.Add("shop");
            _editor.Gate = new AwaitableCompletionSource<bool>();

            var nav = UI.Router.Open("shop");
            _editor.Gate.SetResult(true);

            Assume.That(nav.GetAwaiter().IsCompleted, Is.False, "precondition: the target is loading");
            CollectionAssert.AreEqual(new[] { "home", "editor" }, Chain(), "the page stays until the target is in hand");
            Assert.AreSame(editor, UI.Get("editor"));

            var error = new InvalidOperationException("the document could not be fetched");
            FailLoad("shop", error);

            Assert.AreSame(error, Assert.Catch(() => nav.GetAwaiter().GetResult()));
            CollectionAssert.AreEqual(new[] { "home", "editor" }, Chain(), "nothing was taken down");
            Assert.AreSame(editor, UI.Get("editor"), "the player is where they were, work and all");
        }

        [Test]
        public void After_leave_the_target_loads_then_the_page_goes()
        {
            Go("editor");
            _gated.Add("shop");

            var nav = UI.Router.TryOpen("shop");   // the page agrees at once
            Assume.That(nav.GetAwaiter().IsCompleted, Is.False, "precondition: the target is loading");
            Release("shop");

            Assert.AreEqual(RouteOutcome.Arrived, nav.GetAwaiter().GetResult());
            CollectionAssert.AreEqual(new[] { "home", "shop" }, Chain());
            Assert.IsNull(UI.Get("editor"));
        }

        [Test]
        public void Reset_while_the_target_loads_after_leave_opens_nothing()
        {
            Go("editor");
            _gated.Add("shop");

            var nav = UI.Router.TryOpen("shop");
            UI.Router.Reset();
            Release("shop");

            Assert.AreEqual(RouteOutcome.Superseded, nav.GetAwaiter().GetResult());
            Assert.IsNull(UI.Get("shop"));
            CollectionAssert.IsEmpty(Chain());
        }

        [Test]
        public void A_navigation_that_asked_nobody_keeps_its_order()
        {
            Go("palette");
            _gated.Add("palette2");

            var nav = UI.Router.Open("palette2");

            CollectionAssert.AreEqual(new[] { "home", "editor" }, Chain(),
                "nobody was asked: the old page still goes before the load");
            Release("palette2");
            nav.GetAwaiter().GetResult();
            CollectionAssert.AreEqual(new[] { "home", "editor", "palette2" }, Chain());
        }
    }
}
