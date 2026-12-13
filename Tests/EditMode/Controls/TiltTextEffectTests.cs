using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using TMPro;
using UnityEngine;

namespace PromptUGUI.Tests.EditMode.Controls
{
    // Spec 2026-12-13-carousel-tilt §7.4: a TMP text on a tilted card — TMP ignores mesh modifiers, so the effect
    // rewrites its vertex data and uploads it with UpdateVertexData.
    public class TiltTextEffectTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const float D = 960f;

        private RectTransform _card;
        private TMP_Text _tmp;
        private TiltTextEffect _fx;

        private void Open(string text, string extra = "")
        {
            var xml = $@"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='S'>
  <Frame id='card' size='240x320'>
    <Text id='t' anchor='top-left' size='200x60' margin='30,_,_,10' {extra}>{text}</Text>
  </Frame>
</Screen></PromptUGUI>";
            UI.LoadDocument("t", xml);
            var screen = UI.Open("S");
            _card = screen.Get<Frame>("card").RectTransform;
            _tmp = screen.Get<Text>("t").GameObject.GetComponent<TMP_Text>();
            _tmp.ForceMeshUpdate();
            _fx = _tmp.gameObject.AddComponent<TiltTextEffect>();
            _fx.Bind(_card);
        }

        private static CardTiltState Tilt(float angle, float dim = 1f)
            => new CardTiltState { Angle = angle, Distance = D, Dim = dim, Cols = 1, Rows = 1 };

        // Where a glyph corner of the untilted text lands on the tilted card — computed through the transforms,
        // independently of the effect's own matrix walk.
        private Vector3 Expected(Vector3 local, float angle)
        {
            var rad = angle * Mathf.Deg2Rad;
            var cardPoint = (Vector2)_card.InverseTransformPoint(_tmp.transform.TransformPoint(local));
            var q = CarouselTiltMath.Project(cardPoint - _card.rect.center, Mathf.Sin(rad), Mathf.Cos(rad), D) + _card.rect.center;
            return _tmp.transform.InverseTransformPoint(_card.TransformPoint(q));
        }

        private void AssertProjected(float angle)
        {
            var info = _tmp.textInfo;
            var checkedOne = false;
            for (var c = 0; c < info.characterCount; c++)
            {
                var ch = info.characterInfo[c];
                if (!ch.isVisible) continue;
                var verts = info.meshInfo[ch.materialReferenceIndex].vertices;
                var e = Expected(ch.vertex_TR.position, angle);
                var a = verts[ch.vertexIndex + 2];
                Assert.AreEqual(e.x, a.x, 0.02f, $"glyph {c} x");
                Assert.AreEqual(e.y, a.y, 0.02f, $"glyph {c} y");
                checkedOne = true;
            }
            Assert.IsTrue(checkedOne, "precondition: the text has visible glyphs");
        }

        [Test]
        public void Tilting_projects_every_glyph()
        {
            Open("Hello tilted world");
            _fx.Push(Tilt(40f));
            AssertProjected(40f);
        }

        [Test]
        public void Changing_the_angle_reprojects_without_regenerating()
        {
            Open("Hello tilted world");
            var generations = 0;
            _tmp.OnPreRenderText += _ => generations++;
            _fx.Push(Tilt(40f));
            _fx.Push(Tilt(25f));
            Assert.AreEqual(0, generations, "a turn is a vertex rewrite, not a new mesh");
            AssertProjected(25f);
        }

        [Test]
        public void A_text_change_comes_out_tilted()
        {
            Open("Hello tilted world");
            _fx.Push(Tilt(40f));
            _tmp.text = "Another, longer line of text";
            _tmp.ForceMeshUpdate();
            AssertProjected(40f);
        }

        [Test]
        public void A_shorter_text_leaves_the_unused_tail_alone()
        {
            Open("A rather long line of text here");
            _fx.Push(Tilt(40f));
            _tmp.text = "Short";
            _tmp.ForceMeshUpdate();
            var info = _tmp.textInfo;
            var mesh = info.meshInfo[0];
            var tail = new Vector3[mesh.vertices.Length - mesh.vertexCount];
            System.Array.Copy(mesh.vertices, mesh.vertexCount, tail, 0, tail.Length);
            _fx.Push(Tilt(30f));
            for (var i = 0; i < tail.Length; i++)
                Assert.AreEqual(tail[i], info.meshInfo[0].vertices[mesh.vertexCount + i],
                    "a reprojection wrote past the vertices TMP is using — old glyphs would come back");
        }

        [Test]
        public void Back_to_flat_restores_the_generated_vertices()
        {
            Open("Hello tilted world");
            _fx.Push(Tilt(40f));
            _fx.Push(CardTiltState.Identity);
            var info = _tmp.textInfo;
            var ch = info.characterInfo[0];
            var a = info.meshInfo[ch.materialReferenceIndex].vertices[ch.vertexIndex + 2];
            Assert.AreEqual(ch.vertex_TR.position.x, a.x, 1e-4f);
            Assert.AreEqual(ch.vertex_TR.position.y, a.y, 1e-4f);
        }

        [Test]
        public void Dim_multiplies_the_vertex_colours_and_flat_restores_them()
        {
            Open("Hello", "color='#C86432'");
            var original = _tmp.textInfo.meshInfo[0].colors32[0];
            _fx.Push(Tilt(0f, 0.5f));
            var dimmed = _tmp.textInfo.meshInfo[0].colors32[0];
            Assert.AreEqual(TiltSpace.Dim(original, 0.5f), dimmed);
            Assert.AreEqual(original.a, dimmed.a, "opacity is not brightness");
            _fx.Push(CardTiltState.Identity);
            Assert.AreEqual(original, _tmp.textInfo.meshInfo[0].colors32[0]);
        }

        [Test]
        public void A_regenerated_text_is_dimmed_again()
        {
            Open("Hello", "color='#C86432'");
            var original = _tmp.textInfo.meshInfo[0].colors32[0];
            _fx.Push(Tilt(30f, 0.5f));
            _tmp.text = "Hullo";
            _tmp.ForceMeshUpdate();
            Assert.AreEqual(TiltSpace.Dim(original, 0.5f), _tmp.textInfo.meshInfo[0].colors32[0]);
            AssertProjected(30f);
        }
    }
}
