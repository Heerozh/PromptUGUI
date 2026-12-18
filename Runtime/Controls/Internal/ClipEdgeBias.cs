using System.Globalization;
using System.Text.RegularExpressions;
using UnityEngine;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// Which <c>RectMask2D</c> edge this engine's UI/Default draws, told to the library's shaders through the
    /// global <c>_PuguiClipHalfPixelBias</c> (read by <c>PuguiClipCoverage</c> in UI-Clip.cginc), so that a
    /// procedural panel, a blur / glow picture, a linear tint, glass or a <c>&lt;Decor&gt;</c> ends on the same
    /// column as a plain Image under one mask.
    ///
    /// <para>Unity fixed UUM-150815 — "RectMask2D softening the edges of clipped content when its softness is
    /// zero" — in 6000.3.27f1, 6000.6.7f1, 6000.7.0b5 and 7000.0.0a7. That UI/Default moves its coverage ramp
    /// out by its half pixel, so the clip edge itself is half covered, and with no softness it cuts at the
    /// pixel centre instead of fading the last pixel inside the edge. Earlier builds, every 6000.0 among them,
    /// keep the old ramp. A shader cannot tell the builds apart on its own — 6000.7.0b4 and b5 compile with the
    /// same <c>UNITY_VERSION</c> — so the table lives here, and <c>ClipEdgeBiasTests</c> checks it against the
    /// UI/Default source of whichever editor runs the tests: when Unity ports the fix to another stream, that
    /// test names the build to add.</para>
    ///
    /// <para>Unity 7 (7000.0.0b2 checked) no longer spells the ramp out in UI/Default: it calls UnityUI.cginc's
    /// <c>UnityGet2DSoftClipping</c>, which draws the same fixed edge with a softness per side
    /// (<c>RectMask2D.edgeSoftness</c>). The table needs no row for it; UI-Clip.cginc follows the per-side
    /// softness on its own, from <c>_UIMaskSoftness</c>.</para>
    ///
    /// <para>A global rather than a material property: it is a fact about the engine, not about a material.
    /// Published before the first scene loads in a player, and on every domain reload in the editor, so that
    /// Edit-mode canvases and render tests draw the same edge as Play mode.</para>
    /// </summary>
    internal static class ClipEdgeBias
    {
        internal static readonly int HalfPixelBiasId = Shader.PropertyToID("_PuguiClipHalfPixelBias");

        private enum Stage
        {
            Alpha,
            Beta,
            Release,
        }

        private readonly struct Build
        {
            public readonly int Major;
            public readonly int Minor;
            public readonly int Patch;
            public readonly Stage Stage;
            public readonly int Number;

            public Build(int major, int minor, int patch, Stage stage, int number)
            {
                Major = major;
                Minor = minor;
                Patch = patch;
                Stage = stage;
                Number = number;
            }

            public int CompareStream(int major, int minor)
                => Major != major ? Major.CompareTo(major) : Minor.CompareTo(minor);

            public int CompareTo(Build other)
            {
                var c = CompareStream(other.Major, other.Minor);
                if (c != 0) return c;
                if (Patch != other.Patch) return Patch.CompareTo(other.Patch);
                if (Stage != other.Stage) return ((int)Stage).CompareTo((int)other.Stage);
                return Number.CompareTo(other.Number);
            }
        }

        // The first build of each release stream whose UI/Default carries the fix.
        private static readonly Build[] FirstFixed =
        {
            new Build(6000, 3, 27, Stage.Release, 1),
            new Build(6000, 6, 7, Stage.Release, 1),
            new Build(6000, 7, 0, Stage.Beta, 5),
            new Build(7000, 0, 0, Stage.Alpha, 7),
        };

        // "6000.3.27f1", "6000.7.0b11", "2022.3.62f1c1": major.minor.patch, then the stage letter and its
        // number. Whatever follows (a China build's "c1") does not move the edge.
        private static readonly Regex VersionPattern =
            new Regex(@"^(\d+)\.(\d+)\.(\d+)([a-z]?)(\d*)", RegexOptions.CultureInvariant);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
#endif
        private static void Publish()
            => Shader.SetGlobalFloat(HalfPixelBiasId,
                IsHalfPixelBiased(UnityEngine.Application.unityVersion) ? 1f : 0f);

        /// <summary>
        /// Whether the UI/Default of Unity build <paramref name="unityVersion"/> (spelled the way
        /// <c>Application.unityVersion</c> spells it) clips with UUM-150815's half-pixel bias. A version that
        /// cannot be read gets the old edge.
        /// </summary>
        internal static bool IsHalfPixelBiased(string unityVersion)
        {
            if (!TryParse(unityVersion, out var build)) return false;
            foreach (var first in FirstFixed)
                if (build.CompareStream(first.Major, first.Minor) == 0)
                    return build.CompareTo(first) >= 0;
            // An unlisted stream either branched before the fix and never got it (6000.0, 6000.4, 6000.5) or
            // branched after the last stream it had to be ported into, and has it from its first build.
            return build.CompareStream(6000, 7) > 0;
        }

        private static bool TryParse(string unityVersion, out Build build)
        {
            build = default;
            if (string.IsNullOrEmpty(unityVersion)) return false;
            var m = VersionPattern.Match(unityVersion);
            if (!m.Success) return false;
            var stage = m.Groups[4].Value switch
            {
                "a" => Stage.Alpha,
                "b" => Stage.Beta,
                _ => Stage.Release,
            };
            var number = m.Groups[5].Length > 0 ? Parse(m.Groups[5].Value) : 0;
            build = new Build(Parse(m.Groups[1].Value), Parse(m.Groups[2].Value), Parse(m.Groups[3].Value),
                stage, number);
            return true;
        }

        private static int Parse(string digits)
            => int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }
}
