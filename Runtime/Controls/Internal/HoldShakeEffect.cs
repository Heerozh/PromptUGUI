using UnityEngine;
using UnityEngine.UI;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// The background half of a <c>&lt;Btn holdShake&gt;</c> (spec 2026-12-13-btn-hold §8.3, HOLD-D19): moves a graphic's
    /// vertices by the shake offset while the content holder moves by the same amount. The button's RectTransform — and
    /// with it the hit area the input module raycasts every frame — stays where it is, so a shake never makes the pointer
    /// "slide off".
    ///
    /// <para>The offset is given in the button's space (design pixels, like <c>pressedOffset</c>) and turned into the
    /// graphic's own here. Zero costs nothing but the call. Added after the flip and gradient slots (TILT-D14), so it moves
    /// the mesh as finally drawn.</para>
    /// </summary>
    [DisallowMultipleComponent]
    internal sealed class HoldShakeEffect : BaseMeshEffect
    {
        // Two incommensurate frequencies in the 20–30 Hz band a hand reads as a tremble, the second a little out of phase.
        private const float FrequencyX = 23f;
        private const float FrequencyY = 29f;
        private const float PhaseY = 1.1f;

        private RectTransform _space;
        private Vector2 _offset;

        /// <summary>The current offset, in the button's space.</summary>
        internal Vector2 Offset => _offset;

        /// <summary>
        /// The shake at <paramref name="seconds"/> into a round at <paramref name="progress"/>: <c>amplitude · p²</c> times a
        /// pair of sines — growing as the hold fills, zero at rest. A pure function: a test replays it exactly.
        /// </summary>
        internal static Vector2 OffsetAt(float amplitude, float progress, float seconds)
        {
            if (!(amplitude > 0f) || !(progress > 0f)) return Vector2.zero;
            var a = amplitude * progress * progress;
            const float tau = 2f * Mathf.PI;
            return new Vector2(a * Mathf.Sin(tau * FrequencyX * seconds),
                               a * Mathf.Sin(tau * FrequencyY * seconds + PhaseY));
        }

        /// <summary>Moves the mesh by <paramref name="offset"/> of <paramref name="space"/> (the button).</summary>
        internal void SetOffset(RectTransform space, Vector2 offset)
        {
            _space = space;
            if (_offset == offset) return;
            _offset = offset;
            if (graphic != null) graphic.SetVerticesDirty();
        }

        public override void ModifyMesh(VertexHelper vh)
        {
            if (!IsActive() || _offset == Vector2.zero || graphic == null) return;
            var d = ToLocal(_offset);
            var v = new UIVertex();
            for (var i = 0; i < vh.currentVertCount; i++)
            {
                vh.PopulateUIVertex(ref v, i);
                v.position += new Vector3(d.x, d.y, 0f);
                vh.SetUIVertex(v, i);
            }
        }

        private Vector2 ToLocal(Vector2 offset)
        {
            var self = graphic.rectTransform;
            if (_space == null || _space == self) return offset;
            var local = self.InverseTransformVector(_space.TransformVector(offset));
            return new Vector2(local.x, local.y);
        }
    }
}
