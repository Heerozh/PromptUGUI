using System.Linq;
using NUnit.Framework;
using PromptUGUI.Lint;
using PromptUGUI.Parser;

namespace PromptUGUI.Tests.EditMode.Lint
{
    public class CarouselRulesTests
    {
        private static PromptUGUI.IR.UIDocument Doc(string inner)
            => UIDocumentParser.Parse($@"<?xml version='1.0'?>
<PromptUGUI version='1'><Screen name='S'>{inner}</Screen></PromptUGUI>");

        // ── tilted cards (spec 2026-12-13-carousel-tilt §9) ──────────────────────────────────

        private static System.Collections.Generic.List<PromptUGUI.Lint.LintIssue> Lint(string inner, string templates = "")
            => IRWalker.Walk(UIDocumentParser.Parse($@"<?xml version='1.0'?>
<PromptUGUI version='1'>{templates}<Screen name='S'>{inner}</Screen></PromptUGUI>")).ToList();

        [TestCase("edgeAngle='95'")]
        [TestCase("edgeAngle='45,a'")]
        [TestCase("edgeScale='-0.2'")]
        [TestCase("edgeAlpha='1.5'")]
        [TestCase("edgeDim='0.9,,0.7'")]
        [TestCase("edgePerspective='0.4'")]
        [TestCase("edgeAngle.portrait='120'")]
        public void A_bad_edge_value_is_reported(string attr)
        {
            var issues = Lint($"<Carousel fill='false' {attr}><Image/></Carousel>");
            Assert.That(issues.Any(i => i.Code == CarouselRules.EdgeValueCode), string.Join("\n", issues.Select(i => i.Message)));
        }

        [Test]
        public void A_variant_edge_value_names_its_variant()
        {
            var issues = Lint("<Carousel fill='false' edgeAngle.portrait='120'><Image/></Carousel>");
            StringAssert.Contains("edgeAngle.portrait", issues.First(i => i.Code == CarouselRules.EdgeValueCode).Message);
        }

        [Test]
        public void Good_edge_values_are_quiet()
        {
            var issues = Lint("<Carousel fill='false' edgeAngle='45,60' edgeScale='0.84,0.78' edgeAlpha='1' " +
                              "edgeDim='0.9,0.7' edgePerspective='4' gap='-12'><Image/></Carousel>");
            Assert.IsFalse(issues.Any(i => i.Code == CarouselRules.EdgeValueCode || i.Code == CarouselRules.GapSpacingCode));
        }

        [Test]
        public void Gap_and_spacing_together_are_reported()
        {
            var issues = Lint("<Carousel fill='false' gap='24' spacing='10'><Image/></Carousel>");
            Assert.That(issues.Any(i => i.Code == CarouselRules.GapSpacingCode));
        }

        [TestCase("<Frame anchor='stretch' mask='rect'/>")]
        [TestCase("<ScrollList anchor='stretch'/>")]
        [TestCase("<Markdown anchor='stretch'/>")]
        [TestCase("<InputField anchor='stretch'/>")]
        [TestCase("<Animation on='open' reveal='y' duration='0.2s'><VStack width='stretch'><Text>Hi</Text></VStack></Animation>")]
        public void A_rect_clip_on_a_turning_card_is_reported(string clip)
        {
            var issues = Lint($"<Carousel fill='false' edgeAngle='45'><Frame size='100x100'>{clip}</Frame></Carousel>");
            Assert.That(issues.Any(i => i.Code == CarouselRules.TiltClipCode), string.Join("\n", issues.Select(i => i.Message)));
        }

        [TestCase("fill='false' edgeAngle='45'", "<Frame anchor='stretch' radius='8' mask='self'/>")]
        [TestCase("fill='false' edgeAngle='0'", "<Frame anchor='stretch' mask='rect'/>")]
        [TestCase("edgeAngle='45'", "<Frame anchor='stretch' mask='rect'/>")]
        public void A_clip_that_turns_or_a_card_that_does_not_is_quiet(string carousel, string clip)
        {
            var issues = Lint($"<Carousel {carousel}><Frame size='100x100'>{clip}</Frame></Carousel>");
            Assert.IsFalse(issues.Any(i => i.Code == CarouselRules.TiltClipCode));
        }

        [Test]
        public void A_variant_only_edge_attribute_needs_no_base()
        {
            // The carousel resets these at the start of every attribute pass (TILT-D20): a value only a variant
            // declared goes away with the variant, so PUI-VARIANT-NO-BASE has nothing to warn about.
            var issues = Lint("<Carousel fill='false' edgeAngle.big='45' edgeScale.big='0.8' edgeAlpha.big='0.6' " +
                              "edgeDim.big='0.7' edgePerspective.big='3' gap.big='20'><Image/></Carousel>");
            Assert.IsFalse(issues.Any(i => i.Code == VariantBaseRules.NoBaseCode),
                string.Join("\n", issues.Select(i => i.Message)));
            issues = Lint("<Carousel fill='false' softness.big='40'><Image/></Carousel>");
            Assert.That(issues.Any(i => i.Code == VariantBaseRules.NoBaseCode), "other carousel attributes still latch");
        }

        [Test]
        public void A_rect_clip_in_the_item_template_is_reported()
        {
            var issues = Lint("<Carousel fill='false' edgeAngle.big='30' itemTemplate='Card'/>",
                              "<Template name='Card'><Frame size='100x100'><ScrollList anchor='stretch'/></Frame></Template>");
            Assert.That(issues.Any(i => i.Code == CarouselRules.TiltClipCode));
        }

        [Test]
        public void Card_With_Size_Triggers_CardSize()
        {
            var issues = IRWalker.Walk(Doc("<Carousel><Image width='50'/></Carousel>")).ToList();
            Assert.That(issues.Any(i => i.Code == CarouselRules.CardSizeCode));
        }

        [Test]
        public void Card_With_Anchor_Triggers_LayoutAnchor()
        {
            var issues = IRWalker.Walk(Doc("<Carousel><Image anchor='center'/></Carousel>")).ToList();
            Assert.That(issues.Any(i => i.Code == LayoutGroupChildRules.AnchorCode),
                "anchor on card handled by existing layout-group rule");
        }

        [Test]
        public void Bad_Dots_Anchor_Triggers_DotsAnchor()
        {
            var issues = IRWalker.Walk(Doc("<Carousel dots='diagonal'><Image/></Carousel>")).ToList();
            Assert.That(issues.Any(i => i.Code == CarouselRules.DotsAnchorCode));
        }

        [Test]
        public void Empty_Dots_Does_Not_Trigger_DotsAnchor()
        {
            var issues = IRWalker.Walk(Doc("<Carousel dots=''><Image/></Carousel>")).ToList();
            Assert.IsFalse(issues.Any(i => i.Code == CarouselRules.DotsAnchorCode));
        }

        [Test]
        public void Card_Size_And_Anchor_Not_Double_Reported_On_Same_Attribute()
        {
            // anchor 只由 PUI-LAYOUT-ANCHOR 报；size 只由 PUI-CAROUSEL-CARD-SIZE 报。
            var issues = IRWalker.Walk(Doc("<Carousel><Image anchor='center'/></Carousel>")).ToList();
            Assert.IsFalse(issues.Any(i => i.Code == CarouselRules.CardSizeCode),
                "anchor must NOT trigger the size rule");
        }

        [Test]
        public void Peek_Card_With_Size_Does_Not_Trigger_CardSize()
        {
            var issues = IRWalker.Walk(Doc("<Carousel fill='false'><Frame width='120'/></Carousel>")).ToList();
            Assert.IsFalse(issues.Any(i => i.Code == CarouselRules.CardSizeCode),
                "fill=false allows a card to declare its own size");
        }

        [Test]
        public void Peek_Bare_Container_Card_Triggers_PeekNoSize()
        {
            var issues = IRWalker.Walk(Doc("<Carousel fill='false'><Frame/></Carousel>")).ToList();
            Assert.That(issues.Any(i => i.Code == CarouselRules.PeekNoSizeCode),
                "bare Frame in peek mode has no resolvable size -> warning");
        }

        [Test]
        public void Peek_Image_Card_Without_Size_Does_Not_Trigger_PeekNoSize()
        {
            var issues = IRWalker.Walk(Doc("<Carousel fill='false'><Image/></Carousel>")).ToList();
            Assert.IsFalse(issues.Any(i => i.Code == CarouselRules.PeekNoSizeCode),
                "Image carries a native (sprite) size -> not flagged");
        }

        // 守护整套 no-native-size 容器集合：只测 Frame 时，集合里漏掉 VStack/HStack/Grid 的回归
        // 不会被前面的测试抓到。
        [TestCase("VStack")]
        [TestCase("HStack")]
        [TestCase("Grid")]
        public void Peek_Bare_NoNativeSize_Container_Triggers_PeekNoSize(string tag)
        {
            var issues = IRWalker.Walk(Doc($"<Carousel fill='false'><{tag}/></Carousel>")).ToList();
            Assert.That(issues.Any(i => i.Code == CarouselRules.PeekNoSizeCode),
                $"<{tag}> in peek mode has no native size -> warning");
        }

        [Test]
        public void Peek_Card_With_Only_Height_Does_Not_Trigger_PeekNoSize()
        {
            var issues = IRWalker.Walk(Doc("<Carousel fill='false'><Frame height='80'/></Carousel>")).ToList();
            Assert.IsFalse(issues.Any(i => i.Code == CarouselRules.PeekNoSizeCode),
                "height alone counts as a declared size");
        }

        [Test]
        public void Fill_Mode_Card_With_Size_Still_Triggers_CardSize()
        {
            var issues = IRWalker.Walk(Doc("<Carousel><Image width='50'/></Carousel>")).ToList();
            Assert.That(issues.Any(i => i.Code == CarouselRules.CardSizeCode),
                "default fill=true keeps the v1 card-size error");
        }
    }
}
