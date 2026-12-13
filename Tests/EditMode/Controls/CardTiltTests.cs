using System.Collections.Generic;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PromptUGUI.Tests.EditMode.Controls
{
    // Spec 2026-12-13-carousel-tilt §7.1, §7.3, §7.6–§7.9: what a tilted card hangs on its graphics, and the
    // card-level parts — finding graphics, the hit test, the panel's anti-aliasing margin, going back to flat.
    public class CardTiltTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const string Card =
            "<Frame size='120x80' color='#203040' radius='8'>" +
            "<Image anchor='stretch' margin='4,4,4,4' color='#FFFFFF'/>" +
            "<Text anchor='bottom-stretch' height='20'>Card</Text></Frame>";

        private static Carousel Open(string attrs)
        {
            var xml = $@"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='S'>
  <Carousel id='car' size='600x200' interval='0' fill='false' loop='false' {attrs}>{Card}{Card}{Card}</Carousel>
</Screen></PromptUGUI>";
            UI.LoadDocument("t", xml);
            var car = UI.Open("S").Get<Carousel>("car");
            Canvas.ForceUpdateCanvases();
            return car;
        }

        private static GameObject CardGo(Carousel car, int i) => car.CardAt(i).RectTransform.gameObject;

        private static int IndexOf<T>(GameObject go) where T : Component
        {
            var all = go.GetComponents<Component>();
            for (var i = 0; i < all.Length; i++)
                if (all[i] is T) return i;
            return -1;
        }

        [Test]
        public void A_side_card_dresses_every_graphic()
        {
            var car = Open("edgeAngle='45'");
            Assert.IsNull(CardGo(car, 0).GetComponent<CardTilt>(), "the focus card is flat: nothing added");
            var side = CardGo(car, 1);
            Assert.IsNotNull(side.GetComponent<CardTilt>());

            var graphics = side.GetComponentsInChildren<Graphic>(true);
            Assert.Greater(graphics.Length, 2);
            foreach (var g in graphics)
            {
                if (g is TMP_SubMeshUI)
                {
                    Assert.IsNull(g.GetComponent<TiltMeshEffect>(), "a sub-mesh's geometry is its text's");
                    continue;
                }
                if (g is TMP_Text)
                {
                    Assert.IsNotNull(g.GetComponent<TiltTextEffect>(), g.name);
                    Assert.IsNull(g.GetComponent<TiltMeshEffect>());
                    continue;
                }
                Assert.IsNotNull(g.GetComponent<TiltMeshEffect>(), g.name);
                var tilt = IndexOf<TiltMeshEffect>(g.gameObject);
                Assert.Greater(tilt, IndexOf<GradientTint>(g.gameObject), "a gradient added later must run before the turn");
                Assert.Greater(tilt, IndexOf<RotateFlipEffect>(g.gameObject), "so must a rotation");
            }
        }

        [Test]
        public void A_classic_carousel_adds_nothing()
        {
            var car = Open("edgeScale='0.8' edgeAlpha='0.5' spacing='10'");
            for (var i = 0; i < 3; i++)
                Assert.IsNull(CardGo(car, i).GetComponent<CardTilt>());
            Assert.IsEmpty(car.GameObject.GetComponentsInChildren<TiltMeshEffect>(true));
        }

        [Test]
        public void Dim_alone_dresses_the_card_too()
        {
            var car = Open("edgeDim='0.5'");
            Assert.IsNotNull(CardGo(car, 1).GetComponent<CardTilt>());
            Assert.IsNotNull(CardGo(car, 1).GetComponentInChildren<TiltMeshEffect>(true));
        }

        [Test]
        public void A_graphic_added_later_is_picked_up()
        {
            var car = Open("edgeAngle='45'");
            var extra = new GameObject("Late", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            extra.transform.SetParent(CardGo(car, 1).transform, false);
            Canvas.ForceUpdateCanvases();
            Assert.IsNotNull(extra.GetComponent<TiltMeshEffect>());
        }

        [Test]
        public void A_gradient_applied_later_runs_before_the_turn()
        {
            var car = Open("edgeAngle='45'");
            var image = CardGo(car, 1).GetComponentInChildren<UnityEngine.UI.Image>(true);
            ColorApplier.Apply(image, ColorSpec.Gradient(Color.red, Color.blue));
            Assert.IsTrue(image.GetComponent<GradientTint>().enabled);
            Assert.Less(IndexOf<GradientTint>(image.gameObject), IndexOf<TiltMeshEffect>(image.gameObject));
        }

        [Test]
        public void A_click_outside_the_turned_outline_misses_the_card()
        {
            var car = Open("edgeAngle='45'");
            var card = (RectTransform)CardGo(car, 1).transform;
            var tilt = card.GetComponent<CardTilt>();
            Vector2 Screen(Vector2 local) => RectTransformUtility.WorldToScreenPoint(null, card.TransformPoint(local));
            // Card 1 sits right of the focus and turns its inner (−x) edge away: projected, that edge is at
            // x ≈ −39 of the flat −60, so (−50, 0) is inside the flat rect but off the card as drawn.
            Assert.IsFalse(tilt.IsRaycastLocationValid(Screen(new Vector2(-50f, 0f)), null));
            Assert.IsTrue(tilt.IsRaycastLocationValid(Screen(new Vector2(0f, 0f)), null));
            // Near the outer edge, which came closer and grew: (40, 38) is still on the card as drawn.
            Assert.IsTrue(tilt.IsRaycastLocationValid(Screen(new Vector2(40f, 38f)), null));
        }

        [Test]
        public void A_tilted_panel_reaches_past_its_rect_for_anti_aliasing()
        {
            var car = Open("edgeAngle='45'");
            var flat = CardGo(car, 0).GetComponent<ProceduralPanel>();
            var side = CardGo(car, 1).GetComponent<ProceduralPanel>();
            Assert.IsNotNull(side, "precondition: the card root is a procedural panel");
            Assert.AreEqual(-60f, MinX(flat), 1e-3f, "flat: the quad is the rect");
            Assert.Less(MinX(side), -60.5f, "tilted: half a pixel of edge needs room outside the rect");
        }

        [Test]
        public void Back_to_flat_restores_everything()
        {
            var car = Open("edgeAngle='0' edgeAngle.big='45'");
            UI.Variants.Set("big", true);
            Canvas.ForceUpdateCanvases();
            var tilt = CardGo(car, 1).GetComponent<CardTilt>();
            Assert.IsNotNull(tilt);
            Assert.IsTrue(tilt.IsWatchingForTests);

            UI.Variants.Set("big", false);
            Canvas.ForceUpdateCanvases();
            Assert.IsFalse(tilt.IsWatchingForTests, "flat again: idle until the next turn");
            Assert.AreEqual(-60f, MinX(CardGo(car, 1).GetComponent<ProceduralPanel>()), 1e-3f);
            foreach (var fx in CardGo(car, 1).GetComponentsInChildren<TiltMeshEffect>(true))
                Assert.IsFalse(fx.NeedsRebuild(CardTiltState.Identity), "every graphic got the flat state");
        }

        private static float MinX(ProceduralPanel panel)
        {
            using var vh = new VertexHelper();
            panel.BuildMeshForTests(vh);
            var min = float.MaxValue;
            var v = new UIVertex();
            for (var i = 0; i < vh.currentVertCount; i++)
            {
                vh.PopulateUIVertex(ref v, i);
                min = Mathf.Min(min, v.position.x);
            }
            return min;
        }
    }
}
