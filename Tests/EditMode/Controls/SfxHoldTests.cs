using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using R3;
using static PromptUGUI.Tests.EditMode.Controls.HoldTestKit;
using static PromptUGUI.Tests.EditMode.Controls.SfxTestKit;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>The hold cues (spec 2026-12-13-btn-hold §10, HOLD-D16, D17).</summary>
    public class SfxHoldTests
    {
        private HoldTestKit _kit;
        private List<SfxCue> _cues;

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            _cues = Record();
            _kit = new HoldTestKit();
        }

        [TearDown] public void TearDown() => UI.ResetForTests();

        private string Keys => Describe(_cues);

        [Test]
        public void A_full_hold_cues_hold_then_hold_done_and_never_click()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5'>Go</Btn>");
            var b = s.Get<Btn>("b");
            var order = new List<string>();
            UI.Sfx.OnCue.Subscribe(c => order.Add("cue:" + c.Action));
            b.OnClick.Subscribe(_ => order.Add("click")).AddTo(s);

            var e = Down(b);
            _kit.Advance(0.6f);
            Release(b, e);

            Assert.AreEqual("[btn.hold→btn.hold, btn.hold-done→btn.hold-done]", Keys);
            CollectionAssert.AreEqual(new[] { "cue:hold", "cue:hold-done", "click" }, order,
                "the done cue comes before OnClick, like every control's cue before its own event");
            Assert.AreSame(b, _cues[0].Source);
            Assert.AreSame(s, _cues[0].Screen);
        }

        [Test]
        public void A_short_press_a_slide_off_and_a_void_each_cue_hold_cancel()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5'>Go</Btn>");
            var b = s.Get<Btn>("b");

            var e = Down(b);
            _kit.Advance(0.1f);
            Release(b, e);
            Assert.AreEqual("[btn.hold→btn.hold, btn.hold-cancel→btn.hold-cancel]", Keys, "short press");

            _cues.Clear();
            e = Down(b);
            _kit.Advance(0.1f);
            Exit(b, e);
            Assert.AreEqual("[btn.hold→btn.hold, btn.hold-cancel→btn.hold-cancel]", Keys, "slid off");
            Release(b, e);

            _cues.Clear();
            e = Down(b);
            _kit.Advance(0.1f);
            b.Interactable = false;   // code greys it out: not the user's act, still the end of the hold
            _kit.Advance(0.05f);
            Assert.AreEqual("[btn.hold→btn.hold, btn.hold-cancel→btn.hold-cancel]", Keys, "voided");
        }

        [Test]
        public void sfx_none_mutes_all_three_but_not_deny()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5' sfx='none'>Go</Btn><Btn id='d' hold='0.5' sfx='none' interactable='false'>No</Btn>");
            var b = s.Get<Btn>("b");
            var e = Down(b);
            _kit.Advance(0.6f);
            Release(b, e);
            e = Down(b);
            Release(b, e);
            Assert.IsEmpty(_cues);

            var d = s.Get<Btn>("d");
            e = Down(d);
            Release(d, e);
            Assert.AreEqual("[btn.deny→btn.deny]", Keys);
        }

        [Test]
        public void Keys_per_action_and_a_bare_key_that_covers_all_three()
        {
            var s = OpenScreen("<Btn id='a' hold='0.5' sfx='hold:charge hold-done:confirm'>A</Btn>" +
                               "<Btn id='b' hold='0.5' sfx='x'>B</Btn>");
            var a = s.Get<Btn>("a");
            var e = Down(a);
            _kit.Advance(0.6f);
            Release(a, e);
            e = Down(a);
            Release(a, e);
            Assert.AreEqual("[btn.hold→charge, btn.hold-done→confirm, btn.hold→charge, btn.hold-cancel→btn.hold-cancel]", Keys);

            _cues.Clear();
            var b = s.Get<Btn>("b");
            e = Down(b);
            _kit.Advance(0.6f);
            Release(b, e);
            e = Down(b);
            Release(b, e);
            Assert.AreEqual("[btn.hold→x, btn.hold-done→x, btn.hold→x, btn.hold-cancel→x]", Keys,
                "a bare key is the key of every action of the element, as everywhere");
        }

        [Test]
        public void Closing_the_Screen_mid_hold_still_cues_hold_cancel()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5'>Go</Btn>");
            Down(s.Get<Btn>("b"));
            _kit.Advance(0.1f);
            s.Close();   // EditMode: destroyed at once
            Assert.AreEqual("[btn.hold→btn.hold, btn.hold-cancel→btn.hold-cancel]", Keys,
                "a charge sound that started must be told to stop");
        }

        [Test]
        public void ResetForTests_mid_hold_is_silent()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5'>Go</Btn>");
            Down(s.Get<Btn>("b"));
            _kit.Advance(0.1f);
            UI.ResetForTests();
            Assert.AreEqual("[btn.hold→btn.hold]", Keys);
        }

        [Test]
        public void A_full_hold_opens_a_click_popover_as_the_user()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5' width='80' height='30'>Go</Btn>" +
                               "<Popover id='p' on='click@b'><Frame width='60' height='20'/></Popover>");
            var b = s.Get<Btn>("b");
            var e = Down(b);
            _kit.Advance(0.6f);
            Release(b, e);
            Assert.IsTrue(s.Get<Popover>("p").IsOpen);
            Assert.AreEqual(1, _cues.Count(c => c.Kind == "popover" && c.Action == "expand"),
                "a full hold is the user's click: " + Keys);
        }
    }
}
