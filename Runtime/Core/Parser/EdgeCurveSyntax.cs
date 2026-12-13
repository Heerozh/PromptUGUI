using System;
using System.Globalization;

namespace PromptUGUI.Parser
{
    /// <summary>What an edge curve controls — fixes its identity value and its legal range.</summary>
    public enum EdgeChannel
    {
        /// <summary>Card turn in degrees; identity 0, range (−90, 90), clamped to ±89.</summary>
        Angle,
        /// <summary>Card scale; identity 1, never negative (a negative scale mirrors the card).</summary>
        Scale,
        /// <summary>Card opacity; identity 1, range 0–1.</summary>
        Alpha,
        /// <summary>Card brightness (rgb multiplier); identity 1, range 0–1.</summary>
        Dim,
    }

    /// <summary>
    /// The value grammar of a <c>&lt;Carousel&gt;</c>'s edge curves — <c>edgeAngle</c>, <c>edgeScale</c>,
    /// <c>edgeAlpha</c>, <c>edgeDim</c> (spec 2026-12-13-carousel-tilt §5): a number, or a comma list of the
    /// values the 1st, 2nd, … neighbour reaches. A single value is what these attributes always meant —
    /// the neighbour reaches it and cards further out keep it; a list extrapolates its last segment.
    ///
    /// <para>Pure C# — the UIXmlLint CLI compiles it — so the runtime and the linter accept exactly the
    /// same values and word the errors the same way.</para>
    /// </summary>
    public static class EdgeCurveSyntax
    {
        public const float MaxAngle = 89f;

        /// <summary><c>edgePerspective</c> (eye distance in card widths) must stay above this: at 0.5 the
        /// near edge of a card turned 90° would reach the eye.</summary>
        public const float MinPerspective = 0.5f;

        public const float DefaultPerspective = 4f;

        private static readonly float[] None = new float[0];

        /// <summary>The value of a channel at the focus card (and of an empty curve).</summary>
        public static float Identity(EdgeChannel channel) => channel == EdgeChannel.Angle ? 0f : 1f;

        /// <summary>
        /// Parses <paramref name="value"/>. Empty / whitespace is the default — an empty curve, the
        /// identity everywhere — because a Variant can only override a value, never remove it. A value
        /// that is not a number list gives an empty curve; numbers out of the channel's range are
        /// clamped into it. Either way the result is false and <paramref name="error"/> says why.
        /// </summary>
        public static bool TryParse(string attr, string value, EdgeChannel channel, out float[] values, out string error)
        {
            values = None;
            error = null;
            if (string.IsNullOrWhiteSpace(value)) return true;

            var parts = value.Split(',');
            var parsed = new float[parts.Length];
            for (var i = 0; i < parts.Length; i++)
            {
                var raw = parts[i].Trim();
                if (raw.Length == 0
                    || !float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var f)
                    || float.IsNaN(f) || float.IsInfinity(f))
                {
                    error = $"{attr}=\"{value}\": expected a number or a comma list of numbers " +
                            $"(the 1st, 2nd, … neighbour), e.g. \"{Example(channel)}\"";
                    return false;
                }
                parsed[i] = f;
            }

            values = parsed;
            for (var i = 0; i < parsed.Length; i++)
            {
                var clamped = Clamp(channel, parsed[i]);
                if (clamped == parsed[i]) continue;
                parsed[i] = clamped;
                error ??= $"{attr}=\"{value}\": {RangeText(channel)}";
            }
            return error == null;
        }

        /// <summary>
        /// The channel's value at distance <paramref name="t"/> (= |offset| in cards) from the focus card:
        /// the polyline through (0, identity), (1, v1) … (k, vk); past k a single value holds and a list
        /// extrapolates its last segment; the result is clamped into the channel's range.
        /// </summary>
        public static float Evaluate(float[] values, EdgeChannel channel, float t)
        {
            var identity = Identity(channel);
            if (values == null || values.Length == 0 || !(t > 0f)) return identity;

            var k = values.Length;
            float v;
            if (t >= k)
            {
                v = k == 1
                    ? values[0]
                    : values[k - 1] + (values[k - 1] - values[k - 2]) * (t - k);
            }
            else
            {
                var j = (int)Math.Floor(t);
                var from = j == 0 ? identity : values[j - 1];
                v = from + (values[j] - from) * (t - j);
            }
            return Clamp(channel, v);
        }

        /// <summary>The largest |value| of a curve (0 when empty) — the steepest turn an angle curve reaches.</summary>
        public static float MaxMagnitude(float[] values)
        {
            var max = 0f;
            if (values == null) return max;
            foreach (var v in values)
                if (Math.Abs(v) > max) max = Math.Abs(v);
            return max;
        }

        /// <summary>
        /// <c>edgePerspective</c>: a number above <see cref="MinPerspective"/>. Empty is the default.
        /// The runtime setter receives an already-parsed float and clamps it; this is the linter's check.
        /// </summary>
        public static bool TryParsePerspective(string value, out float result, out string error)
        {
            result = DefaultPerspective;
            error = null;
            if (string.IsNullOrWhiteSpace(value)) return true;
            if (!float.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var f)
                || float.IsNaN(f) || float.IsInfinity(f))
            {
                error = $"edgePerspective=\"{value}\": expected a number — the eye distance in card widths (e.g. \"4\")";
                return false;
            }
            if (f <= MinPerspective)
            {
                result = ClampPerspective(f);
                error = $"edgePerspective=\"{value}\": must be above {MinPerspective.ToString(CultureInfo.InvariantCulture)} " +
                        "card widths — at or below that the near edge of a turned card reaches the eye";
                return false;
            }
            result = f;
            return true;
        }

        /// <summary>What the runtime uses for an out-of-range eye distance.</summary>
        public static float ClampPerspective(float p) => p > MinPerspective ? p : MinPerspective + 0.05f;

        private static float Clamp(EdgeChannel channel, float v)
        {
            switch (channel)
            {
                case EdgeChannel.Angle: return Math.Max(-MaxAngle, Math.Min(MaxAngle, v));
                case EdgeChannel.Scale: return Math.Max(0f, v);
                default: return Math.Max(0f, Math.Min(1f, v));
            }
        }

        private static string RangeText(EdgeChannel channel)
        {
            switch (channel)
            {
                case EdgeChannel.Angle: return "an angle must be between -90 and 90 degrees (exclusive); clamped to ±89";
                case EdgeChannel.Scale: return "a scale cannot be negative; clamped to 0";
                case EdgeChannel.Alpha: return "an opacity must be between 0 and 1; clamped";
                default: return "a brightness must be between 0 and 1; clamped";
            }
        }

        private static string Example(EdgeChannel channel)
        {
            switch (channel)
            {
                case EdgeChannel.Angle: return "45,60";
                case EdgeChannel.Scale: return "0.84,0.78";
                default: return "0.9,0.7";
            }
        }
    }
}
