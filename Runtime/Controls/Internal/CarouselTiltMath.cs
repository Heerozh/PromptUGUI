using System.Collections.Generic;
using PromptUGUI.Parser;
using UnityEngine;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// The geometry of a carousel's tilted cards (spec 2026-12-13-carousel-tilt §6, §7.2). Every card turns
    /// about its own vertical centre line and is seen from a point straight in front of its centre, at
    /// distance <c>d</c> (card-local units). Points are relative to the card rect's centre.
    /// </summary>
    internal static class CarouselTiltMath
    {
        internal const int MaxCols = 48;
        internal const int MaxRows = 32;

        /// <summary>The largest visible error the subdivision allows, in device pixels.</summary>
        internal const float ErrorBudgetPx = 0.35f;

        /// <summary>
        /// Where a point of the flat card lands once the card turns by α (sin, cos) and is projected back onto
        /// the card plane: <c>s = d / (d − x·sinα)</c>, <c>x' = x·cosα·s</c>, <c>y' = y·s</c>. Positive α brings
        /// the +x edge toward the viewer. A point that would reach the eye is held 20× in front of it.
        /// </summary>
        public static Vector2 Project(Vector2 p, float sin, float cos, float d)
        {
            var denom = d - p.x * sin;
            var floor = d * 0.05f;
            if (denom < floor) denom = floor;
            var s = d / denom;
            return new Vector2(p.x * cos * s, p.y * s);
        }

        /// <summary>The inverse of <see cref="Project"/>; false for a point no part of the card plane maps to.</summary>
        public static bool TryUnproject(Vector2 p, float sin, float cos, float d, out Vector2 result)
        {
            var denom = d * cos + p.x * sin;
            if (denom <= d * 1e-4f)
            {
                result = default;
                return false;
            }
            var x = p.x * d / denom;
            var depth = d - x * sin;
            if (depth <= 0f)
            {
                result = default;
                return false;
            }
            result = new Vector2(x, p.y * depth / d);
            return true;
        }

        /// <summary>
        /// The projected half-widths of a card of half-width <paramref name="halfW"/>, scaled by
        /// <paramref name="scale"/> and turned by <paramref name="angleDeg"/> (signed as on a card right of the
        /// focus: positive = the outer edge nearer): the inner half (toward the focus) and the outer half.
        /// </summary>
        public static void Halves(float halfW, float scale, float angleDeg, float d, out float inner, out float outer)
        {
            var rad = angleDeg * Mathf.Deg2Rad;
            var sin = Mathf.Sin(rad);
            var cos = Mathf.Cos(rad);
            var a = d > 0f ? halfW * sin / d : 0f;
            a = Mathf.Clamp(a, -0.95f, 0.95f);
            var h = scale * halfW * cos;
            inner = h / (1f + a);
            outer = h / (1f - a);
        }

        /// <summary>
        /// The <c>gap</c> layout (§6.2): <paramref name="prefix"/>[k] = X(k), the distance of the card k steps
        /// from the focus, built from <c>L(j) = outer(j) + gap + inner(j+1)</c> (floored at 5% of a card).
        /// </summary>
        public static void BuildGapPrefix(float[] angles, float[] scales, float halfW, float d, float gap, int steps, List<float> prefix)
        {
            prefix.Clear();
            prefix.Add(0f);
            var floor = 0.05f * 2f * halfW;
            Halves(halfW, EdgeCurveSyntax.Evaluate(scales, EdgeChannel.Scale, 0f),
                   EdgeCurveSyntax.Evaluate(angles, EdgeChannel.Angle, 0f), d, out _, out var outer);
            for (var j = 0; j < steps; j++)
            {
                Halves(halfW, EdgeCurveSyntax.Evaluate(scales, EdgeChannel.Scale, j + 1),
                       EdgeCurveSyntax.Evaluate(angles, EdgeChannel.Angle, j + 1), d, out var inner, out var nextOuter);
                prefix.Add(prefix[j] + Mathf.Max(outer + gap + inner, floor));
                outer = nextOuter;
            }
        }

        /// <summary>X(t): linear between whole steps; past the table the last step repeats.</summary>
        public static float GapPosition(float t, List<float> prefix)
        {
            if (!(t > 0f) || prefix == null || prefix.Count < 2) return 0f;
            var last = prefix.Count - 1;
            if (t >= last) return prefix[last] + (t - last) * (prefix[last] - prefix[last - 1]);
            var k = (int)t;
            return prefix[k] + (t - k) * (prefix[k + 1] - prefix[k]);
        }

        /// <summary>
        /// The subdivision grid laid over a <paramref name="w"/>×<paramref name="h"/> card (§7.2): fine enough
        /// that drawing each cell as two flat triangles strays at most <see cref="ErrorBudgetPx"/> from the true
        /// projection at the steepest angle the curve reaches. <paramref name="sigma"/> = device pixels per
        /// card-local unit.
        /// </summary>
        public static void GridSize(float w, float h, float sigma, float maxAngleDeg, float d, out int cols, out int rows)
        {
            cols = 1;
            rows = 1;
            var theta = Mathf.Min(Mathf.Abs(maxAngleDeg), EdgeCurveSyntax.MaxAngle) * Mathf.Deg2Rad;
            if (theta < 1e-3f || w <= 0f || h <= 0f || d <= 0f || sigma <= 0f) return;
            var sin = Mathf.Sin(theta);
            var cos = Mathf.Cos(theta);
            var budget = 4f * d * ErrorBudgetPx / sigma;
            var dx = Mathf.Sqrt(budget / Mathf.Max(cos * sin, 0.05f));
            cols = Mathf.Clamp(Mathf.CeilToInt(w / dx - 1e-4f), 1, MaxCols);
            var dy = budget / (sin * (w / cols));
            rows = Mathf.Clamp(Mathf.CeilToInt(h / dy - 1e-4f), 1, MaxRows);
        }

        /// <summary>
        /// The extra opacity of a looping carousel's card <paramref name="t"/> cards from the focus (§6.4):
        /// the card at ±n/2 jumps to the other side, so it fades out over the last half card before it.
        /// </summary>
        public static float WrapFade(float t, int n)
        {
            if (n < 3) return 1f;
            return Mathf.Clamp01((n * 0.5f - t) / 0.5f);
        }
    }
}
