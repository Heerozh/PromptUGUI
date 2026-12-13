using System.Collections.Generic;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using UnityEngine;
using UnityEngine.EventSystems;

namespace PromptUGUI.Tests.EditMode.Controls
{
    // Spec 2026-12-13-carousel-tilt §4–§6: the curves, the gap layout, the paint order and the loop wrap
    // fade — everything the view decides per card, before anything is drawn tilted.
    public class CarouselTiltLayoutTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const float Eps = 0.01f;

        private static Carousel Open(string attrs, int cards = 5, string cardSize = "120x80", string size = "600x200")
        {
            var body = "";
            for (var i = 0; i < cards; i++) body += $"<Frame id='c{i}' size='{cardSize}'/>";
            var xml = $@"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='S'>
  <Carousel id='car' size='{size}' interval='0' {attrs}>{body}</Carousel>
</Screen></PromptUGUI>";
            UI.LoadDocument("t", xml);
            return UI.Open("S").Get<Carousel>("car");
        }

        private static CarouselView View(Carousel car) => car.GameObject.GetComponent<CarouselView>();
        private static RectTransform Card(Carousel car, int i) => car.CardAt(i).RectTransform;
        private static float Scale(Carousel car, int i) => Card(car, i).localScale.x;
        private static float X(Carousel car, int i) => Card(car, i).anchoredPosition.x;

        private static float Alpha(Carousel car, int i)
        {
            var cg = Card(car, i).GetComponent<CanvasGroup>();
            return cg == null ? 1f : cg.alpha;
        }

        private static float Angle(Carousel car, int i) => View(car).TiltStateForTests(i).Angle;
        private static float Dim(Carousel car, int i) => View(car).TiltStateForTests(i).Dim;

        private static List<int> SiblingOrder(Carousel car)
        {
            var order = new List<int>();
            var strip = View(car).StripRect;
            for (var s = 0; s < strip.childCount; s++)
                for (var i = 0; i < car.Count; i++)
                    if (Card(car, i) == strip.GetChild(s)) order.Add(i);
            return order;
        }

        // ── curves ────────────────────────────────────────────────────────────────────────────

        [Test]
        public void A_scale_list_extrapolates_past_its_last_value()
        {
            var car = Open("fill='false' loop='false' edgeScale='0.84,0.78'");
            Assert.AreEqual(1f, Scale(car, 0), Eps);
            Assert.AreEqual(0.84f, Scale(car, 1), Eps);
            Assert.AreEqual(0.78f, Scale(car, 2), Eps);
            Assert.AreEqual(0.72f, Scale(car, 3), Eps, "third neighbour continues the last segment");
            Assert.AreEqual(0.66f, Scale(car, 4), Eps);
        }

        [Test]
        public void A_single_scale_holds_past_the_first_neighbour()
        {
            var car = Open("fill='false' loop='false' edgeScale='0.8'");
            Assert.AreEqual(0.8f, Scale(car, 1), Eps);
            Assert.AreEqual(0.8f, Scale(car, 3), Eps, "a single value is what edgeScale always meant");
        }

        [Test]
        public void An_alpha_list_extrapolates_too()
        {
            var car = Open("fill='false' loop='false' edgeAlpha='0.8,0.5'");
            Assert.AreEqual(0.8f, Alpha(car, 1), Eps);
            Assert.AreEqual(0.5f, Alpha(car, 2), Eps);
            Assert.AreEqual(0.2f, Alpha(car, 3), Eps);
            Assert.AreEqual(0f, Alpha(car, 4), Eps, "clamped at 0");
        }

        [Test]
        public void The_angle_takes_the_side_and_interpolates_with_the_offset()
        {
            var car = Open("fill='false' loop='false' current='2' edgeAngle='45,60'");
            Assert.AreEqual(0f, Angle(car, 2), Eps);
            Assert.AreEqual(45f, Angle(car, 3), Eps, "right card: + brings its outer (+x) edge nearer");
            Assert.AreEqual(-45f, Angle(car, 1), Eps, "left card: its outer edge is −x");
            Assert.AreEqual(60f, Angle(car, 4), Eps);
            Assert.AreEqual(-60f, Angle(car, 0), Eps);

            View(car).ScrubForTests(2.5f);
            Assert.AreEqual(22.5f, Angle(car, 3), Eps, "half way to the focus: half the angle");
            Assert.AreEqual(-22.5f, Angle(car, 2), Eps);
            Assert.AreEqual(-52.5f, Angle(car, 1), Eps);
        }

        [Test]
        public void Dim_follows_its_curve()
        {
            var car = Open("fill='false' loop='false' edgeDim='0.9,0.6'");
            Assert.AreEqual(1f, Dim(car, 0), Eps);
            Assert.AreEqual(0.9f, Dim(car, 1), Eps);
            Assert.AreEqual(0.6f, Dim(car, 2), Eps);
            Assert.AreEqual(0.3f, Dim(car, 3), Eps);
        }

        [Test]
        public void Fill_mode_ignores_every_new_attribute()
        {
            var car = Open("edgeAngle='45' edgeDim='0.5' gap='24' edgeScale='0.8,0.6' edgeAlpha='0.5,0.2'", cards: 3);
            for (var i = 0; i < 3; i++)
            {
                Assert.AreEqual(1f, Scale(car, i), Eps);
                Assert.AreEqual(1f, Alpha(car, i), Eps);
                Assert.AreEqual(0f, Angle(car, i), Eps);
                Assert.AreEqual(1f, Dim(car, i), Eps);
            }
            Assert.AreEqual(600f, X(car, 1), Eps, "fill mode: one viewport per page");
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, SiblingOrder(car));
        }

        [Test]
        public void No_new_attribute_leaves_every_card_flat()
        {
            var car = Open("fill='false' spacing='10' edgeScale='0.8' edgeAlpha='0.5'");
            for (var i = 0; i < 5; i++)
            {
                Assert.AreEqual(0f, Angle(car, i), Eps);
                Assert.AreEqual(1f, Dim(car, i), Eps);
            }
        }

        // ── layout ────────────────────────────────────────────────────────────────────────────

        [Test]
        public void Gap_lays_cards_out_by_their_projected_widths()
        {
            var car = Open("fill='false' loop='false' current='2' gap='24' edgeAngle='45,60' " +
                           "edgeScale='0.84,0.78' edgePerspective='4'", cardSize: "240x320", size: "1600x400");
            var prefix = new List<float>();
            CarouselTiltMath.BuildGapPrefix(new[] { 45f, 60f }, new[] { 0.84f, 0.78f }, 120f, 960f, 24f, 5, prefix);
            Assert.AreEqual(0f, X(car, 2), Eps);
            Assert.AreEqual(prefix[1], X(car, 3), Eps);
            Assert.AreEqual(prefix[2], X(car, 4), Eps);
            Assert.AreEqual(-prefix[1], X(car, 1), Eps);
            Assert.AreEqual(-prefix[2], X(car, 0), Eps);
        }

        [Test]
        public void Gap_wins_over_spacing()
        {
            var car = Open("fill='false' loop='false' gap='10' spacing='300'");
            Assert.AreEqual(130f, X(car, 1), Eps, "flat cards: half + gap + half");
        }

        [Test]
        public void With_gap_a_drag_of_one_step_turns_one_page()
        {
            var car = Open("fill='false' loop='false' current='2' gap='24' edgeAngle='45,60' edgeScale='0.84,0.78'",
                           cardSize: "240x320", size: "1600x400");
            var view = View(car);
            var step = X(car, 3);
            var viewport = (RectTransform)view.StripRect.parent;
            Vector2 ToScreen(float x) => RectTransformUtility.WorldToScreenPoint(null, viewport.TransformPoint(new Vector3(x, 0f)));
            var p0 = ToScreen(0f);
            var p1 = ToScreen(-step * 0.5f);
            ((IBeginDragHandler)view).OnBeginDrag(new PointerEventData(EventSystem.current) { position = p0 });
            ((IDragHandler)view).OnDrag(new PointerEventData(EventSystem.current) { position = p1, delta = p1 - p0 });
            Assert.AreEqual(2.5f, view.ScrollForTests, 0.005f, "the card under the finger follows it");
            Assert.AreEqual(step * 0.5f, X(car, 3), 0.5f, "card 3 moved exactly as far as the finger");
            ((IEndDragHandler)view).OnEndDrag(new PointerEventData(EventSystem.current) { position = p1, delta = p1 - p0 });
            Assert.AreEqual(3, car.Current);
        }

        [Test]
        public void Negative_spacing_overlaps()
        {
            var car = Open("fill='false' loop='false' spacing='-50'");
            Assert.AreEqual(70f, X(car, 1), Eps);
        }

        [Test]
        public void Negative_spacing_stops_at_a_floor()
        {
            var car = Open("fill='false' loop='false' spacing='-1000'");
            Assert.AreEqual(12f, X(car, 1), Eps, "the step never drops below a tenth of a card");
        }

        // ── paint order ───────────────────────────────────────────────────────────────────────

        [Test]
        public void Overlapping_cards_paint_the_nearest_last()
        {
            var car = Open("fill='false' loop='false' current='2' spacing='-50'");
            var order = SiblingOrder(car);
            Assert.AreEqual(2, order[4], "the focus card paints on top");
            CollectionAssert.AreEquivalent(new[] { 1, 3 }, order.GetRange(2, 2), "first neighbours under it");
            CollectionAssert.AreEquivalent(new[] { 0, 4 }, order.GetRange(0, 2), "the farthest at the bottom");
            for (var i = 0; i < 5; i++)
                Assert.AreSame(UI.Get("S").Get<Frame>($"c{i}"), car.CardAt(i), "CardAt ignores paint order");
        }

        [Test]
        public void Cards_that_cannot_overlap_keep_their_index_order()
        {
            var car = Open("fill='false' loop='false' current='2' spacing='10'");
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4 }, SiblingOrder(car));
        }

        [Test]
        public void A_variant_that_stops_the_overlap_restores_the_index_order()
        {
            var car = Open("fill='false' loop='false' current='2' spacing='10' spacing.big='-50'");
            UI.Variants.Set("big", true);
            Assert.AreEqual(2, SiblingOrder(car)[4]);
            UI.Variants.Set("big", false);
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4 }, SiblingOrder(car));
        }

        // ── loop wrap ─────────────────────────────────────────────────────────────────────────

        [Test]
        public void A_looping_tilt_layout_fades_the_card_that_jumps_sides()
        {
            var car = Open("fill='false' loop='true' gap='24'");
            Assert.AreEqual(1f, Alpha(car, 3), Eps, "at rest the card two to the left is fully there");
            View(car).ScrubForTests(0.4f);
            Assert.AreEqual(0.2f, Alpha(car, 3), Eps, "2.4 cards out of 2.5: nearly gone before it jumps");
        }

        [Test]
        public void Two_looping_cards_never_fade()
        {
            var car = Open("fill='false' loop='true' gap='24'", cards: 2);
            Assert.AreEqual(1f, Alpha(car, 1), Eps);
        }

        [Test]
        public void A_classic_looping_carousel_does_not_fade()
        {
            var car = Open("fill='false' loop='true' spacing='10'");
            View(car).ScrubForTests(0.4f);
            Assert.AreEqual(1f, Alpha(car, 3), Eps);
        }

        // ── lifecycle ─────────────────────────────────────────────────────────────────────────

        [Test]
        public void A_variant_only_angle_resets_when_the_variant_leaves()
        {
            var car = Open("fill='false' loop='false' edgeAngle.big='45' gap.big='24'");
            UI.Variants.Set("big", true);
            Assert.AreEqual(45f, Angle(car, 1), Eps);
            UI.Variants.Set("big", false);
            Assert.AreEqual(0f, Angle(car, 1), Eps);
            Assert.AreEqual(120f, X(car, 1), Eps, "back to the spacing layout");
        }

        [Test]
        public void The_csharp_scale_shorthand_still_works()
        {
            var car = Open("fill='false' loop='false'");
            car.EdgeScale = 0.5f;
            Assert.AreEqual(0.5f, Scale(car, 1), Eps);
            car.EdgeAlpha = 0.25f;
            Assert.AreEqual(0.25f, Alpha(car, 1), Eps);
        }

        [Test]
        public void CardAt_out_of_range_is_null()
        {
            var car = Open("fill='false'", cards: 2);
            Assert.IsNull(car.CardAt(-1));
            Assert.IsNull(car.CardAt(2));
        }
    }
}
