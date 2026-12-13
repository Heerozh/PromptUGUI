using NUnit.Framework;
using PromptUGUI.Parser;

namespace PromptUGUI.Tests.Parser
{
    public class EdgeCurveSyntaxTests
    {
        private const float Eps = 1e-4f;

        [Test]
        public void Parses_a_single_value()
        {
            Assert.IsTrue(EdgeCurveSyntax.TryParse("edgeScale", "0.8", EdgeChannel.Scale, out var v, out var error));
            Assert.IsNull(error);
            CollectionAssert.AreEqual(new[] { 0.8f }, v);
        }

        [Test]
        public void Parses_a_list_with_whitespace()
        {
            Assert.IsTrue(EdgeCurveSyntax.TryParse("edgeAngle", " 45 , 60 ", EdgeChannel.Angle, out var v, out _));
            CollectionAssert.AreEqual(new[] { 45f, 60f }, v);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        public void Empty_means_the_default(string raw)
        {
            Assert.IsTrue(EdgeCurveSyntax.TryParse("edgeDim", raw, EdgeChannel.Dim, out var v, out var error));
            Assert.IsNull(error);
            Assert.AreEqual(0, v.Length);
        }

        [TestCase("45,")]
        [TestCase("a")]
        [TestCase("45,,60")]
        [TestCase("NaN")]
        [TestCase("45;60")]
        public void Rejects_what_is_not_a_number_list(string raw)
        {
            Assert.IsFalse(EdgeCurveSyntax.TryParse("edgeAngle", raw, EdgeChannel.Angle, out var v, out var error));
            StringAssert.Contains("edgeAngle", error);
            Assert.AreEqual(0, v.Length, "a list that does not parse falls back to the default");
        }

        [TestCase("95", EdgeChannel.Angle, 89f)]
        [TestCase("-90", EdgeChannel.Angle, -89f)]
        [TestCase("-0.1", EdgeChannel.Scale, 0f)]
        [TestCase("1.5", EdgeChannel.Alpha, 1f)]
        [TestCase("-0.2", EdgeChannel.Dim, 0f)]
        public void Out_of_range_is_an_error_and_clamped(string raw, EdgeChannel channel, float clamped)
        {
            Assert.IsFalse(EdgeCurveSyntax.TryParse("edgeX", raw, channel, out var v, out var error));
            Assert.IsNotNull(error);
            CollectionAssert.AreEqual(new[] { clamped }, v);
        }

        [Test]
        public void A_scale_above_one_is_allowed()
        {
            Assert.IsTrue(EdgeCurveSyntax.TryParse("edgeScale", "1.2", EdgeChannel.Scale, out var v, out _));
            CollectionAssert.AreEqual(new[] { 1.2f }, v);
        }

        [Test]
        public void One_value_interpolates_to_the_first_neighbour_then_holds()
        {
            var v = new[] { 0.8f };
            Assert.AreEqual(1f, EdgeCurveSyntax.Evaluate(v, EdgeChannel.Scale, 0f), Eps);
            Assert.AreEqual(0.9f, EdgeCurveSyntax.Evaluate(v, EdgeChannel.Scale, 0.5f), Eps);
            Assert.AreEqual(0.8f, EdgeCurveSyntax.Evaluate(v, EdgeChannel.Scale, 1f), Eps);
            Assert.AreEqual(0.8f, EdgeCurveSyntax.Evaluate(v, EdgeChannel.Scale, 2.5f), Eps, "a single value never extrapolates");
        }

        [Test]
        public void A_list_is_a_polyline_then_extrapolates_its_last_segment()
        {
            var v = new[] { 45f, 60f };
            Assert.AreEqual(0f, EdgeCurveSyntax.Evaluate(v, EdgeChannel.Angle, 0f), Eps);
            Assert.AreEqual(22.5f, EdgeCurveSyntax.Evaluate(v, EdgeChannel.Angle, 0.5f), Eps);
            Assert.AreEqual(45f, EdgeCurveSyntax.Evaluate(v, EdgeChannel.Angle, 1f), Eps);
            Assert.AreEqual(52.5f, EdgeCurveSyntax.Evaluate(v, EdgeChannel.Angle, 1.5f), Eps);
            Assert.AreEqual(60f, EdgeCurveSyntax.Evaluate(v, EdgeChannel.Angle, 2f), Eps);
            Assert.AreEqual(75f, EdgeCurveSyntax.Evaluate(v, EdgeChannel.Angle, 3f), Eps);
        }

        [Test]
        public void Extrapolation_is_clamped_per_channel()
        {
            Assert.AreEqual(89f, EdgeCurveSyntax.Evaluate(new[] { 45f, 60f }, EdgeChannel.Angle, 5f), Eps);
            Assert.AreEqual(0f, EdgeCurveSyntax.Evaluate(new[] { 0.8f, 0.5f }, EdgeChannel.Alpha, 4f), Eps);
            Assert.AreEqual(0f, EdgeCurveSyntax.Evaluate(new[] { 0.8f, 0.5f }, EdgeChannel.Scale, 9f), Eps);
            Assert.AreEqual(1f, EdgeCurveSyntax.Evaluate(new[] { 0.9f, 1f }, EdgeChannel.Dim, 4f), Eps);
        }

        [Test]
        public void No_values_or_no_distance_is_the_identity()
        {
            Assert.AreEqual(0f, EdgeCurveSyntax.Evaluate(new float[0], EdgeChannel.Angle, 1.5f), Eps);
            Assert.AreEqual(1f, EdgeCurveSyntax.Evaluate(null, EdgeChannel.Dim, 1.5f), Eps);
            Assert.AreEqual(1f, EdgeCurveSyntax.Evaluate(new[] { 0.5f }, EdgeChannel.Alpha, -1f), Eps);
        }

        [Test]
        public void Max_magnitude_reads_the_largest_value()
        {
            Assert.AreEqual(60f, EdgeCurveSyntax.MaxMagnitude(new[] { 45f, -60f }), Eps);
            Assert.AreEqual(0f, EdgeCurveSyntax.MaxMagnitude(new float[0]), Eps);
        }

        [TestCase("4", true)]
        [TestCase("0.6", true)]
        [TestCase("0.5", false)]
        [TestCase("0", false)]
        [TestCase("-3", false)]
        [TestCase("far", false)]
        public void Perspective_must_be_above_one_half(string raw, bool ok)
        {
            Assert.AreEqual(ok, EdgeCurveSyntax.TryParsePerspective("edgePerspective", raw, out _, out var error));
            Assert.AreEqual(ok, error == null);
        }
    }
}
