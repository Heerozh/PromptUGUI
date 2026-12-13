using System;
using System.Collections.Generic;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using R3;
using Unity.Scripting.LifecycleManagement;
using static PromptUGUI.Tests.EditMode.Controls.HoldTestKit;
using static PromptUGUI.Tests.EditMode.Controls.SfxTestKit;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>The hold's XML triggers (spec 2026-12-13-btn-hold §9, HOLD-D11…D13).</summary>
    public class HoldTriggerTests
    {
        private HoldTestKit _kit;

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            _kit = new HoldTestKit();
        }

        [TearDown]
        public void TearDown() => UI.ResetForTests();

        /// <summary>Counts every fire, the one dispatched inside <c>UI.Open</c> included.</summary>
        [NoAutoStaticsCleanup]
        private sealed class CountingTrigger : Trigger
        {
            public static int Fired;
            protected override void OnTriggerFired() => Fired++;
        }

        // ───── the grammar ─────

        [TestCase("holding", "Holding")]
        [TestCase("hold-idle", "HoldIdle")]
        [TestCase("hold-done", "HoldDone")]
        [TestCase("hold-cancel", "HoldCancel")]
        [TestCase("hold-short", "HoldShort")]
        public void The_five_parse_bare_with_an_id_and_as_reverse_on(string value, string kindName)
        {
            var kind = (TriggerKind)Enum.Parse(typeof(TriggerKind), kindName);
            var bare = TriggerSpec.Parse(value);
            Assert.AreEqual(kind, bare.Kind);
            Assert.IsNull(bare.SourceId);

            var byId = TriggerSpec.Parse(value + "@go/btn");
            Assert.AreEqual(kind, byId.Kind);
            Assert.AreEqual("go/btn", byId.SourceId);

            Assert.AreEqual(kind, TriggerSpec.ParseReverseOn(value).Kind);
        }

        // ───── <Show> ─────

        [Test]
        public void Show_holding_and_hold_idle_follow_the_round()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5'>" +
                               "<Show id='on' on='holding'><Frame/></Show>" +
                               "<Show id='off' on='hold-idle'><Frame/></Show></Btn>");
            var b = s.Get<Btn>("b");
            var on = s.Get("on").GameObject;
            var off = s.Get("off").GameObject;
            Assert.IsFalse(on.activeSelf);
            Assert.IsTrue(off.activeSelf, "hold-idle is visible from the first frame");

            var e = Down(b);
            Assert.IsTrue(on.activeSelf);
            Assert.IsFalse(off.activeSelf);

            _kit.Advance(0.6f);
            Assert.IsFalse(on.activeSelf, "full: no longer charging");
            Assert.IsTrue(off.activeSelf);
            Release(b, e);

            e = Down(b);
            _kit.Advance(0.1f);
            Release(b, e);
            Assert.IsFalse(on.activeSelf, "a short press ends the round too");
            Assert.IsTrue(off.activeSelf);
        }

        [TestCase("hold-done")]
        [TestCase("hold-cancel")]
        [TestCase("hold-short")]
        public void Show_on_an_edge_is_an_error(string edge)
        {
            var ex = Assert.Catch<Exception>(() =>
                OpenScreen($"<Btn id='b' hold='0.5'><Show on='{edge}'><Frame/></Show></Btn>"));
            StringAssert.Contains(edge, ex.Message);
            StringAssert.Contains("holding", ex.Message, "and it names the states a <Show> can follow");
        }

        [Test]
        public void Any_Btn_is_a_source_and_code_may_turn_the_hold_on_later()
        {
            var s = OpenScreen("<Btn id='b'><Show id='on' on='holding'><Frame/></Show></Btn>");
            var b = s.Get<Btn>("b");
            var on = s.Get("on").GameObject;
            b.Hold = 0.5f;
            Down(b);
            Assert.IsTrue(on.activeSelf);
        }

        // ───── edges and their order ─────

        private static (Btn btn, List<string> log) OpenLogged(string btnAttrs = "hold='0.5'")
        {
            var s = OpenScreen($"<Btn id='b' {btnAttrs}>" +
                               "<Trigger id='holding' on='holding'/><Trigger id='idle' on='hold-idle'/>" +
                               "<Trigger id='done' on='hold-done'/><Trigger id='cancel' on='hold-cancel'/>" +
                               "<Trigger id='short' on='hold-short'/></Btn>");
            var b = s.Get<Btn>("b");
            var log = new List<string>();
            foreach (var id in new[] { "holding", "idle", "done", "cancel", "short" })
            {
                var name = id;
                s.Get<Trigger>(id).OnFire.Subscribe(_ => log.Add(name));
            }
            b.OnClick.Subscribe(_ => log.Add("click"));
            b.OnHold.Subscribe(p =>
            {
                if (p >= 1f) log.Add("OnHold(1)");
            });
            return (b, log);
        }

        [Test]
        public void A_full_hold_clicks_then_goes_idle_then_reports_done()
        {
            var (b, log) = OpenLogged();
            var e = Down(b);
            _kit.Advance(0.6f);
            Assert.AreEqual(new[] { "holding", "OnHold(1)", "click", "idle", "done" }, log);
            log.Clear();
            Release(b, e);
            Assert.IsEmpty(log, "the release after a full hold reports nothing more");
        }

        [Test]
        public void A_short_press_goes_idle_then_cancels_then_is_short()
        {
            var (b, log) = OpenLogged();
            var e = Down(b);
            _kit.Advance(0.1f);
            Release(b, e);
            Assert.AreEqual(new[] { "holding", "idle", "cancel", "short" }, log);
        }

        [Test]
        public void Sliding_off_cancels_without_short()
        {
            var (b, log) = OpenLogged();
            var e = Down(b);
            _kit.Advance(0.1f);
            Exit(b, e);
            Release(b, e);
            Assert.AreEqual(new[] { "holding", "idle", "cancel" }, log);
        }

        [Test]
        public void At_open_hold_idle_is_established_not_fired()
        {
            CountingTrigger.Fired = 0;
            UI.Registry.Register<CountingTrigger>("CountingTrigger", null);
            var s = OpenScreen("<Btn id='b' hold='0.5'><CountingTrigger on='hold-idle'/></Btn>");
            Assert.AreEqual(0, CountingTrigger.Fired, "no \"idle\" sound every time the Screen opens");

            var b = s.Get<Btn>("b");
            var e = Down(b);
            _kit.Advance(0.1f);
            Release(b, e);
            Assert.AreEqual(1, CountingTrigger.Fired);
        }

        [Test]
        public void An_id_names_a_button_outside_the_trigger()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5'>Go</Btn><Trigger id='t' on='hold-done@b'/>");
            var fired = 0;
            s.Get<Trigger>("t").OnFire.Subscribe(_ => fired++);
            var b = s.Get<Btn>("b");
            var e = Down(b);
            _kit.Advance(0.6f);
            Release(b, e);
            Assert.AreEqual(1, fired);
        }

        [Test]
        public void An_id_that_is_not_a_Btn_is_an_error()
        {
            var ex = Assert.Catch<Exception>(() =>
                OpenScreen("<Frame id='f' size='10x10'/><Trigger on='holding@f'/>"));
            StringAssert.Contains("<Btn>", ex.Message);
        }

        [Test]
        public void A_bare_hold_trigger_outside_any_Btn_is_an_error()
        {
            var ex = Assert.Catch<Exception>(() =>
                OpenScreen("<Frame size='10x10'><Show on='holding'><Frame/></Show></Frame>"));
            StringAssert.Contains("<Btn>", ex.Message);
        }
    }
}
