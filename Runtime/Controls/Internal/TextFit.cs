using TMPro;
using UnityEngine;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// What <c>autosize="true"</c> means, for every control that draws a text (spec
    /// 2026-12-23-text-fit): squeeze the glyphs by a tenth at most, then shrink the font to four fifths
    /// at most. Together that takes in a text about 1.39 times too long and still looks like the font it
    /// is set in. What is longer than that is a wording problem; the owner ends it in an ellipsis.
    ///
    /// <para>The order — squeeze, then shrink — is TMP's own and not configurable.</para>
    ///
    /// <para><b>The authored size lives in the control, never in the TMP.</b> A fit writes the size it
    /// landed on back into <c>TMP_Text.fontSize</c>, so reading that as the size to fit from would start
    /// each pass from the result of the last one and shrink the text a little more every time.</para>
    /// </summary>
    internal static class TextFit
    {
        internal const float MinSizeRatio = 0.8f;
        internal const float MaxSqueezePercent = 10f;

        // How far a one-line text may stick out of its box before its height counts, in em. Any line is
        // shorter than this; see Slack.
        private const float LineSlack = 1.5f;

        internal static void On(TMP_Text tmp, float size)
        {
            var min = size * MinSizeRatio;
            if (tmp.enableAutoSizing && tmp.fontSizeMax == size && tmp.fontSizeMin == min
                && tmp.characterWidthAdjustment == MaxSqueezePercent) return;
            // Off while the size is written: with auto-sizing on, TMP's fontSize setter leaves the base
            // size — where every fit starts from — at its old value.
            tmp.enableAutoSizing = false;
            tmp.fontSize = size;
            tmp.fontSizeMin = min;
            tmp.fontSizeMax = size;
            tmp.characterWidthAdjustment = MaxSqueezePercent;
            tmp.enableAutoSizing = true;
        }

        internal static void Off(TMP_Text tmp, float size)
        {
            tmp.enableAutoSizing = false;
            tmp.fontSize = size;
        }

        /// <summary>
        /// The vertical margin (y = top, w = bottom) that makes a one-line text fit by width alone. TMP
        /// also shrinks a text that is too tall, and a box a hair shorter than the line — 8 high around a
        /// 7-point text, set that way to line up baselines — would shrink a text that has all the width it
        /// needs. The slack goes where the alignment does not look (below a top-aligned text, above a
        /// bottom-aligned one, both sides of a centred one), so the text stays exactly where it was.
        /// <para>Only for text that does not wrap: a paragraph is fitted to its height on purpose.</para>
        /// </summary>
        internal static Vector4 Slack(TMP_Text tmp, float size)
        {
            var slack = -size * LineSlack;
            return new Vector4(0f, tmp.verticalAlignment == VerticalAlignmentOptions.Top ? 0f : slack,
                0f, tmp.verticalAlignment == VerticalAlignmentOptions.Bottom ? 0f : slack);
        }

        internal static bool Wraps(TMP_Text tmp) =>
#if UNITY_2023_1_OR_NEWER
            tmp.textWrappingMode != TextWrappingModes.NoWrap;
#else
            tmp.enableWordWrapping;
#endif
    }
}
