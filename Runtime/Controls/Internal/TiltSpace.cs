using UnityEngine;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// Card space for the tilt effects (spec 2026-12-13-carousel-tilt §7): where a graphic's vertices sit in
    /// the card they belong to, and back. uGUI meshes are flat, so only the xy part of a transform matters.
    /// </summary>
    internal static class TiltSpace
    {
        /// <summary>
        /// Graphic space → card space as the product of the local transforms between them. The card's own transform
        /// (the carousel moves and scales it every frame) is not part of it, so the matrix only changes when the
        /// graphic moves inside the card. False when <paramref name="from"/> is not under <paramref name="card"/>.
        /// </summary>
        public static bool TryToCard(Transform from, RectTransform card, out Matrix4x4 m)
        {
            m = Matrix4x4.identity;
            if (card == null || from == null) return false;
            for (var t = from; t != card; t = t.parent)
            {
                if (t == null) return false;
                m = Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale) * m;
            }
            return true;
        }

        public static Vector2 Apply(in Matrix4x4 m, Vector3 p)
            => new Vector2(m.m00 * p.x + m.m01 * p.y + m.m03, m.m10 * p.x + m.m11 * p.y + m.m13);

        public static Vector2 Apply(in Matrix4x4 m, Vector2 p)
            => new Vector2(m.m00 * p.x + m.m01 * p.y + m.m03, m.m10 * p.x + m.m11 * p.y + m.m13);

        /// <summary>The inverse of the xy part; a node scaled to 0 on an axis has none (and shows nothing).</summary>
        public static bool TryInvert(in Matrix4x4 m, out Matrix4x4 inv)
        {
            inv = Matrix4x4.identity;
            var det = m.m00 * m.m11 - m.m01 * m.m10;
            if (Mathf.Abs(det) < 1e-10f) return false;
            inv.m00 = m.m11 / det;
            inv.m01 = -m.m01 / det;
            inv.m10 = -m.m10 / det;
            inv.m11 = m.m00 / det;
            inv.m03 = -(inv.m00 * m.m03 + inv.m01 * m.m13);
            inv.m13 = -(inv.m10 * m.m03 + inv.m11 * m.m13);
            return true;
        }

        public static bool Same(in Matrix4x4 a, in Matrix4x4 b)
        {
            for (var i = 0; i < 16; i++)
                if (Mathf.Abs(a[i] - b[i]) > 1e-5f) return false;
            return true;
        }

        /// <summary>Where a card-space point lands once the card turns — relative to the card rect's centre.</summary>
        public static Vector2 Project(Vector2 cardPoint, Vector2 centre, float sin, float cos, float distance)
            => CarouselTiltMath.Project(cardPoint - centre, sin, cos, distance) + centre;

        public static Color32 Dim(Color32 c, float k)
            => new Color32((byte)(c.r * k + 0.5f), (byte)(c.g * k + 0.5f), (byte)(c.b * k + 0.5f), c.a);
    }
}
