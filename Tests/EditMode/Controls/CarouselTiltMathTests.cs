using System.Collections.Generic;
using NUnit.Framework;
using PromptUGUI.Controls.Internal;
using UnityEngine;

namespace PromptUGUI.Tests.EditMode.Controls
{
    public class CarouselTiltMathTests
    {
        private const float Eps = 1e-3f;

        private static void SinCos(float deg, out float sin, out float cos)
        {
            sin = Mathf.Sin(deg * Mathf.Deg2Rad);
            cos = Mathf.Cos(deg * Mathf.Deg2Rad);
        }

        [Test]
        public void Zero_angle_projects_to_itself()
        {
            var p = new Vector2(37f, -12f);
            var q = CarouselTiltMath.Project(p, 0f, 1f, 800f);
            Assert.AreEqual(p.x, q.x, Eps);
            Assert.AreEqual(p.y, q.y, Eps);
        }

        [Test]
        public void Positive_angle_brings_the_plus_x_edge_nearer()
        {
            SinCos(45f, out var sin, out var cos);
            const float d = 800f;
            var right = CarouselTiltMath.Project(new Vector2(100f, 150f), sin, cos, d);
            var left = CarouselTiltMath.Project(new Vector2(-100f, 150f), sin, cos, d);
            Assert.Greater(right.y, 150f, "the near edge grows");
            Assert.Less(left.y, 150f, "the far edge shrinks");
            Assert.AreEqual(150f * d / (d - 100f * sin), right.y, Eps, "near-edge magnification d/(d − x·sinα)");
        }

        [Test]
        public void Unproject_inverts_project()
        {
            SinCos(-55f, out var sin, out var cos);
            const float d = 960f;
            foreach (var p in new[] { new Vector2(0f, 0f), new Vector2(110f, -70f), new Vector2(-119f, 159f), new Vector2(60f, 20f) })
            {
                var q = CarouselTiltMath.Project(p, sin, cos, d);
                Assert.IsTrue(CarouselTiltMath.TryUnproject(q, sin, cos, d, out var back));
                Assert.AreEqual(p.x, back.x, Eps);
                Assert.AreEqual(p.y, back.y, Eps);
            }
        }

        [Test]
        public void Unproject_refuses_points_past_the_horizon()
        {
            SinCos(80f, out var sin, out var cos);
            // x' → −d·cosα/sinα is the far edge's vanishing line; past it nothing on the card maps there.
            Assert.IsFalse(CarouselTiltMath.TryUnproject(new Vector2(-1000f, 0f), sin, cos, 100f, out _));
        }

        [Test]
        public void Halves_are_symmetric_when_flat_and_lopsided_when_tilted()
        {
            CarouselTiltMath.Halves(120f, 1f, 0f, 960f, out var inner, out var outer);
            Assert.AreEqual(120f, inner, Eps);
            Assert.AreEqual(120f, outer, Eps);

            CarouselTiltMath.Halves(120f, 0.8f, 45f, 960f, out inner, out outer);
            Assert.Greater(outer, inner, "positive angle: the outer edge is nearer, so wider");
            SinCos(45f, out var sin, out var cos);
            var a = 120f * sin / 960f;
            Assert.AreEqual(0.8f * 120f * cos / (1f - a), outer, Eps);
            Assert.AreEqual(0.8f * 120f * cos / (1f + a), inner, Eps);

            CarouselTiltMath.Halves(120f, 1f, -45f, 960f, out inner, out outer);
            Assert.Less(outer, inner, "negative angle: the inner edge is nearer");
        }

        [Test]
        public void Gap_layout_steps_by_projected_widths_plus_the_gap()
        {
            var angles = new[] { 45f, 60f };
            var scales = new[] { 0.84f, 0.78f };
            const float halfW = 120f, d = 960f, gap = 24f;
            var prefix = new List<float>();
            CarouselTiltMath.BuildGapPrefix(angles, scales, halfW, d, gap, 4, prefix);

            Assert.AreEqual(5, prefix.Count);
            Assert.AreEqual(0f, prefix[0], Eps);
            CarouselTiltMath.Halves(halfW, 1f, 0f, d, out _, out var outer0);
            CarouselTiltMath.Halves(halfW, 0.84f, 45f, d, out var inner1, out var outer1);
            CarouselTiltMath.Halves(halfW, 0.78f, 60f, d, out var inner2, out _);
            Assert.AreEqual(outer0 + gap + inner1, prefix[1], Eps, "L(0) = focus half + gap + first neighbour's inner half");
            Assert.AreEqual(prefix[1] + outer1 + gap + inner2, prefix[2], Eps);

            Assert.AreEqual(0f, CarouselTiltMath.GapPosition(0f, prefix), Eps);
            Assert.AreEqual(prefix[1], CarouselTiltMath.GapPosition(1f, prefix), Eps);
            Assert.AreEqual(prefix[1] * 0.5f, CarouselTiltMath.GapPosition(0.5f, prefix), Eps, "linear inside [0,1]");
            Assert.AreEqual(prefix[2], CarouselTiltMath.GapPosition(2f - 1e-6f, prefix), 0.01f, "continuous at a whole step");
            var last = prefix[4] - prefix[3];
            Assert.AreEqual(prefix[4] + last * 0.5f, CarouselTiltMath.GapPosition(4.5f, prefix), Eps, "past the table: the last step repeats");

            var prev = -1f;
            for (var t = 0f; t < 4f; t += 0.05f)
            {
                var x = CarouselTiltMath.GapPosition(t, prefix);
                Assert.Greater(x, prev);
                prev = x;
            }
        }

        [Test]
        public void Gap_layout_never_steps_below_a_floor()
        {
            var prefix = new List<float>();
            CarouselTiltMath.BuildGapPrefix(new float[0], new float[0], 100f, 800f, -10000f, 2, prefix);
            Assert.AreEqual(0.05f * 200f, prefix[1], Eps, "a huge negative gap still moves the next card by 5% of a card");
        }

        [Test]
        public void Grid_is_one_cell_when_flat()
        {
            CarouselTiltMath.GridSize(240f, 320f, 1f, 0f, 480f, out var cols, out var rows);
            Assert.AreEqual(1, cols);
            Assert.AreEqual(1, rows);
        }

        [Test]
        public void Grid_meets_the_error_budget()
        {
            CarouselTiltMath.GridSize(240f, 320f, 1f, 35f, 480f, out var cols, out var rows);
            Assert.AreEqual(7, cols);
            Assert.AreEqual(10, rows);
        }

        [Test]
        public void Grid_grows_with_card_size_and_pixel_density_and_is_capped()
        {
            CarouselTiltMath.GridSize(240f, 320f, 1f, 45f, 960f, out var c1, out var r1);
            CarouselTiltMath.GridSize(480f, 640f, 1f, 45f, 960f, out var c2, out var r2);
            CarouselTiltMath.GridSize(240f, 320f, 3f, 45f, 960f, out var c3, out var r3);
            Assert.GreaterOrEqual(c2, c1);
            Assert.GreaterOrEqual(r2, r1);
            Assert.GreaterOrEqual(c3, c1);
            Assert.GreaterOrEqual(r3, r1);
            CarouselTiltMath.GridSize(100000f, 100000f, 4f, 60f, 400f, out var cm, out var rm);
            Assert.AreEqual(CarouselTiltMath.MaxCols, cm);
            Assert.AreEqual(CarouselTiltMath.MaxRows, rm);
        }

        [Test]
        public void Wrap_fade_hides_the_card_crossing_sides()
        {
            Assert.AreEqual(1f, CarouselTiltMath.WrapFade(2f, 5), Eps);
            Assert.AreEqual(0.5f, CarouselTiltMath.WrapFade(2.25f, 5), Eps);
            Assert.AreEqual(0f, CarouselTiltMath.WrapFade(2.5f, 5), Eps);
            Assert.AreEqual(1f, CarouselTiltMath.WrapFade(1.5f, 4), Eps);
            Assert.AreEqual(0f, CarouselTiltMath.WrapFade(2f, 4), Eps);
            Assert.AreEqual(1f, CarouselTiltMath.WrapFade(1f, 2), Eps, "two cards: nothing to hide");
        }
    }
}
