using System.Text.RegularExpressions;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using static PromptUGUI.Tests.EditMode.Controls.HoldTestKit;
using static PromptUGUI.Tests.EditMode.Controls.SfxTestKit;
using UnityImage = UnityEngine.UI.Image;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary><c>holdShake</c> (spec 2026-12-13-btn-hold §8.3, HOLD-D19).</summary>
    public class BtnHoldShakeTests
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

        private static RectTransform Holder(Btn b) => (RectTransform)b.GameObject.transform.Find("_offsetHolder");

        private static HoldShakeEffect EffectOn(Component c) => c.GetComponent<HoldShakeEffect>();

        /// <summary>The shake the formula gives for the button's round as it stands (the pinned clock's float sums drift).</summary>
        private static Vector2 Expected(Btn b, float amplitude) =>
            HoldShakeEffect.OffsetAt(amplitude, b.HoldProgress, b.HoldDriver.Elapsed);

        private static void Near(Vector2 expected, Vector2 actual, string message = null)
        {
            Assert.AreEqual(expected.x, actual.x, 1e-4f, message);
            Assert.AreEqual(expected.y, actual.y, 1e-4f, message);
        }

        // ───── the offset ─────

        [Test]
        public void The_offset_grows_with_the_square_of_the_progress_and_is_zero_at_rest()
        {
            Assert.AreEqual(Vector2.zero, HoldShakeEffect.OffsetAt(3f, 0f, 0.37f));
            Assert.AreEqual(Vector2.zero, HoldShakeEffect.OffsetAt(0f, 0.8f, 0.37f));
            for (var t = 0f; t < 1f; t += 0.013f)
            {
                var s = HoldShakeEffect.OffsetAt(3f, 0.5f, t);
                Assert.LessOrEqual(Mathf.Abs(s.x), 3f * 0.25f + 1e-5f);
                Assert.LessOrEqual(Mathf.Abs(s.y), 3f * 0.25f + 1e-5f);
            }
            Assert.AreEqual(HoldShakeEffect.OffsetAt(2f, 0.6f, 0.21f), HoldShakeEffect.OffsetAt(2f, 0.6f, 0.21f),
                "a function of its inputs: reproducible");
        }

        // ───── on a button ─────

        [Test]
        public void Charging_moves_the_content_and_the_background_mesh_but_never_the_button()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5' holdShake='3' size='200x40'>Go</Btn>");
            var b = s.Get<Btn>("b");
            var holder = Holder(b);
            Assert.IsNotNull(holder, "a holdShake button has a content holder from the start");
            var bg = b.GameObject.GetComponent<UnityImage>();
            var rest = b.RectTransform.anchoredPosition;
            var rect = b.RectTransform.rect;

            var e = Down(b);
            _kit.Advance(0.25f);   // p = 0.5, 0.25 s in
            var expected = Expected(b, 3f);
            Assume.That(expected.magnitude, Is.GreaterThan(1e-3f), "guard: a moment the formula is not at zero");
            Assert.AreEqual(expected.x, holder.anchoredPosition.x, 1e-4f);
            Assert.AreEqual(expected.y, holder.anchoredPosition.y, 1e-4f);
            Near(expected, EffectOn(bg).Offset, "the background moves with the content");
            Assert.AreEqual(rest, b.RectTransform.anchoredPosition, "the button itself — and its hit area — never moves");
            Assert.AreEqual(rect, b.RectTransform.rect);

            _kit.Advance(0.3f);   // full
            Assert.AreEqual(Vector2.zero, holder.anchoredPosition, "still once it fired");
            Assert.AreEqual(Vector2.zero, EffectOn(bg).Offset);
            Release(b, e);
        }

        [Test]
        public void It_adds_to_pressedOffset_and_a_cancel_puts_everything_back()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5' holdShake='3' pressedOffset='0,-2' size='200x40'>Go</Btn>");
            var b = s.Get<Btn>("b");
            var holder = Holder(b);
            var e = Down(b);
            _kit.Advance(0.25f);
            var expected = new Vector2(0f, -2f) + Expected(b, 3f);
            Assert.AreEqual(expected.x, holder.anchoredPosition.x, 1e-4f);
            Assert.AreEqual(expected.y, holder.anchoredPosition.y, 1e-4f);

            Exit(b, e);
            Assert.AreEqual(new Vector2(0f, -2f), holder.anchoredPosition, "the press offset alone while still down");
            Release(b, e);
            Assert.AreEqual(Vector2.zero, holder.anchoredPosition);
        }

        [Test]
        public void A_procedural_button_shakes_its_surface_and_its_fill()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5' holdShake='2' radius='8' size='200x40'>Go</Btn>");
            var b = s.Get<Btn>("b");
            var e = Down(b);
            _kit.Advance(0.25f);
            var expected = Expected(b, 2f);
            var t = b.GameObject.transform;
            var surface = t.Find(ProceduralSurface.NodeName);
            var fill = t.Find(HoldFillLayer.NodeName);
            Near(expected, EffectOn(surface).Offset);
            Near(expected, EffectOn(fill).Offset, "the fill stencil");
            Near(expected, EffectOn(fill.GetComponentInChildren<ProceduralPanel>(true)).Offset, "and the fill itself");
            Release(b, e);
        }

        [Test]
        public void The_shake_runs_after_flip_and_gradient()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5' holdShake='2' size='200x40'>Go</Btn>");
            var bg = s.Get<Btn>("b").GameObject.GetComponent<UnityImage>();
            var effects = bg.GetComponents<BaseMeshEffect>();
            var flip = System.Array.FindIndex(effects, x => x is RotateFlipEffect);
            var tint = System.Array.FindIndex(effects, x => x is GradientTint);
            var shake = System.Array.FindIndex(effects, x => x is HoldShakeEffect);
            Assert.That(flip, Is.GreaterThanOrEqualTo(0).And.LessThan(shake), "slots reserved before the shake (TILT-D14)");
            Assert.That(tint, Is.GreaterThanOrEqualTo(0).And.LessThan(shake));
        }

        [Test]
        public void Pixel_mode_moves_by_whole_pixels()
        {
            var s = Open("<Screen name='S' scale-mode='pixel' reference='640x360'><Btn id='b' hold='0.5' holdShake='3' size='200x40'>Go</Btn></Screen>");
            var b = s.Get<Btn>("b");
            var e = Down(b);
            for (var i = 0; i < 8; i++)
            {
                _kit.Advance(0.05f);
                var p = Holder(b).anchoredPosition;
                Assert.AreEqual(Mathf.Round(p.x), p.x);
                Assert.AreEqual(Mathf.Round(p.y), p.y);
            }
            Release(b, e);
        }

        [Test]
        public void Without_holdShake_nothing_is_added()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5' size='200x40'>Go</Btn>");
            var b = s.Get<Btn>("b");
            Assert.IsNull(Holder(b));
            Assert.IsNull(EffectOn(b.GameObject.GetComponent<UnityImage>()));
        }

        [Test]
        public void A_bad_holdShake_warns_and_keeps_the_last_value()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5' holdShake='3' size='200x40'>Go</Btn>");
            var b = s.Get<Btn>("b");
            LogAssert.Expect(LogType.Warning, new Regex(@"PUI-HOLD-VALUE.*holdShake"));
            b.HoldShake = "-1";
            var e = Down(b);
            _kit.Advance(0.25f);
            Assert.AreEqual(Expected(b, 3f).x, Holder(b).anchoredPosition.x, 1e-4f);
            Release(b, e);
        }

        // ───── the mesh ─────

        [Test]
        public void The_effect_moves_every_vertex_in_the_graphic_s_own_space()
        {
            var root = new GameObject("root", typeof(RectTransform));
            try
            {
                var child = new GameObject("child", typeof(RectTransform));
                child.transform.SetParent(root.transform, false);
                child.transform.localScale = new Vector3(2f, 2f, 1f);
                child.AddComponent<UnityImage>();
                var effect = child.AddComponent<HoldShakeEffect>();
                effect.SetOffset((RectTransform)root.transform, new Vector2(4f, -2f));

                using var vh = new VertexHelper();
                vh.AddVert(new Vector3(0f, 0f), Color.white, Vector4.zero);
                vh.AddVert(new Vector3(10f, 5f), Color.white, Vector4.zero);
                effect.ModifyMesh(vh);
                var v = new UIVertex();
                vh.PopulateUIVertex(ref v, 0);
                Assert.AreEqual(new Vector3(2f, -1f), v.position, "4,-2 in the button's space is 2,-1 under a 2x scale");
                vh.PopulateUIVertex(ref v, 1);
                Assert.AreEqual(new Vector3(12f, 4f), v.position);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }
    }
}
