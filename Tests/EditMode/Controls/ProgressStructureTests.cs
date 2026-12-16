using System.Linq;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using UnityEngine;
using UnityEngine.UI;
using Screen = PromptUGUI.Application.Screen;
using UnityImage = UnityEngine.UI.Image;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// Spec 2026-12-16 progress-slim: a <c>&lt;Progress&gt;</c> builds only the layers that draw. Each layer has two
    /// faces — an Image (<c>Bg</c> / <c>Fill</c> / <c>Frame</c>) and an SDF panel (<c>BgSurface</c> / <c>FillSurface</c> /
    /// <c>FrameSurface</c>) — that are siblings, built the first time they draw and only switched on and off after.
    /// <c>MaskWrapper</c> exists only once a mask is needed.
    /// </summary>
    public class ProgressStructureTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const string Sprite = "PromptUGUI/Defaults/pugui#pugui_9slice_round";

        private static Screen OpenScreen(string body)
        {
            UI.UnloadAll();
            UI.LoadDocument("t", $@"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='S'>{body}</Screen></PromptUGUI>");
            return UI.Open("S");
        }

        private static Progress Open(string attrs)
            => OpenScreen($"<Progress id='p' anchor='center' width='200' height='20' value='0.5' {attrs}/>")
                .Get<Progress>("p");

        private static string[] ChildNames(Transform t)
            => Enumerable.Range(0, t.childCount).Select(i => t.GetChild(i).name).ToArray();

        private static string[] ActiveChildNames(Transform t)
            => Enumerable.Range(0, t.childCount).Select(t.GetChild)
                .Where(c => c.gameObject.activeSelf).Select(c => c.name).ToArray();

        private static int NodeCount(Progress p) => p.GameObject.GetComponentsInChildren<Transform>(true).Length;

        private static Transform Node(Progress p, string path)
        {
            var node = p.GameObject.transform.Find(path);
            Assert.IsNotNull(node, $"no node at '{path}'");
            return node;
        }

        // ───── only what draws is built ─────

        [Test]
        public void A_bar_with_only_a_fill_is_its_root_and_the_fill()
        {
            var p = Open("fillColor='#ffcc33'");

            CollectionAssert.AreEqual(new[] { "Fill" }, ChildNames(p.GameObject.transform));
            Assert.AreEqual(2, NodeCount(p));
            Assert.IsTrue(Node(p, "Fill").GetComponent<UnityImage>().enabled);
        }

        [Test]
        public void A_bar_with_nothing_authored_still_draws_its_fill()
        {
            var p = Open("");

            CollectionAssert.AreEqual(new[] { "Fill" }, ChildNames(p.GameObject.transform), "the fill always exists (PB-D7)");
        }

        [Test]
        public void A_colour_bar_builds_a_bg_and_a_fill_and_nothing_else()
        {
            var p = Open("bgColor='#22345a' fillColor='#ffcc33'");

            CollectionAssert.AreEqual(new[] { "Bg", "Fill" }, ChildNames(p.GameObject.transform));
            Assert.AreEqual(3, NodeCount(p));
        }

        [Test]
        public void A_rounded_colour_bar_draws_both_layers_as_surfaces_and_builds_no_image()
        {
            var p = Open("radius='4' bgColor='#22345a' fillColor='#ffcc33'");

            CollectionAssert.AreEqual(new[] { "BgSurface", "FillSurface" }, ChildNames(p.GameObject.transform));
            Assert.AreEqual(3, NodeCount(p));
            Assert.IsEmpty(p.GameObject.GetComponentsInChildren<UnityImage>(true), "no Image is built only to stand down");
            Assert.IsEmpty(p.GameObject.GetComponentsInChildren<LayoutElement>(true), "nothing here lays its children out");
            Assert.IsTrue(Node(p, "BgSurface").GetComponent<ProceduralPanel>().IsPanelVisible);
            Assert.IsTrue(Node(p, "FillSurface").GetComponent<ProceduralPanel>().IsPanelVisible);
        }

        [Test]
        public void A_bitmap_bar_draws_both_layers_as_images()
        {
            var p = Open($"bg='{Sprite}' fill='{Sprite}'");

            CollectionAssert.AreEqual(new[] { "Bg", "Fill" }, ChildNames(p.GameObject.transform));
            Assert.IsNotNull(Node(p, "Bg").GetComponent<UnityImage>().sprite);
            Assert.IsNotNull(Node(p, "Fill").GetComponent<UnityImage>().sprite);
        }

        [Test]
        public void A_rounded_bitmap_fill_is_built_inside_the_mask_wrapper()
        {
            var p = Open($"radius='4' bgColor='#22345a' fill='{Sprite}'");

            CollectionAssert.AreEqual(new[] { "MaskWrapper" }, ChildNames(p.GameObject.transform));
            var wrapper = Node(p, "MaskWrapper");
            CollectionAssert.AreEqual(new[] { "BgSurface", "Fill" }, ChildNames(wrapper));
            Assert.IsInstanceOf<ProceduralPanel>(wrapper.GetComponent<Mask>().graphic);
            Assert.IsTrue(wrapper.GetComponent<Mask>().MaskEnabled());
            Assert.AreEqual(4, NodeCount(p));
        }

        [Test]
        public void A_frame_is_built_only_when_authored_and_draws_above_the_bar()
        {
            var p = Open($"frame='{Sprite}' frameColor='#ffd56b' bgColor='#22345a' fillColor='#ffcc33'");

            CollectionAssert.AreEqual(new[] { "Bg", "Fill", "Frame" }, ChildNames(p.GameObject.transform));
        }

        [Test]
        public void A_frame_radius_without_a_frame_draws_nothing()
        {
            var p = Open("frameRadius='6' fillColor='#ffcc33'");

            CollectionAssert.AreEqual(new[] { "Fill" }, ActiveChildNames(p.GameObject.transform),
                "frameRadius shapes a frame; it does not conjure one");
        }

        [Test]
        public void A_frame_radius_on_an_authored_frame_draws_it_as_a_surface()
        {
            var p = Open("frameRadius='6' frameColor='#ffd56b' fillColor='#ffcc33'");

            CollectionAssert.AreEqual(new[] { "Fill", "FrameSurface" }, ActiveChildNames(p.GameObject.transform));
            Assert.AreEqual(6f, Node(p, "FrameSurface").GetComponent<ProceduralPanel>().CurrentParams.CornerWidth.x);
        }

        // ───── built late, still in order ─────

        [Test]
        public void The_drawing_order_holds_whichever_layer_is_built_first()
        {
            var p = Open("fillColor='#ffcc33'");

            p.FrameColor = "#ffffff";
            p.BgColor = "#222222";

            CollectionAssert.AreEqual(new[] { "Bg", "Fill", "Frame" }, ChildNames(p.GameObject.transform));
        }

        [Test]
        public void A_mask_needed_later_takes_the_bar_inside_it_in_order()
        {
            var p = Open("bgColor='#22345a' fillColor='#ffcc33' frameColor='#ffffff'");
            var bg = Node(p, "Bg");
            var fill = Node(p, "Fill");

            p.MaskRadius = "6";

            CollectionAssert.AreEqual(new[] { "MaskWrapper", "Frame" }, ChildNames(p.GameObject.transform),
                "the frame is never clipped");
            var wrapper = Node(p, "MaskWrapper");
            CollectionAssert.AreEqual(new[] { "Bg", "Fill" }, ChildNames(wrapper));
            Assert.AreSame(bg, wrapper.GetChild(0), "moved, not rebuilt");
            Assert.AreSame(fill, wrapper.GetChild(1));
            Assert.IsTrue(wrapper.GetComponent<Mask>().MaskEnabled());
        }

        [Test]
        public void A_layer_built_later_takes_the_tint_and_the_gradient()
        {
            var p = Open("fillColor='#ffffff' tint='linear'");

            p.BgColor = "to right, #000000, #ffffff";

            var bg = Node(p, "Bg").GetComponent<UnityImage>();
            Assert.AreEqual("UI/LinearLightTint", bg.material.shader.name);
            var gradient = bg.GetComponent<GradientTint>();
            Assert.IsNotNull(gradient);
            Assert.IsTrue(gradient.enabled);
        }

        // ───── switching faces ─────

        [Test]
        public void A_variant_switching_faces_toggles_them_and_never_rebuilds()
        {
            var p = Open("radius.round='4' bgColor='#22345a' fillColor='#ffcc33'");
            var root = p.GameObject.transform;
            CollectionAssert.AreEqual(new[] { "Bg", "Fill" }, ChildNames(root), "guard: square images to begin with");
            var bg = Node(p, "Bg");
            var fill = Node(p, "Fill");

            UI.Variants.Set("round", true);
            CollectionAssert.AreEqual(new[] { "BgSurface", "FillSurface" }, ActiveChildNames(root));
            var bgSurface = Node(p, "BgSurface");
            var fillSurface = Node(p, "FillSurface");

            UI.Variants.Set("round", false);
            CollectionAssert.AreEqual(new[] { "Bg", "Fill" }, ActiveChildNames(root));

            UI.Variants.Set("round", true);
            CollectionAssert.AreEqual(new[] { "BgSurface", "FillSurface" }, ActiveChildNames(root));
            Assert.AreEqual(4, root.childCount, "one of each face, never stacked");
            Assert.AreSame(bg, Node(p, "Bg"));
            Assert.AreSame(fill, Node(p, "Fill"));
            Assert.AreSame(bgSurface, Node(p, "BgSurface"));
            Assert.AreSame(fillSurface, Node(p, "FillSurface"));
            CollectionAssert.AreEqual(new[] { "Bg", "BgSurface", "Fill", "FillSurface" }, ChildNames(root),
                "each layer's two faces sit together, bg below fill");
        }

        // ───── unchanged contracts the restructure must keep ─────

        [Test]
        public void The_first_pass_sizes_the_bar_from_its_sprites()
        {
            var p = OpenScreen($"<Progress id='p' anchor='center' bg='{Sprite}'/>").Get<Progress>("p");

            var sprite = UI.ResolveSprite(Sprite);
            var ppu = sprite.pixelsPerUnit / 100f;
            Assert.AreEqual(new Vector2(sprite.rect.width / ppu, sprite.rect.height / ppu), p.RectTransform.rect.size,
                "the bg sprite's native size, measured before any layer exists");
        }

        [Test]
        public void Nothing_on_the_bar_catches_the_pointer()
        {
            foreach (var attrs in new[]
                     {
                         $"frame='{Sprite}' bg='{Sprite}' fill='{Sprite}' mask='{Sprite}'",
                         "radius='4' bgColor='#22345a' fillColor='#ffcc33' glow='2' frameColor='#ffffff' frameRadius='4'",
                         $"radius='4' bgColor='#22345a' fill='{Sprite}'",
                     })
            {
                var p = Open(attrs);
                foreach (var g in p.GameObject.GetComponentsInChildren<Graphic>(true))
                    Assert.IsFalse(g.raycastTarget, $"{g.name} must be click-through (PB-D16) — {attrs}");
            }
        }
    }
}
