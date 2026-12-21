using System;
using System.Globalization;

namespace PromptUGUI.Lint
{
    /// <summary>What a <c>hold</c> value asks for (spec 2026-12-13-btn-hold HOLD-D1).</summary>
    public enum HoldValueKind
    {
        /// <summary>Not a hold button: not written, <c>false</c>, <c>none</c> or <c>0</c>.</summary>
        Off,

        /// <summary><c>true</c>: the settings' default duration.</summary>
        Default,

        /// <summary>A duration in seconds, greater than 0.</summary>
        Seconds,
    }

    /// <summary>
    /// The <c>&lt;Btn hold&gt;</c> / <c>holdShake</c> value grammar (spec 2026-12-13-btn-hold HOLD-D1). Pure C#: the runtime setters and
    /// the CLI read a value through the same code, so a value the lint passes is a value the button takes.
    /// </summary>
    public static class HoldSyntax
    {
        public const string ValueCode = "PUI-HOLD-VALUE";

        /// <summary>A <c>longPress</c> value outside the <see cref="TryParse"/> grammar (spec 2026-12-22-btn-long-press LP-D1).</summary>
        public const string LongPressValueCode = "PUI-LONGPRESS-VALUE";

        /// <summary>
        /// Parses a <c>hold</c> value. Blank (not written), <c>false</c>, <c>none</c> and any zero duration are
        /// <see cref="HoldValueKind.Off"/>; <c>true</c> is <see cref="HoldValueKind.Default"/>; a duration in the forms
        /// <c>dragHold</c> takes (<c>0.6</c> / <c>0.6s</c> / <c>600ms</c>) is <see cref="HoldValueKind.Seconds"/>. Anything else —
        /// a negative number, <c>auto</c>, a typo — is false, with <paramref name="kind"/> Off.
        /// </summary>
        public static bool TryParse(string value, out HoldValueKind kind, out float seconds)
        {
            kind = HoldValueKind.Off;
            seconds = 0f;
            if (string.IsNullOrWhiteSpace(value)) return true;
            var v = value.Trim();
            if (v.Equals("false", StringComparison.OrdinalIgnoreCase) || v.Equals("none", StringComparison.OrdinalIgnoreCase))
                return true;
            if (v.Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                kind = HoldValueKind.Default;
                return true;
            }
            if (!ScrollListRules.IsDuration(v, allowAuto: false)) return false;
            var s = ParseSeconds(v);
            if (s > 0f)
            {
                kind = HoldValueKind.Seconds;
                seconds = s;
            }
            return true;
        }

        /// <summary>Parses a <c>holdShake</c> amplitude: a non-negative number of design pixels; blank is 0.</summary>
        public static bool TryParseShake(string value, out float amplitude)
        {
            amplitude = 0f;
            if (string.IsNullOrWhiteSpace(value)) return true;
            if (!float.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
                || float.IsNaN(a) || float.IsInfinity(a) || a < 0f)
                return false;
            amplitude = a;
            return true;
        }

        // A value IsDuration accepted: "600ms", "0.6s" or a bare number of seconds.
        private static float ParseSeconds(string v)
        {
            var scale = 1f;
            if (v.EndsWith("ms", StringComparison.Ordinal))
            {
                v = v.Substring(0, v.Length - 2);
                scale = 0.001f;
            }
            else if (v.EndsWith("s", StringComparison.Ordinal))
            {
                v = v.Substring(0, v.Length - 1);
            }
            return float.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture) * scale;
        }
    }
}
