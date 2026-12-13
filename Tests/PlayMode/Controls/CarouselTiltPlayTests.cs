using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;

namespace PromptUGUI.Tests.PlayMode.Controls
{
    // Spec 2026-12-13-carousel-tilt §7.7: in the real player loop, every frame of a page turn draws the state the
    // carousel decided for that frame — the cards move in Update, the effects follow before the canvases rebuild.
    public class CarouselTiltPlayTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const string Card =
            "<Frame size='160x120' color='#203040' radius='8'>" +
            "<Image anchor='stretch' margin='6,6,30,6' color='#FFFFFF'/>" +
            "<Text anchor='bottom-stretch' height='24' align='center'>A card title</Text></Frame>";

        private static Carousel Open()
        {
            var xml = $@"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='S'>
  <Carousel id='car' size='900x300' interval='0' fill='false' loop='false' transition='0.5'
            edgeAngle='45,60' edgeScale='0.85,0.75' edgeDim='0.9,0.7' gap='20'>{Card}{Card}{Card}{Card}</Carousel>
</Screen></PromptUGUI>";
            UI.LoadDocument("t", xml);
            return UI.Open("S").Get<Carousel>("car");
        }

        [UnityTest]
        public IEnumerator Every_frame_of_a_turn_draws_that_frames_state()
        {
            var car = Open();
            yield return new WaitForEndOfFrame();
            car.GoTo(2);

            var frames = 0;
            var stale = new List<string>();
            var angles = new List<float>();
            var start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < 0.8f)
            {
                yield return new WaitForEndOfFrame();
                frames++;
                for (var i = 0; i < car.Count; i++)
                {
                    var card = car.CardAt(i).RectTransform;
                    var tilt = card.GetComponent<CardTilt>();
                    if (tilt == null) continue;
                    foreach (var fx in card.GetComponentsInChildren<TiltMeshEffect>())
                        if (fx.isActiveAndEnabled && fx.NeedsRebuild(tilt.State))
                            stale.Add($"frame {frames}: {fx.name} on card {i}");
                    foreach (var text in card.GetComponentsInChildren<TMP_Text>())
                        if (!TextShows(text, card, tilt.State))
                            stale.Add($"frame {frames}: text on card {i}");
                }
                var one = car.CardAt(1).RectTransform.GetComponent<CardTilt>();
                angles.Add(one != null ? one.State.Angle : 0f);
            }

            Assert.Greater(frames, 5, "precondition: the turn spanned several frames");
            Assert.IsEmpty(stale, string.Join("\n", stale));
            // Card 1 goes from right of the focus (+45) to left of it (−45) through 0, never back.
            for (var k = 1; k < angles.Count; k++)
                Assert.LessOrEqual(angles[k], angles[k - 1] + 1e-3f, $"frame {k}: the angle went back");
            Assert.AreEqual(-45f, angles[angles.Count - 1], 0.01f);
            Assert.AreEqual(2, car.Current);
        }

        // The text's first visible glyph sits where the card's current turn puts it.
        private static bool TextShows(TMP_Text text, RectTransform card, CardTiltState state)
        {
            var info = text.textInfo;
            for (var c = 0; c < info.characterCount; c++)
            {
                var ch = info.characterInfo[c];
                if (!ch.isVisible) continue;
                var local = ch.vertex_TR.position;
                Vector3 expected = local;
                if (state.IsTilted)
                {
                    var rad = state.Angle * Mathf.Deg2Rad;
                    var cardPoint = (Vector2)card.InverseTransformPoint(text.transform.TransformPoint(local));
                    var q = CarouselTiltMath.Project(cardPoint - card.rect.center, Mathf.Sin(rad), Mathf.Cos(rad), state.Distance)
                            + card.rect.center;
                    expected = text.transform.InverseTransformPoint(card.TransformPoint(q));
                }
                var actual = info.meshInfo[ch.materialReferenceIndex].vertices[ch.vertexIndex + 2];
                return Mathf.Abs(actual.x - expected.x) < 0.05f && Mathf.Abs(actual.y - expected.y) < 0.05f;
            }
            return true;
        }
    }
}
