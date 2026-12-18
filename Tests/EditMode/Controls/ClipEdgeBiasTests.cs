using System.Text;
using NUnit.Framework;
using PromptUGUI.Controls.Internal;
using UnityEditor;
using UnityEngine;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// Which RectMask2D edge each Unity build's UI/Default draws (UUM-150815), the table the library's
    /// shaders follow through the <c>_PuguiClipHalfPixelBias</c> global. The table is checked against the
    /// UI/Default source this editor actually ships, so a Unity upgrade or backport that moves the edge
    /// turns this red instead of leaving a half-pixel seam at every masked picture's edge.
    /// </summary>
    public class ClipEdgeBiasTests
    {
        [TestCase("6000.0.76f1", false)]
        [TestCase("6000.0.82f1", false)]
        [TestCase("6000.3.26f1", false)]
        [TestCase("6000.3.27f1", true)]
        [TestCase("6000.3.27f2", true)]
        [TestCase("6000.3.30f1", true)]
        [TestCase("6000.3.27f1c1", true)]
        [TestCase("6000.4.9f1", false)]
        [TestCase("6000.5.11f1", false)]
        [TestCase("6000.6.6f1", false)]
        [TestCase("6000.6.7f1", true)]
        [TestCase("6000.6.12f1", true)]
        [TestCase("6000.7.0a5", false)]
        [TestCase("6000.7.0b4", false)]
        [TestCase("6000.7.0b5", true)]
        [TestCase("6000.7.0b11", true)]
        [TestCase("6000.7.0f1", true)]
        [TestCase("6000.7.2f1", true)]
        [TestCase("7000.0.0a6", false)]
        [TestCase("7000.0.0a7", true)]
        [TestCase("7000.0.0b1", true)]
        [TestCase("7000.1.0a1", true)]
        [TestCase("6000.8.0a1", true)]
        [TestCase("2022.3.62f3", false)]
        [TestCase("", false)]
        [TestCase("custom-build", false)]
        public void Each_build_draws_the_edge_its_UI_Default_draws(string unityVersion, bool halfPixelBiased)
        {
            Assert.AreEqual(halfPixelBiased, ClipEdgeBias.IsHalfPixelBiased(unityVersion), unityVersion);
        }

        [Test]
        public void The_table_agrees_with_this_editors_UI_Default()
        {
            var shader = Shader.Find("UI/Default");
            Assume.That(shader, Is.Not.Null, "guard: the built-in UI/Default is there");
            var data = ShaderUtil.GetShaderData(shader);
            var source = new StringBuilder();
            for (var s = 0; s < data.SerializedSubshaderCount; s++)
            {
                var sub = data.GetSerializedSubshader(s);
                for (var p = 0; p < sub.PassCount; p++) source.Append(sub.GetPass(p).SourceCode);
            }
            var text = source.ToString();
            Assume.That(text, Does.Contain("_ClipRect"), "guard: the editor serves UI/Default's source");

            // The fixed edge is spelled out in the pass up to Unity 7, which calls UnityUI.cginc's
            // UnityGet2DSoftClipping instead: the same edge, worked out side by side (UI-Clip.cginc follows it).
            var biased = text.Contains("halfPixelBias") || text.Contains("UnityGet2DSoftClipping");
            Assert.AreEqual(biased, ClipEdgeBias.IsHalfPixelBiased(UnityEngine.Application.unityVersion),
                $"UI/Default in {UnityEngine.Application.unityVersion} {(biased ? "biases" : "does not bias")} " +
                "its clip edge by half a pixel; ClipEdgeBias's table says otherwise");
        }

        [Test]
        public void The_shaders_are_told_this_engines_edge()
        {
            var expected = ClipEdgeBias.IsHalfPixelBiased(UnityEngine.Application.unityVersion) ? 1f : 0f;
            Assert.AreEqual(expected, Shader.GetGlobalFloat(ClipEdgeBias.HalfPixelBiasId));
        }
    }
}
