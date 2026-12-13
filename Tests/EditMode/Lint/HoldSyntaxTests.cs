using NUnit.Framework;
using PromptUGUI.Lint;

namespace PromptUGUI.Tests.EditMode.Lint
{
    /// <summary>The <c>hold</c> / <c>holdShake</c> value grammar (spec 2026-12-13-btn-hold HOLD-D1).</summary>
    public class HoldSyntaxTests
    {
        [TestCase(null)]
        [TestCase("")]
        [TestCase("  ")]
        [TestCase("false")]
        [TestCase("FALSE")]
        [TestCase("none")]
        [TestCase("0")]
        [TestCase("0s")]
        [TestCase("0ms")]
        public void Off_values(string raw)
        {
            Assert.IsTrue(HoldSyntax.TryParse(raw, out var kind, out var seconds));
            Assert.AreEqual(HoldValueKind.Off, kind);
            Assert.AreEqual(0f, seconds);
        }

        [TestCase("true")]
        [TestCase("TRUE")]
        [TestCase(" true ")]
        public void True_means_the_settings_default(string raw)
        {
            Assert.IsTrue(HoldSyntax.TryParse(raw, out var kind, out _));
            Assert.AreEqual(HoldValueKind.Default, kind);
        }

        [TestCase("0.6", 0.6f)]
        [TestCase("0.6s", 0.6f)]
        [TestCase("600ms", 0.6f)]
        [TestCase(" 1.2s ", 1.2f)]
        [TestCase("2", 2f)]
        public void Durations_in_the_same_forms_as_dragHold(string raw, float expected)
        {
            Assert.IsTrue(HoldSyntax.TryParse(raw, out var kind, out var seconds));
            Assert.AreEqual(HoldValueKind.Seconds, kind);
            Assert.AreEqual(expected, seconds, 1e-5f);
        }

        [TestCase("-1")]
        [TestCase("-0.5s")]
        [TestCase("auto")]
        [TestCase("abc")]
        [TestCase("1.2x")]
        [TestCase("yes")]
        public void Everything_else_is_refused(string raw)
        {
            Assert.IsFalse(HoldSyntax.TryParse(raw, out var kind, out var seconds));
            Assert.AreEqual(HoldValueKind.Off, kind);
            Assert.AreEqual(0f, seconds);
        }

        [TestCase(null, 0f)]
        [TestCase("", 0f)]
        [TestCase("0", 0f)]
        [TestCase("2", 2f)]
        [TestCase(" 1.5 ", 1.5f)]
        public void Shake_amplitudes(string raw, float expected)
        {
            Assert.IsTrue(HoldSyntax.TryParseShake(raw, out var amplitude));
            Assert.AreEqual(expected, amplitude, 1e-5f);
        }

        [TestCase("-1")]
        [TestCase("x")]
        [TestCase("2px")]
        public void Bad_shake_amplitudes(string raw)
        {
            Assert.IsFalse(HoldSyntax.TryParseShake(raw, out var amplitude));
            Assert.AreEqual(0f, amplitude);
        }
    }
}
