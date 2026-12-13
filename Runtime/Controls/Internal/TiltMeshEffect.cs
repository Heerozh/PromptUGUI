using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.UI;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// The mesh side of a tilted carousel card (spec 2026-12-13-carousel-tilt §7.2, §7.5): cuts the graphic's
    /// mesh on the card's grid, moves every vertex where the turned card puts it, and multiplies its colour by
    /// the card's brightness. Runs last in the graphic's modifier chain — <see cref="CardTilt"/> reserves the
    /// slots of the modifiers this package adds later (TILT-D14).
    ///
    /// <para>The grid lives in card space, shared by every graphic of the card, so the slices of one image cut
    /// at the same lines and no vertex of one sits in the middle of its neighbour's edge. Quads (what uGUI images
    /// and procedural panels are made of) are split straight into grid cells; any other mesh is cut triangle
    /// by triangle (TILT-D13).</para>
    /// </summary>
    [NoAutoStaticsCleanup]
    [DisallowMultipleComponent]
    internal sealed class TiltMeshEffect : BaseMeshEffect
    {
        private RectTransform _card;
        private CardTiltState _state = CardTiltState.Identity;
        private CardTiltState _builtState = CardTiltState.Identity;
        private Matrix4x4 _builtMatrix = Matrix4x4.identity;
        private bool _built;

        // Scratch, shared by every effect: ModifyMesh runs on the main thread, one graphic at a time.
        private static readonly List<UIVertex> s_tris = new List<UIVertex>(512);
        private static readonly List<UIVertex> s_cut = new List<UIVertex>(512);
        private static readonly List<UIVertex> s_quads = new List<UIVertex>(64);
        private static readonly List<float> s_us = new List<float>(64);
        private static readonly List<float> s_vs = new List<float>(64);

        /// <summary>The card this graphic belongs to: the space the grid and the turn are defined in.</summary>
        internal void Bind(RectTransform card) => _card = card;

        internal RectTransform Card => _card;

        /// <summary>This frame's state for the card; the graphic rebuilds only when it — or the graphic's place in the card — changed.</summary>
        internal void Push(in CardTiltState state)
        {
            _state = state;
            if (graphic != null && isActiveAndEnabled && NeedsRebuild(state)) graphic.SetVerticesDirty();
        }

        /// <summary>Whether the last mesh was built for another state, or from another place in the card.</summary>
        internal bool NeedsRebuild(in CardTiltState state)
        {
            if (!_built || !state.Same(_builtState)) return true;
            // An identity mesh is the graphic's own: where it sits in the card does not matter.
            if (state.IsIdentity) return false;
            return !TryToCard(out var m) || !SameMatrix(m, _builtMatrix);
        }

        protected override void OnEnable()
        {
            _built = false;
            base.OnEnable();
        }

        public override void ModifyMesh(VertexHelper vh)
        {
            if (!IsActive()) return;
            var state = _state;
            var inCard = TryToCard(out var toCard);
            _builtState = state;
            _builtMatrix = toCard;
            _built = true;
            if (!inCard || state.IsIdentity || vh.currentVertCount == 0) return;

            if (!state.IsTilted)
            {
                DimInPlace(vh, state.Dim);
                return;
            }
            if (!TryInvert(toCard, out var toLocal)) return;

            var rect = _card.rect;
            var rad = state.Angle * Mathf.Deg2Rad;
            var p = new Projector
            {
                ToCard = toCard,
                ToLocal = toLocal,
                Centre = rect.center,
                Sin = Mathf.Sin(rad),
                Cos = Mathf.Cos(rad),
                Distance = Mathf.Max(1e-3f, state.Distance),
                Dim = state.Dim,
            };
            var cols = Mathf.Max(1, state.Cols);
            var rows = Mathf.Max(1, state.Rows);
            var stepX = rect.width / cols;
            var stepY = rect.height / rows;

            if ((cols > 1 || rows > 1) && TryQuadGrid(vh, p, rect, stepX, stepY, cols > 1, rows > 1)) return;

            s_tris.Clear();
            vh.GetUIVertexStream(s_tris);
            if (cols > 1) Cut(s_tris, toCard, 0, rect.xMin, stepX);
            if (rows > 1) Cut(s_tris, toCard, 1, rect.yMin, stepY);
            for (var i = 0; i < s_tris.Count; i++)
            {
                var v = s_tris[i];
                p.Apply(ref v);
                s_tris[i] = v;
            }
            vh.Clear();
            vh.AddUIVertexTriangleStream(s_tris);
            s_tris.Clear();
        }

        private struct Projector
        {
            public Matrix4x4 ToCard;
            public Matrix4x4 ToLocal;
            public Vector2 Centre;
            public float Sin;
            public float Cos;
            public float Distance;
            public float Dim;

            public readonly void Apply(ref UIVertex v)
            {
                var c = Transform2D(ToCard, v.position);
                var q = CarouselTiltMath.Project(c - Centre, Sin, Cos, Distance) + Centre;
                var local = Transform2D(ToLocal, q);
                v.position = new Vector3(local.x, local.y, v.position.z);
                if (Dim < 0.9999f) v.color = DimColor(v.color, Dim);
            }
        }

        // Fast path (TILT-D13): every quad — uGUI order BL, TL, TR, BR — axis-aligned in card space is split at the
        // card grid lines that cross it, with every channel blended bilinearly, and emitted indexed. Anything else
        // (a radial fill, a tight sprite mesh, a turned graphic, a gradient's cut triangles) → false.
        private bool TryQuadGrid(VertexHelper vh, in Projector p, Rect rect, float stepX, float stepY, bool cutX, bool cutY)
        {
            var n = vh.currentVertCount;
            if (n % 4 != 0 || vh.currentIndexCount != n / 4 * 6) return false;
            var m = p.ToCard;
            var scale = Mathf.Abs(m.m00) + Mathf.Abs(m.m11);
            if (Mathf.Abs(m.m01) > 1e-5f * scale || Mathf.Abs(m.m10) > 1e-5f * scale) return false;

            s_quads.Clear();
            var vert = new UIVertex();
            for (var i = 0; i < n; i++)
            {
                vh.PopulateUIVertex(ref vert, i);
                s_quads.Add(vert);
            }
            for (var q = 0; q < n; q += 4)
            {
                var p0 = s_quads[q].position;
                var p1 = s_quads[q + 1].position;
                var p2 = s_quads[q + 2].position;
                var p3 = s_quads[q + 3].position;
                if (Mathf.Abs(p0.x - p1.x) > 1e-3f || Mathf.Abs(p2.x - p3.x) > 1e-3f
                    || Mathf.Abs(p1.y - p2.y) > 1e-3f || Mathf.Abs(p0.y - p3.y) > 1e-3f)
                {
                    s_quads.Clear();
                    return false;
                }
            }

            vh.Clear();
            for (var q = 0; q < n; q += 4)
            {
                var bl = s_quads[q];
                var tl = s_quads[q + 1];
                var tr = s_quads[q + 2];
                var br = s_quads[q + 3];
                var cbl = Transform2D(m, bl.position);
                var ctr = Transform2D(m, tr.position);
                Splits(cbl.x, ctr.x, rect.xMin, stepX, cutX, s_us);
                Splits(cbl.y, ctr.y, rect.yMin, stepY, cutY, s_vs);
                var first = vh.currentVertCount;
                for (var j = 0; j < s_vs.Count; j++)
                {
                    var left = MeshSlicer.Lerp(bl, tl, s_vs[j]);
                    var right = MeshSlicer.Lerp(br, tr, s_vs[j]);
                    for (var i = 0; i < s_us.Count; i++)
                    {
                        var w = MeshSlicer.Lerp(left, right, s_us[i]);
                        p.Apply(ref w);
                        vh.AddVert(w);
                    }
                }
                var cols = s_us.Count;
                for (var j = 0; j + 1 < s_vs.Count; j++)
                {
                    for (var i = 0; i + 1 < cols; i++)
                    {
                        var a0 = first + j * cols + i;
                        var a1 = a0 + cols;
                        vh.AddTriangle(a0, a1, a1 + 1);
                        vh.AddTriangle(a1 + 1, a0 + 1, a0);
                    }
                }
            }
            s_quads.Clear();
            return true;
        }

        // The parameters (0..1 along lo→hi) where the card grid lines start + k·step cross [lo, hi], ends included.
        // The lines continue past the card rect at the same step, for a glow or a child that reaches outside it.
        private static void Splits(float lo, float hi, float start, float step, bool cut, List<float> output)
        {
            output.Clear();
            output.Add(0f);
            var a = Mathf.Min(lo, hi);
            var b = Mathf.Max(lo, hi);
            var len = b - a;
            if (cut && len > 1e-4f && step > 1e-4f)
            {
                var kMin = Mathf.CeilToInt((a - start) / step);
                var kMax = Mathf.FloorToInt((b - start) / step);
                for (var k = kMin; k <= kMax; k++)
                {
                    var c = start + k * step;
                    if (c <= a + 1e-3f || c >= b - 1e-3f) continue;
                    var s = (c - a) / len;
                    output.Add(hi >= lo ? s : 1f - s);
                }
                if (hi < lo) output.Sort();
            }
            output.Add(1f);
        }

        // Cuts a triangle list along the card grid lines of one axis. In the graphic's space the line where the card
        // coordinate `axis` equals c is dot(p.xy, (M[a,0], M[a,1])) + M[a,3] = c.
        private static void Cut(List<UIVertex> tris, in Matrix4x4 m, int axis, float start, float step)
        {
            if (step <= 1e-4f || tris.Count == 0) return;
            var dir = new Vector2(m[axis, 0], m[axis, 1]);
            var len = dir.magnitude;
            if (len < 1e-6f) return;
            var unit = dir / len;
            var off = m[axis, 3];
            var min = float.MaxValue;
            var max = float.MinValue;
            for (var i = 0; i < tris.Count; i++)
            {
                var s = Vector2.Dot(tris[i].position, dir) + off;
                if (s < min) min = s;
                if (s > max) max = s;
            }
            var kMin = Mathf.CeilToInt((min - start) / step);
            var kMax = Mathf.FloorToInt((max - start) / step);
            for (var k = kMin; k <= kMax; k++)
            {
                var c = start + step * k;
                if (c <= min + 1e-3f || c >= max - 1e-3f) continue;
                s_cut.Clear();
                MeshSlicer.SplitAlongLine(tris, unit, (c - off) / len, s_cut);
                tris.Clear();
                tris.AddRange(s_cut);
            }
            s_cut.Clear();
        }

        private static void DimInPlace(VertexHelper vh, float dim)
        {
            var v = new UIVertex();
            for (var i = 0; i < vh.currentVertCount; i++)
            {
                vh.PopulateUIVertex(ref v, i);
                v.color = DimColor(v.color, dim);
                vh.SetUIVertex(v, i);
            }
        }

        internal static Color32 DimColor(Color32 c, float k)
            => new Color32((byte)(c.r * k + 0.5f), (byte)(c.g * k + 0.5f), (byte)(c.b * k + 0.5f), c.a);

        // Graphic space → card space, as the product of the local transforms between them. The card's own transform
        // (the carousel moves and scales it every frame) is not part of it, so the matrix only changes when the
        // graphic moves inside the card.
        private bool TryToCard(out Matrix4x4 m)
        {
            m = Matrix4x4.identity;
            if (_card == null) return false;
            for (var t = transform; t != _card; t = t.parent)
            {
                if (t == null) return false;
                m = Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale) * m;
            }
            return true;
        }

        private static Vector2 Transform2D(in Matrix4x4 m, Vector3 p)
            => new Vector2(m.m00 * p.x + m.m01 * p.y + m.m03, m.m10 * p.x + m.m11 * p.y + m.m13);

        private static Vector2 Transform2D(in Matrix4x4 m, Vector2 p)
            => new Vector2(m.m00 * p.x + m.m01 * p.y + m.m03, m.m10 * p.x + m.m11 * p.y + m.m13);

        // The inverse of the xy part (uGUI meshes are flat): a node scaled to 0 on one axis has no inverse, and
        // nothing of it is visible anyway.
        private static bool TryInvert(in Matrix4x4 m, out Matrix4x4 inv)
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

        private static bool SameMatrix(in Matrix4x4 a, in Matrix4x4 b)
        {
            for (var i = 0; i < 16; i++)
                if (Mathf.Abs(a[i] - b[i]) > 1e-5f) return false;
            return true;
        }
    }
}
