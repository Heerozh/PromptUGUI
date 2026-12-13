using System.Text.RegularExpressions;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using PromptUGUI.Parser;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using static PromptUGUI.Tests.EditMode.Controls.HoldTestKit;
using static PromptUGUI.Tests.EditMode.Controls.SfxTestKit;
using UnityImage = UnityEngine.UI.Image;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>The default hold fill and <c>holdFill</c> (spec 2026-12-13-btn-hold §8.1, §8.2, HOLD-D18).</summary>
    public class BtnHoldFillTests
    {
        private HoldTestKit _kit;

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            _kit = new HoldTestKit();
        }

        [TearDown]
        public void TearDown()
        {
            StateTintReactor.TestForceInstant = false;
            UI.ResetForTests();
        }

        private static Transform FillNode(Btn b) => b.GameObject.transform.Find(HoldFillLayer.NodeName);

        private static ProceduralPanel FillPanel(Btn b) => FillNode(b).GetComponentInChildren<ProceduralPanel>(true);

        private static Mask FillMask(Btn b) => FillNode(b).GetComponent<Mask>();

        private static UIVertex FirstVertex(ProceduralPanel panel)
        {
            using var vh = new VertexHelper();
            panel.BuildMeshForTests(vh);
            Assert.Greater(vh.currentVertCount, 0, "the panel must emit geometry");
            var v = new UIVertex();
            vh.PopulateUIVertex(ref v, 0);
            return v;
        }

        // ───── the layer ─────

        [Test]
        public void A_hold_button_has_an_idle_fill_layer_above_its_surface_and_under_its_content()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5' radius='8' size='200x40' pressedOffset='0,-2'>Go</Btn>");
            var b = s.Get<Btn>("b");
            var t = b.GameObject.transform;
            var fill = FillNode(b);
            Assert.IsNotNull(fill);
            Assert.IsFalse(fill.gameObject.activeSelf, "idle: nothing to draw");
            Assert.AreEqual(ProceduralSurface.NodeName, t.GetChild(0).name);
            Assert.AreSame(fill, t.GetChild(1), "right above the surface, under the content");
            Assert.AreSame(t, fill.parent, "not swept into the content holder: it does not move with pressedOffset");
            Assert.IsFalse(FillPanel(b).raycastTarget, "never hit");
        }

        [Test]
        public void A_plain_button_has_none_until_code_turns_the_hold_on()
        {
            var s = OpenScreen("<Btn id='b' size='200x40'>Go</Btn>");
            var b = s.Get<Btn>("b");
            Assert.IsNull(FillNode(b));
            b.Hold = 0.5f;
            Assert.IsNotNull(FillNode(b), "built on the spot");
            Assert.AreEqual(0, FillNode(b).GetSiblingIndex(), "no surface: first, under the content");
        }

        [Test]
        public void The_procedural_fill_takes_the_button_s_shape_and_cuts_flat_with_the_progress()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5' radius='8' size='200x40'>Go</Btn>");
            var b = s.Get<Btn>("b");
            var e = Down(b);
            _kit.Advance(0.05f);
            var panel = FillPanel(b);
            Assert.IsTrue(FillNode(b).gameObject.activeSelf);
            Assert.IsFalse(FillMask(b).enabled, "a procedural button needs no stencil");
            var surface = b.GameObject.transform.Find(ProceduralSurface.NodeName).GetComponent<ProceduralPanel>();
            Assert.AreEqual(surface.Radius, panel.Radius, "the button's own shape");

            Canvas.ForceUpdateCanvases();
            var materials = ProceduralMaterialCache.LiveMaterialCount;
            _kit.Advance(0.15f);   // 0.2 s of 0.5
            var v = FirstVertex(panel);
            Assert.AreEqual(1f, v.uv1.z, "the flat cut along +x (<Progress mode=\"fill\">)");
            Assert.AreEqual((2f * 0.4f - 1f) * 100f, v.uv1.w, 1e-2f);

            _kit.Advance(0.35f);
            Canvas.ForceUpdateCanvases();
            Assert.AreEqual(materials, ProceduralMaterialCache.LiveMaterialCount, "the cut is vertex data: no new material");
            Assert.IsTrue(FillNode(b).gameObject.activeSelf, "full until the release");
            Release(b, e);
            Assert.IsFalse(FillNode(b).gameObject.activeSelf);
        }

        [Test]
        public void A_cancelled_hold_hides_the_fill()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5' radius='8'>Go</Btn>");
            var b = s.Get<Btn>("b");
            var e = Down(b);
            _kit.Advance(0.2f);
            Exit(b, e);
            Assert.IsFalse(FillNode(b).gameObject.activeSelf);
            Release(b, e);
        }

        [Test]
        public void A_sprite_button_masks_the_fill_with_the_sprite_it_shows_the_pressed_one_included()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5' size='200x40'>Go</Btn>");
            var b = s.Get<Btn>("b");
            var bg = b.GameObject.GetComponent<UnityImage>();
            var e = Down(b);
            _kit.Advance(0.1f);
            var mask = FillMask(b);
            var maskImage = FillNode(b).GetComponent<UnityImage>();
            Assert.IsTrue(mask.enabled);
            Assert.IsFalse(mask.showMaskGraphic);
            Assert.IsTrue(maskImage.enabled);
            Assume.That(bg.overrideSprite, Is.Not.Null, "the default skin shows a sprite");
            Assert.AreSame(bg.overrideSprite, maskImage.sprite, "what the button shows now — its pressed sprite while held");
            Assert.AreEqual(bg.type, maskImage.type);
            Assert.AreEqual(1f, maskImage.color.a, "an opaque mask: the sprite's alpha is the shape");
            Assert.AreEqual(RadiusSpec.Zero, FillPanel(b).Radius, "the stencil gives the shape; the panel is a rectangle");
            Release(b, e);
        }

        [Test]
        public void A_button_without_a_sprite_needs_no_stencil()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5' size='200x40' pressedSprite='none'>Go</Btn>");
            var b = s.Get<Btn>("b");
            b.GameObject.GetComponent<UnityImage>().sprite = null;
            var e = Down(b);
            _kit.Advance(0.1f);
            Assert.IsFalse(FillMask(b).enabled, "a plain rectangle");
            Assert.IsFalse(FillNode(b).GetComponent<UnityImage>().enabled);
            Release(b, e);
        }

        // ───── colour ─────

        [Test]
        public void The_fill_is_white_at_30_percent_by_default_and_holdColor_changes_it()
        {
            var s = OpenScreen("<Btn id='a' hold='0.5' radius='8'>A</Btn><Btn id='b' hold='0.5' radius='8' holdColor='#ff0000/0.5'>B</Btn>");
            Assert.AreEqual(ColorSpec.Solid(new Color(1f, 1f, 1f, 0.3f)), FillPanel(s.Get<Btn>("a")).Fill);
            Assert.AreEqual(ColorSpec.Solid(new Color(1f, 0f, 0f, 0.5f)), FillPanel(s.Get<Btn>("b")).Fill);
        }

        [Test]
        public void The_fill_is_part_of_the_background_for_modulate()
        {
            StateTintReactor.TestForceInstant = true;
            var s = OpenScreen("<Btn id='b' hold='0.5' radius='8' pressedModulate='#808080'>Go</Btn>");
            var b = s.Get<Btn>("b");
            var e = Down(b);
            _kit.Advance(0.1f);
            var half = new Color(0.5019608f, 0.5019608f, 0.5019608f, 1f);
            var tint = FillPanel(b).canvasRenderer.GetColor();
            Assert.AreEqual(half.r, tint.r, 1e-3f, "pressedModulate darkens the fill with the rest");
            Release(b, e);
        }

        [Test]
        public void The_default_disabled_look_greys_the_fill_but_never_its_mask()
        {
            var s = OpenScreen("<Btn id='b' size='200x40'>Go</Btn>");
            var b = s.Get<Btn>("b");
            b.Hold = 0.5f;   // built at run time: installed on the spot
            b.Interactable = false;
            Assert.IsTrue(FillPanel(b).IsGrayscaled, "greyed with the background");
            var maskImage = FillNode(b).GetComponent<UnityImage>();
            Assert.AreNotSame(DisabledGrayscaleController.SharedMaterial, maskImage.material,
                "a grey material on the stencil graphic would break the mask");
        }

        // ───── holdFill ─────

        [Test]
        public void holdFill_shows_the_progress_on_that_Progress_instead()
        {
            var s = OpenScreen("<Btn id='b' hold='0.5' holdFill='bar' text='Go' size='200x40'>" +
                               "<Progress id='bar' anchor='bottom-stretch' height='4'/></Btn>");
            var b = s.Get<Btn>("b");
            var bar = s.Get<Progress>("bar");
            Assert.IsNull(FillNode(b), "no default layer");
            var e = Down(b);
            _kit.Advance(0.25f);
            Assert.AreEqual(0.5f, bar.Value, 1e-3f);
            _kit.Advance(0.3f);
            Assert.AreEqual(1f, bar.Value);
            Release(b, e);
            Assert.AreEqual(0f, bar.Value);
        }

        [Test]
        public void holdFill_naming_nothing_warns_once_and_falls_back()
        {
            LogAssert.Expect(LogType.Warning, new Regex(@"PUI-HOLD-FILL"));
            var s = OpenScreen("<Btn id='b' hold='0.5' holdFill='nope' text='Go'/>");
            Assert.IsNotNull(FillNode(s.Get<Btn>("b")), "the default layer instead");
            UI.Variants.Set("unrelated", true);   // a ReSolve looks again, quietly
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void holdFill_naming_something_else_warns_and_falls_back()
        {
            LogAssert.Expect(LogType.Warning, new Regex(@"PUI-HOLD-FILL.*Text"));
            var s = OpenScreen("<Btn id='b' hold='0.5' holdFill='lbl'><Text id='lbl'>Go</Text></Btn>");
            Assert.IsNotNull(FillNode(s.Get<Btn>("b")));
        }
    }
}
