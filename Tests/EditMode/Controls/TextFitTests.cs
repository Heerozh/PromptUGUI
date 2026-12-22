using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using TMPro;
using UnityEngine;

namespace PromptUGUI.Tests.EditMode.Controls
{
    // autosize= on <Text> and on a <Btn>'s label (spec 2026-12-23-text-fit): squeeze a little, shrink a
    // little, then end in an ellipsis — and never let one fit become the starting point of the next.
    public class TextFitTests
    {
        private const string Long = "Research Production +63/hour";

        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private static IScreen Open(string body)
        {
            UI.LoadDocument("test", $@"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='S'>{body}</Screen></PromptUGUI>");
            return UI.Open("S");
        }

        private static TMP_Text OpenText(string attrs, string text = Long) =>
            Open($"<Text id='t' fontSize='20' {attrs}>{text}</Text>").Get<Text>("t").TmpComponent;

        private static TMP_Text LabelOf(Btn btn) => btn.GameObject.GetComponentInChildren<TMP_Text>(true);

        private static float NaturalWidth(string text)
        {
            var w = OpenText("wrap='false'", text).GetPreferredValues(text).x;
            UI.ResetForTests();
            return w;
        }

        private static string Width(float w) =>
            "width='" + w.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "' height='40'";

        // ───── <Text> ─────

        [Test]
        public void Autosize_ShrinksToFourFifths_AndSqueezesATenthAtMost()
        {
            var tmp = OpenText("autosize='true'");
            Assert.IsTrue(tmp.enableAutoSizing);
            Assert.AreEqual(20f, tmp.fontSizeMax);
            Assert.AreEqual(16f, tmp.fontSizeMin, 0.001f);
            Assert.AreEqual(10f, tmp.characterWidthAdjustment);
        }

        [Test]
        public void Autosize_TextThatFits_KeepsItsSize()
        {
            var w = NaturalWidth(Long);
            var tmp = OpenText($"wrap='false' autosize='true' {Width(w + 4)}");
            tmp.ForceMeshUpdate();
            Assert.AreEqual(20f, tmp.fontSize);
        }

        [Test]
        public void Autosize_AQuarterTooLong_FitsWhole()
        {
            var w = NaturalWidth(Long);
            var tmp = OpenText($"wrap='false' autosize='true' {Width(w / 1.25f)}");
            tmp.ForceMeshUpdate();
            Assert.IsFalse(tmp.isTextTruncated, "no ellipsis: it fits after the squeeze and the shrink");
            Assert.LessOrEqual(tmp.textBounds.size.x, w / 1.25f + 0.5f);
            Assert.Less(tmp.fontSize, 20f);
            Assert.GreaterOrEqual(tmp.fontSize, 16f);
        }

        [Test]
        public void Autosize_FarTooLong_EndsInAnEllipsis()
        {
            var w = NaturalWidth(Long);
            var tmp = OpenText($"wrap='false' autosize='true' {Width(w / 2.5f)}");
            tmp.ForceMeshUpdate();
            Assert.AreEqual(TextOverflowModes.Ellipsis, tmp.overflowMode);
            Assert.LessOrEqual(tmp.textBounds.size.x, w / 2.5f + 0.5f);
        }

        // A box a little shorter than the line (set that way to line up baselines) is not a reason to shrink.
        [Test]
        public void Autosize_OneLine_BoxShorterThanTheLine_KeepsItsSize()
        {
            var w = NaturalWidth(Long);
            var tmp = Open($"<Text id='t' fontSize='20' wrap='false' autosize='true' width='{(int)w + 10}' height='15'>{Long}</Text>")
                .Get<Text>("t").TmpComponent;
            tmp.ForceMeshUpdate();
            Assert.AreEqual(20f, tmp.fontSize);
            Assert.IsFalse(tmp.isTextTruncated);
        }

        [TestCase("top")]
        [TestCase("middle")]
        [TestCase("bottom")]
        public void Autosize_OneLine_StaysWhereThePlainTextSits(string align)
        {
            float Center(string fit)
            {
                UI.ResetForTests();
                var tmp = Open($"<Text id='t' fontSize='20' wrap='false' {fit} align='{align}' width='900' height='60'>{Long}</Text>")
                    .Get<Text>("t").TmpComponent;
                tmp.ForceMeshUpdate();
                return tmp.textBounds.center.y;
            }
            Assert.AreEqual(Center(""), Center("autosize='true'"), 0.01f);
        }

        // The size the last fit landed on must not be the size the next pass starts from.
        [Test]
        public void Autosize_ReSolve_DoesNotRatchetTheSizeDown()
        {
            var w = NaturalWidth(Long);
            var tmp = OpenText($"wrap='false' autosize='true' {Width(w / 1.25f)}");
            tmp.ForceMeshUpdate();
            var first = tmp.fontSize;
            for (var i = 0; i < 3; i++)
            {
                UI.Variants.Set("any", i % 2 == 0);
                tmp.ForceMeshUpdate();
            }
            Assert.AreEqual(20f, tmp.fontSizeMax);
            Assert.AreEqual(16f, tmp.fontSizeMin, 0.001f);
            Assert.AreEqual(first, tmp.fontSize, 0.051f);
        }

        [Test]
        public void Autosize_NoFontSizeWritten_ReSolve_KeepsTheDefaultSize()
        {
            var tmp = Open($"<Text id='t' wrap='false' autosize='true' width='60' height='60'>{Long}</Text>")
                .Get<Text>("t").TmpComponent;
            var max = tmp.fontSizeMax;
            tmp.ForceMeshUpdate();
            UI.Variants.Set("any", true);
            Assert.AreEqual(max, tmp.fontSizeMax);
        }

        [Test]
        public void Autosize_FollowsAFontSizeVariant()
        {
            var tmp = OpenText("autosize='true' fontSize.small='10'");
            UI.Variants.Set("small", true);
            Assert.AreEqual(10f, tmp.fontSizeMax);
            Assert.AreEqual(8f, tmp.fontSizeMin, 0.001f);
            UI.Variants.Set("small", false);
            Assert.AreEqual(20f, tmp.fontSizeMax);
        }

        [Test]
        public void Autosize_TurnedOff_RestoresSizeAndOverflow()
        {
            var w = NaturalWidth(Long);
            var tmp = OpenText($"wrap='false' autosize='true' autosize.off='false' {Width(w / 1.25f)}");
            tmp.ForceMeshUpdate();
            UI.Variants.Set("off", true);
            Assert.IsFalse(tmp.enableAutoSizing);
            Assert.AreEqual(20f, tmp.fontSize);
            Assert.AreEqual(TextOverflowModes.Overflow, tmp.overflowMode);
        }

        [TestCase("autosize='true' overflow='overflow'", TextOverflowModes.Overflow)]
        [TestCase("overflow='overflow' autosize='true'", TextOverflowModes.Overflow)]
        [TestCase("autosize='true' overflow='truncate'", TextOverflowModes.Truncate)]
        [TestCase("autosize='true'", TextOverflowModes.Ellipsis)]
        [TestCase("autosize='false'", TextOverflowModes.Overflow)]
        [TestCase("", TextOverflowModes.Overflow)]
        public void Overflow_WrittenWinsOverTheAutosizeDefault(string attrs, TextOverflowModes mode)
        {
            Assert.AreEqual(mode, OpenText(attrs).overflowMode);
        }

        // ───── <Btn> label ─────

        [Test]
        public void Btn_Unwritten_WrapsAndDoesNotAutosize()
        {
            var label = LabelOf(Open("<Btn id='b'>Go</Btn>").Get<Btn>("b"));
            Assert.AreEqual(TextWrappingModes.Normal, label.textWrappingMode);
            Assert.IsFalse(label.enableAutoSizing);
            Assert.AreEqual(Vector4.zero, label.margin);
        }

        [Test]
        public void Btn_WrapFalse_KeepsTheLabelOnOneLine()
        {
            var label = LabelOf(Open($"<Btn id='b' width='60' height='40' wrap='false'>{Long}</Btn>").Get<Btn>("b"));
            label.ForceMeshUpdate();
            Assert.AreEqual(TextWrappingModes.NoWrap, label.textWrappingMode);
            Assert.AreEqual(1, label.textInfo.lineCount);
        }

        [TestCase("fontSize='20' autosize='true'")]
        [TestCase("autosize='true' fontSize='20'")]
        public void Btn_Autosize_BoundsTheLabel_InAnyAttributeOrder(string attrs)
        {
            var label = LabelOf(Open($"<Btn id='b' width='60' height='40' wrap='false' {attrs}>{Long}</Btn>").Get<Btn>("b"));
            Assert.IsTrue(label.enableAutoSizing);
            Assert.AreEqual(20f, label.fontSizeMax);
            Assert.AreEqual(16f, label.fontSizeMin, 0.001f);
            Assert.AreEqual(TextOverflowModes.Ellipsis, label.overflowMode);
        }

        // The label's rect is the whole button: without an inset a fitted text would touch both borders.
        [Test]
        public void Btn_Autosize_KeepsTheLabelOffTheBorders()
        {
            var w = NaturalWidth(Long);
            var btn = Open($"<Btn id='b' {Width(w / 1.1f)} fontSize='20' wrap='false' autosize='true'>{Long}</Btn>").Get<Btn>("b");
            var label = LabelOf(btn);
            label.ForceMeshUpdate();
            Assert.LessOrEqual(label.textBounds.size.x, w / 1.1f - 2 * 0.3f * 20f + 0.5f);
        }

        [Test]
        public void Btn_Autosize_TextSetFromCode_IsFittedToo()
        {
            var btn = Open("<Btn id='b' width='60' height='40' fontSize='20' wrap='false' autosize='true' />").Get<Btn>("b");
            btn.Text = Long;
            var label = LabelOf(btn);
            Assert.IsTrue(label.enableAutoSizing);
            Assert.AreEqual(TextWrappingModes.NoWrap, label.textWrappingMode);
            Assert.AreEqual(20f, label.fontSizeMax);
        }

        // A style shared by text and icon buttons must not grow an empty TMP on every icon.
        [Test]
        public void Btn_IconOnly_GetsNoLabelFromTheFitAttributes()
        {
            var btn = Open("<Btn id='b' width='20' height='20' wrap='false' autosize='true'><Frame /></Btn>").Get<Btn>("b");
            Assert.IsNull(LabelOf(btn));
        }

        [Test]
        public void Btn_Autosize_DoesNotChangeTheContentSize()
        {
            var plain = Open("<Btn id='b' fontSize='20'>Go</Btn>").Get<Btn>("b").GetNativeSize();
            UI.ResetForTests();
            var fitted = Open("<Btn id='b' fontSize='20' wrap='false' autosize='true'>Go</Btn>").Get<Btn>("b").GetNativeSize();
            Assert.AreEqual(plain, fitted);
        }
    }
}
