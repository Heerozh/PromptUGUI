using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using UnityEngine;

namespace PromptUGUI.Tests.EditMode.Controls
{
    public class CarouselPeekTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private static Carousel Open(string innerXml)
        {
            var xml = $@"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='S'>{innerXml}</Screen></PromptUGUI>";
            UI.LoadDocument("t", xml);
            return UI.Open("S").Get<Carousel>("car");
        }

        private static RectTransform Card(Carousel car, int i)
            => (RectTransform)car.GameObject.transform.Find("Viewport/Strip").GetChild(i);

        // A card that was never faded (nor disabled) has no CanvasGroup: it shows fully opaque.
        private static float AlphaOf(RectTransform card)
        {
            var cg = card.GetComponent<CanvasGroup>();
            return cg == null ? 1f : cg.alpha;
        }

        [Test]
        public void Peek_Honors_Card_Size_Not_Viewport()
        {
            var car = Open("<Carousel id='car' size='200x100' fill='false'>" +
                           "<Frame size='120x80'/><Frame size='120x80'/></Carousel>");
            Assert.AreEqual(120f, Card(car, 0).rect.width, 0.5f, "peek card keeps its own width (not viewport 200)");
            Assert.AreEqual(80f, Card(car, 0).rect.height, 0.5f);
        }

        [Test]
        public void Peek_Stride_Is_CardWidth_Plus_Spacing()
        {
            var car = Open("<Carousel id='car' size='200x100' fill='false' spacing='10'>" +
                           "<Frame size='120x80'/><Frame size='120x80'/><Frame size='120x80'/></Carousel>");
            Assert.AreEqual(0f, Card(car, 0).anchoredPosition.x, 0.5f, "focus card centered at x=0");
            Assert.AreEqual(130f, Card(car, 1).anchoredPosition.x, 0.5f, "neighbour at cardWidth+spacing = 130");
        }

        [Test]
        public void Fill_Mode_Default_Unchanged()
        {
            var car = Open("<Carousel id='car' size='200x100'><Image/><Image/><Image/></Carousel>");
            Assert.AreEqual(200f, Card(car, 0).rect.width, 0.5f, "fill=true (default) still sizes cards to viewport");
            Assert.AreEqual(0f, Card(car, 0).anchoredPosition.x, 0.5f, "focus card centered");
            Assert.AreEqual(200f, Card(car, 1).anchoredPosition.x, 0.5f,
                "fill-mode neighbour at one full viewport (stride==viewport, regression lock)");
        }

        [Test]
        public void Peek_EdgeScale_Shrinks_Neighbours_Focus_Full()
        {
            var car = Open("<Carousel id='car' size='400x100' fill='false' edgeScale='0.8' loop='true'>" +
                           "<Frame size='120x80'/><Frame size='120x80'/><Frame size='120x80'/></Carousel>");
            Assert.AreEqual(1f, Card(car, 0).localScale.x, 0.001f, "focus card (off 0) full scale");
            Assert.AreEqual(0.8f, Card(car, 1).localScale.x, 0.001f, "neighbour (off 1) shrunk to edgeScale");
        }

        [Test]
        public void Peek_EdgeScale_Reapplied_On_GoTo_Self_Resets()
        {
            var car = Open("<Carousel id='car' size='400x100' fill='false' edgeScale='0.8' loop='true'>" +
                           "<Frame size='120x80'/><Frame size='120x80'/><Frame size='120x80'/></Carousel>");
            Assert.AreEqual(0.8f, Card(car, 1).localScale.x, 0.001f, "initially a neighbour");
            car.GoTo(1, animated: false);   // card1 becomes focus
            Assert.AreEqual(1f, Card(car, 1).localScale.x, 0.001f, "scale re-written every Reposition (self-resets to 1)");
        }

        [Test]
        public void Peek_EdgeAlpha_Fades_Neighbours_Via_CanvasGroup()
        {
            var car = Open("<Carousel id='car' size='400x100' fill='false' edgeAlpha='0.4' loop='true'>" +
                           "<Frame size='120x80'/><Frame size='120x80'/><Frame size='120x80'/></Carousel>");
            var cg = Card(car, 1).GetComponent<CanvasGroup>();
            Assert.IsTrue(cg != null, "neighbour gets a CanvasGroup for fading");
            Assert.AreEqual(0.4f, cg.alpha, 0.001f, "neighbour faded to edgeAlpha");
        }

        [Test]
        public void Peek_Focus_Card_Full_Alpha()
        {
            var car = Open("<Carousel id='car' size='400x100' fill='false' edgeAlpha='0.4' loop='true'>" +
                           "<Frame size='120x80'/><Frame size='120x80'/><Frame size='120x80'/></Carousel>");
            Assert.AreEqual(1f, AlphaOf(Card(car, 0)), 0.001f, "focus card fully opaque");
        }

        [Test]
        public void Fill_Mode_EdgeAlpha_Inert_Cards_Full_Alpha()
        {
            // fill=true, no edgeAlpha attr → _edgeAlpha=1f → Lerp(1,1,t)=1 for all t → alpha stays 1
            var car = Open("<Carousel id='car' size='200x100'><Image/><Image/></Carousel>");
            Assert.AreEqual(1f, AlphaOf(Card(car, 0)), 0.001f, "fill-mode focus card alpha is 1 (edgeAlpha inert)");
            Assert.AreEqual(1f, AlphaOf(Card(car, 1)), 0.001f, "fill-mode neighbour card alpha is 1 (edgeAlpha inert)");
        }

        [Test]
        public void Fill_Toggled_Via_Variant_Resets_Scale_And_Alpha()
        {
            var car = Open("<Carousel id='car' size='400x100' fill='false' fill.big='true' " +
                           "edgeScale='0.8' edgeAlpha='0.4' loop='true'>" +
                           "<Frame size='120x80'/><Frame size='120x80'/><Frame size='120x80'/></Carousel>");
            Assert.AreEqual(0.8f, Card(car, 1).localScale.x, 0.001f, "peek: neighbour shrunk");

            UI.Variants.Set("big", true);   // fill -> true -> ReSolve -> Reposition resets

            Assert.AreEqual(1f, Card(car, 1).localScale.x, 0.001f, "fill=true resets card scale to 1");
            var cg = Card(car, 1).GetComponent<CanvasGroup>();
            Assert.IsTrue(cg != null, "card carries a CanvasGroup");
            Assert.AreEqual(1f, cg.alpha, 0.001f, "fill=true resets card alpha to 1");
        }

        // A ReSolve applies the carousel before its cards; each card's own anchor / margin used to land after the
        // carousel had placed it, piling every card on the centre until the next page turn or resize.
        [Test]
        public void Cards_Keep_Their_Places_After_A_Variant_Change()
        {
            var car = Open("<Carousel id='car' size='600x100' fill='false' spacing='10' softness.big='5' loop='false'>" +
                           "<Frame size='120x80'/><Frame size='120x80'/><Frame size='120x80'/></Carousel>");
            UI.Variants.Set("big", true);
            Assert.AreEqual(0f, Card(car, 0).anchoredPosition.x, 0.5f);
            Assert.AreEqual(130f, Card(car, 1).anchoredPosition.x, 0.5f, "a ReSolve must not pile the cards on the centre");
            Assert.AreEqual(260f, Card(car, 2).anchoredPosition.x, 0.5f);
        }

        [Test]
        public void Fill_Cards_Keep_Their_Places_After_A_Variant_Change()
        {
            var car = Open("<Carousel id='car' size='200x100' softness.big='5' loop='false'><Image/><Image/></Carousel>");
            UI.Variants.Set("big", true);
            Assert.AreEqual(200f, Card(car, 1).anchoredPosition.x, 0.5f);
            Assert.AreEqual(200f, Card(car, 1).rect.width, 0.5f, "still one viewport wide");
        }

        [Test]
        public void Resize_Does_Not_Duplicate_CanvasGroup()
        {
            var car = Open("<Carousel id='car' size='400x100' fill='false' edgeAlpha='0.4' loop='true'>" +
                           "<Frame size='120x80'/><Frame size='120x80'/><Frame size='120x80'/></Carousel>");
            var card1 = (RectTransform)car.GameObject.transform.Find("Viewport/Strip").GetChild(1);
            var view = car.GameObject.GetComponent<CarouselView>();
            view.InvokeRectChangedForTests();
            view.InvokeRectChangedForTests();
            Assert.AreEqual(1, card1.GetComponents<CanvasGroup>().Length, "no duplicate CanvasGroup across reflows");
        }

        [Test]
        public void Softness_Sets_Viewport_RectMask2D_Softness_X()
        {
            var car = Open("<Carousel id='car' size='400x100' fill='false' softness='120'>" +
                           "<Frame size='120x80'/><Frame size='120x80'/></Carousel>");
            var mask = car.GameObject.transform.Find("Viewport")
                .GetComponent<UnityEngine.UI.RectMask2D>();
            Assert.IsNotNull(mask, "viewport carries the RectMask2D");
#if UNITY_7000_0_OR_NEWER
            var edges = mask.edgeSoftness;   // x left, y bottom, z right, w top
            Assert.AreEqual(120f, edges.x, "softness attr fades the left edge");
            Assert.AreEqual(120f, edges.z, "softness attr fades the right edge");
            Assert.AreEqual(0f, edges.y, "bottom edge stays sharp (edges fade left/right only)");
            Assert.AreEqual(0f, edges.w, "top edge stays sharp (edges fade left/right only)");
#else
            Assert.AreEqual(120, mask.softness.x, "softness attr drives horizontal edge-fade (softness.x)");
            Assert.AreEqual(0, mask.softness.y, "vertical softness stays 0 (edges fade left/right only)");
#endif
        }
    }
}
