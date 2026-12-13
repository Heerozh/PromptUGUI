using System.Collections.Generic;
using NUnit.Framework;
using PromptUGUI.Controls.Internal;
using UnityEngine;
using UnityEngine.UI;

namespace PromptUGUI.Tests.EditMode.Controls
{
    // Spec 2026-12-13-carousel-tilt §7.2, §7.5: the mesh side of a tilted card, driven directly — a card rect, a
    // graphic under it, a hand-built mesh, and the effect's ModifyMesh.
    public class TiltMeshEffectTests
    {
        private GameObject _card;
        private RectTransform _cardRt;
        private RectTransform _graphicRt;
        private TiltMeshEffect _effect;

        private const float W = 240f, H = 320f, D = 960f;

        [SetUp]
        public void SetUp()
        {
            _card = new GameObject("Card", typeof(RectTransform));
            _cardRt = (RectTransform)_card.transform;
            _cardRt.sizeDelta = new Vector2(W, H);
            var g = new GameObject("Graphic", typeof(RectTransform), typeof(Image));
            _graphicRt = (RectTransform)g.transform;
            _graphicRt.SetParent(_cardRt, false);
            _graphicRt.sizeDelta = new Vector2(W, H);
            _effect = g.AddComponent<TiltMeshEffect>();
            _effect.Bind(_cardRt);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_card);

        private static CardTiltState Tilt(float angle, int cols, int rows, float dim = 1f)
            => new CardTiltState { Angle = angle, Distance = D, Dim = dim, Cols = cols, Rows = rows };

        private static UIVertex V(float x, float y, Color32 c, float tag = 0f)
        {
            var v = UIVertex.simpleVert;
            v.position = new Vector3(x, y);
            v.color = c;
            v.uv0 = new Vector4((x + W / 2) / W, (y + H / 2) / H, tag, 0f);
            return v;
        }

        // A quad in uGUI order (BL, TL, TR, BR; triangles 0-1-2, 2-3-0).
        private static void Quad(VertexHelper vh, float x0, float y0, float x1, float y1, Color32 c, float tag = 0f)
        {
            var i = vh.currentVertCount;
            vh.AddVert(V(x0, y0, c, tag));
            vh.AddVert(V(x0, y1, c, tag));
            vh.AddVert(V(x1, y1, c, tag));
            vh.AddVert(V(x1, y0, c, tag));
            vh.AddTriangle(i, i + 1, i + 2);
            vh.AddTriangle(i + 2, i + 3, i);
        }

        private static List<UIVertex> Verts(VertexHelper vh)
        {
            var list = new List<UIVertex>();
            var v = new UIVertex();
            for (var i = 0; i < vh.currentVertCount; i++)
            {
                vh.PopulateUIVertex(ref v, i);
                list.Add(v);
            }
            return list;
        }

        private void Run(VertexHelper vh, CardTiltState state)
        {
            _effect.Push(state);
            _effect.ModifyMesh(vh);
        }

        [Test]
        public void The_identity_leaves_the_mesh_alone()
        {
            using var vh = new VertexHelper();
            Quad(vh, -120f, -160f, 120f, 160f, new Color32(10, 20, 30, 40));
            var before = Verts(vh);
            Run(vh, CardTiltState.Identity);
            var after = Verts(vh);
            Assert.AreEqual(4, after.Count);
            Assert.AreEqual(6, vh.currentIndexCount);
            for (var i = 0; i < 4; i++)
            {
                Assert.AreEqual(before[i].position, after[i].position);
                Assert.AreEqual(before[i].color, after[i].color);
            }
        }

        [Test]
        public void A_quad_is_cut_on_the_card_grid_and_projected()
        {
            using var vh = new VertexHelper();
            Quad(vh, -120f, -160f, 120f, 160f, new Color32(255, 255, 255, 255));
            Run(vh, Tilt(45f, 3, 2));
            var verts = Verts(vh);
            Assert.AreEqual(4 * 3, verts.Count, "(cols+1)×(rows+1) vertices");
            Assert.AreEqual(3 * 2 * 6, vh.currentIndexCount, "two triangles a cell");

            float NearTop = float.MinValue, NearBottom = float.MaxValue, FarTop = float.MinValue, FarBottom = float.MaxValue;
            float maxX = float.MinValue, minX = float.MaxValue;
            foreach (var v in verts) { maxX = Mathf.Max(maxX, v.position.x); minX = Mathf.Min(minX, v.position.x); }
            foreach (var v in verts)
            {
                if (Mathf.Abs(v.position.x - maxX) < 0.01f) { NearTop = Mathf.Max(NearTop, v.position.y); NearBottom = Mathf.Min(NearBottom, v.position.y); }
                if (Mathf.Abs(v.position.x - minX) < 0.01f) { FarTop = Mathf.Max(FarTop, v.position.y); FarBottom = Mathf.Min(FarBottom, v.position.y); }
            }
            Assert.Greater(NearTop - NearBottom, FarTop - FarBottom, "positive angle: the +x edge is nearer, so taller");
            var sin = Mathf.Sin(45f * Mathf.Deg2Rad);
            Assert.AreEqual(160f * D / (D - 120f * sin), NearTop, 0.01f);

            // The top edge stays straight: perspective maps lines to lines.
            var top = verts.FindAll(v => v.uv0.y > 0.999f);
            Assert.AreEqual(4, top.Count);
            var a = top[0].position;
            var b = top[top.Count - 1].position;
            foreach (var v in top)
            {
                var p = v.position;
                var cross = (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);
                Assert.AreEqual(0f, cross, 0.05f, "a vertex of the top edge strays from the line");
            }
        }

        [Test]
        public void Neighbouring_slices_share_their_edge_vertices()
        {
            // A nine-slice: the left-middle and centre slices meet at x = −100; both are cut at the same card rows,
            // so no vertex of one sits in the middle of the other's edge (no T-junction to crack open).
            using var vh = new VertexHelper();
            var white = new Color32(255, 255, 255, 255);
            float[] xs = { -120f, -100f, 100f, 120f };
            float[] ys = { -160f, -140f, 140f, 160f };
            var tag = 0;
            for (var j = 0; j < 3; j++)
                for (var i = 0; i < 3; i++)
                    Quad(vh, xs[i], ys[j], xs[i + 1], ys[j + 1], white, tag++);
            Run(vh, Tilt(40f, 4, 5));
            var verts = Verts(vh);

            // Tag 3 = left-middle slice, tag 4 = centre slice; their shared edge x = −100 has uv0.x = 20/240.
            var left = new List<float>();
            var centre = new List<float>();
            foreach (var v in verts)
            {
                if (Mathf.Abs(v.uv0.x - 20f / W) > 1e-4f) continue;
                if (Mathf.Abs(v.uv0.z - 3f) < 0.01f) left.Add(v.position.y);
                if (Mathf.Abs(v.uv0.z - 4f) < 0.01f) centre.Add(v.position.y);
            }
            left.Sort();
            centre.Sort();
            Assert.Greater(left.Count, 2, "the shared edge was cut by the grid rows");
            Assert.AreEqual(left.Count, centre.Count);
            for (var k = 0; k < left.Count; k++) Assert.AreEqual(left[k], centre[k], 0.001f);
        }

        [Test]
        public void A_mesh_that_is_not_quads_is_still_projected()
        {
            using var vh = new VertexHelper();
            var white = new Color32(255, 255, 255, 255);
            vh.AddVert(V(-120f, -160f, white));
            vh.AddVert(V(120f, 160f, white));
            vh.AddVert(V(120f, -160f, white));
            vh.AddTriangle(0, 1, 2);
            Run(vh, Tilt(45f, 3, 2));
            var verts = Verts(vh);
            Assert.Greater(verts.Count, 3, "cut along the grid lines that cross it");
            var sin = Mathf.Sin(45f * Mathf.Deg2Rad);
            var expectedTop = 160f * D / (D - 120f * sin);
            var maxY = float.MinValue;
            foreach (var v in verts) maxY = Mathf.Max(maxY, v.position.y);
            Assert.AreEqual(expectedTop, maxY, 0.01f);
        }

        [Test]
        public void Dim_scales_rgb_and_keeps_alpha()
        {
            using var vh = new VertexHelper();
            Quad(vh, -120f, -160f, 120f, 160f, new Color32(200, 100, 50, 77));
            Run(vh, new CardTiltState { Distance = D, Dim = 0.5f, Cols = 1, Rows = 1 });
            var verts = Verts(vh);
            Assert.AreEqual(4, verts.Count, "flat: nothing to cut");
            Assert.AreEqual(new Color32(100, 50, 25, 77), verts[0].color);
        }

        [Test]
        public void A_graphic_placed_inside_the_card_projects_in_card_space()
        {
            _graphicRt.localPosition = new Vector3(50f, 20f, 0f);
            _graphicRt.localScale = new Vector3(0.5f, 0.5f, 1f);
            using var vh = new VertexHelper();
            Quad(vh, -20f, -20f, 20f, 20f, new Color32(255, 255, 255, 255));
            Run(vh, Tilt(30f, 1, 1));
            var verts = Verts(vh);
            var sin = Mathf.Sin(30f * Mathf.Deg2Rad);
            var cos = Mathf.Cos(30f * Mathf.Deg2Rad);
            // The TR corner sits at card (60, 30); projected there, then brought back into the graphic's space.
            var card = CarouselTiltMath.Project(new Vector2(60f, 30f), sin, cos, D);
            var expected = new Vector2((card.x - 50f) / 0.5f, (card.y - 20f) / 0.5f);
            var found = false;
            foreach (var v in verts)
                if (Vector2.Distance(v.position, expected) < 0.01f) found = true;
            Assert.IsTrue(found, $"no vertex at {expected}");
        }

        [Test]
        public void Push_dirties_only_on_a_change()
        {
            using var vh = new VertexHelper();
            Quad(vh, -120f, -160f, 120f, 160f, new Color32(255, 255, 255, 255));
            Run(vh, Tilt(45f, 3, 2));
            Assert.IsFalse(_effect.NeedsRebuild(Tilt(45f, 3, 2)), "same state, same place");
            Assert.IsTrue(_effect.NeedsRebuild(Tilt(44f, 3, 2)));
            _graphicRt.localPosition = new Vector3(3f, 0f, 0f);
            Assert.IsTrue(_effect.NeedsRebuild(Tilt(45f, 3, 2)), "moved inside the card");
        }
    }
}
