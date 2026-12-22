using System.IO;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using UnityEngine;
using UnityEngine.UI;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// The library's own UI shaders clip to a <c>RectMask2D</c> exactly like the running engine's UI/Default:
    /// the same coverage at the clip edge — whichever of Unity's two edges this build draws, see
    /// <see cref="PromptUGUI.Controls.Internal.ClipEdgeBias"/> — and the mask's softness honoured, side by side
    /// where Unity 7 gives each side its own. One
    /// mask, one row per shader, every row sampled across the mask's edge and compared with the UI/Default
    /// row. Same explicit <c>Camera.Render()</c> harness as <see cref="CornerFilletRenderTests"/>.
    ///
    /// <para>Two projections. UI/Default measures its pixel in view units, not canvas units: through the
    /// perspective camera that comes out at a few hundredths of a canvas unit, so the edge's sub-pixel shape
    /// barely shows, but the clip-space <c>w</c> term is exercised. The orthographic camera has one world
    /// unit per pixel, so the pixel is the half pixel a Screen Space - Overlay canvas gets, and a difference
    /// in where the ramp sits is a difference of whole shades.</para>
    ///
    /// <para>The target is float and the comparison is made on sRGB-encoded values, as the eye sees them on
    /// black. An 8-bit target would blend at 8-bit precision, and the library's shaders blend straight alpha
    /// where UI/Default writes premultiplied colour: the faintest edge pixel — a coverage under half a step —
    /// rounds to nothing in the one and reaches the target's sRGB encoding in the other, 6/255 apart on black
    /// for a reason that has nothing to do with the clip.</para>
    /// </summary>
    public class ClipRectRenderTests
    {
        public enum Projection
        {
            Perspective,
            PixelOrtho,
        }

        private const int Size = 256;

        private Camera _ui;
        private RenderTexture _uiRt;
        private Texture2D _shot;
        private Texture2D _white;
        private Sprite _sprite;

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            _white = new Texture2D(8, 8, TextureFormat.RGBA32, false) { name = "ClipRectWhite" };
            var px = new Color32[64];
            for (var i = 0; i < px.Length; i++) px[i] = new Color32(255, 255, 255, 255);
            _white.SetPixels32(px);
            _white.Apply();
            _sprite = Sprite.Create(_white, new Rect(0f, 0f, 8f, 8f), new Vector2(0.5f, 0.5f), 100f);
            UI.SpriteResolver = _ => _sprite;

            _uiRt = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear)
            {
                name = "ClipRectUIRT",
            };
            _ui = new GameObject("ClipRectUICamera").AddComponent<Camera>();
            _ui.clearFlags = CameraClearFlags.SolidColor;
            _ui.backgroundColor = Color.black;
            _ui.targetTexture = _uiRt;
            _ui.cullingMask = ~0;
        }

        [TearDown]
        public void TearDown()
        {
            UI.ResetForTests();
            if (_shot != null) Object.DestroyImmediate(_shot);
            if (_ui != null) Object.DestroyImmediate(_ui.gameObject);
            if (_uiRt != null)
            {
                _uiRt.Release();
                Object.DestroyImmediate(_uiRt);
            }
            if (_sprite != null) Object.DestroyImmediate(_sprite);
            if (_white != null) Object.DestroyImmediate(_white);
        }

        // Rows wider than the mask, so its right edge crosses each row's uniform interior.
        private static readonly string[] Rows = { "fx", "linear", "panel" };

        private PromptUGUI.Application.Screen Render(float maskWidth, int softness, Projection projection,
            string dumpName)
            => Render(maskWidth, new Vector4(softness, 0, softness, 0), projection, dumpName);

        // sides: the mask's softness on its left, bottom, right and top side. Unity 7 takes one per side
        // (RectMask2D.edgeSoftness); earlier versions one per axis, read here from left and bottom.
        private PromptUGUI.Application.Screen Render(float maskWidth, Vector4 sides, Projection projection,
            string dumpName)
        {
            _ui.orthographic = projection == Projection.PixelOrtho;
            _ui.orthographicSize = Size * 0.5f;
            UI.UnloadAll();
            UI.LoadDocument("t", $@"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='S'>
  <Frame id='m' anchor='center' width='{maskWidth.ToString(System.Globalization.CultureInfo.InvariantCulture)}' height='130' mask='rect'>
    <Image id='plain'  anchor='top-left' margin='5,_,_,0'  width='240' height='20' sprite='ui:white'/>
    <Image id='fx'     anchor='top-left' margin='35,_,_,0' width='240' height='20' sprite='ui:white' blur='2'/>
    <Image id='linear' anchor='top-left' margin='65,_,_,0' width='240' height='20' sprite='ui:white' tint='linear'/>
    <Frame id='panel'  anchor='top-left' margin='95,_,_,0' width='240' height='20' color='#ffffff' radius='2'/>
  </Frame>
</Screen></PromptUGUI>");
            var screen = UI.Open("S");
            var canvas = screen.RootGameObject.GetComponentInParent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = _ui;
            canvas.planeDistance = 10f;
            var mask = screen.Get<Frame>("m").GameObject.GetComponent<RectMask2D>();
#if UNITY_7000_0_OR_NEWER
            mask.edgeSoftness = sides;
#else
            mask.softness = new Vector2Int(Mathf.RoundToInt(sides.x), Mathf.RoundToInt(sides.y));
#endif

            Canvas.ForceUpdateCanvases();
            _ui.Render();

            if (_shot != null) Object.DestroyImmediate(_shot);
            _shot = new Texture2D(Size, Size, TextureFormat.RGBAFloat, false, linear: true);
            var previous = RenderTexture.active;
            RenderTexture.active = _uiRt;
            _shot.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
            _shot.Apply();
            RenderTexture.active = previous;
            var path = Path.Combine(UnityEngine.Application.temporaryCachePath, dumpName);
            File.WriteAllBytes(path, EncodeDump());
            Debug.Log($"PromptUGUI clip-rect render dump: {path}");
            return screen;
        }

        // The float shot as the 8-bit sRGB picture a person would look at.
        private byte[] EncodeDump()
        {
            var linear = _shot.GetPixels();
            var srgb = new Color32[linear.Length];
            for (var i = 0; i < linear.Length; i++)
            {
                var c = linear[i];
                srgb[i] = new Color(Mathf.LinearToGammaSpace(c.r), Mathf.LinearToGammaSpace(c.g),
                    Mathf.LinearToGammaSpace(c.b), 1f);
            }
            var png = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            try
            {
                png.SetPixels32(srgb);
                png.Apply();
                return png.EncodeToPNG();
            }
            finally
            {
                Object.DestroyImmediate(png);
            }
        }

        private Vector2 ScreenPoint(Vector3 world) => RectTransformUtility.WorldToScreenPoint(_ui, world);

        private float MaskRightEdgePx(PromptUGUI.Application.Screen s)
        {
            var corners = new Vector3[4];
            s.Get("m").RectTransform.GetWorldCorners(corners);
            return ScreenPoint(corners[2]).x;
        }

        private int RowY(PromptUGUI.Application.Screen s, string id)
        {
            var corners = new Vector3[4];
            s.Get(id).RectTransform.GetWorldCorners(corners);
            return Mathf.RoundToInt((ScreenPoint(corners[0]).y + ScreenPoint(corners[1]).y) * 0.5f);
        }

        private float Luma(int x, int y) => Mathf.LinearToGammaSpace(_shot.GetPixel(x, y).r);

        // sharpEdge: the right side has no softness. Unity 7's UI/Default cuts such a side at `distance > 0`
        // with no allowance for rounding, so whether it draws a column centred exactly on the edge is up to the
        // last bits of the interpolated position: it changes with the picture's size and between machines, and two
        // plain Images can disagree. That column has no UI/Default answer to compare with; the library always
        // drops it, and that is what is checked there. Earlier engines carry an allowance of their own and
        // always drop it too, so on them every column is compared.
        private void AssertRowsClipLikeUIDefault(PromptUGUI.Application.Screen s, int reach, bool sharpEdge)
        {
            var edge = MaskRightEdgePx(s);
            var plainY = RowY(s, "plain");
            var x0 = Mathf.FloorToInt(edge) - reach;
            var x1 = Mathf.CeilToInt(edge) + reach;
            Assume.That(Luma(x0 - 4, plainY), Is.GreaterThan(0.95f), "guard: the rows are drawn inside the mask");
            Assume.That(Luma(x1 + 4, plainY), Is.LessThan(0.05f), "guard: and clipped outside it");

            var roundingColumn = -1;
#if UNITY_7000_0_OR_NEWER
            var edgeColumn = Mathf.FloorToInt(edge);
            if (sharpEdge && Mathf.Abs(edge - (edgeColumn + 0.5f)) < 0.01f) roundingColumn = edgeColumn;
#endif

            foreach (var row in Rows)
            {
                var y = RowY(s, row);
                for (var x = x0; x <= x1; x++)
                {
                    if (x == roundingColumn)
                        Assert.AreEqual(0f, Luma(x, y), 3f / 255f,
                            $"<{row}> column {x}, centred on the sharp mask edge at {edge:F2}px, is dropped");
                    else
                        Assert.AreEqual(Luma(x, plainY), Luma(x, y), 3f / 255f,
                            $"<{row}> column {x} (mask edge at {edge:F2}px) is clipped like UI/Default");
                }
            }
        }

        // 100 puts the edge on a pixel boundary (the last column inside is half a pixel from it), 101 on a
        // pixel centre, the other two in between.
        [TestCase(101f, Projection.Perspective)]
        [TestCase(101.37f, Projection.Perspective)]
        [TestCase(101.71f, Projection.Perspective)]
        [TestCase(100f, Projection.PixelOrtho)]
        [TestCase(101f, Projection.PixelOrtho)]
        [TestCase(101.37f, Projection.PixelOrtho)]
        [TestCase(101.71f, Projection.PixelOrtho)]
        public void Every_shader_clips_its_edge_like_UI_Default(float maskWidth, Projection projection)
        {
            var s = Render(maskWidth, softness: 0, projection, $"cliprect_{projection}_{maskWidth:F2}.png");
            AssertRowsClipLikeUIDefault(s, reach: 3, sharpEdge: true);
        }

        [TestCase(Projection.Perspective)]
        [TestCase(Projection.PixelOrtho)]
        public void Every_shader_honours_the_masks_softness(Projection projection)
        {
            var s = Render(101f, softness: 24, projection, $"cliprect_{projection}_soft.png");
            var edge = MaskRightEdgePx(s);
            var plainY = RowY(s, "plain");
            Assume.That(Luma(Mathf.RoundToInt(edge) - 6, plainY), Is.InRange(0.1f, 0.9f),
                "guard: UI/Default fades over the softness band");

            AssertRowsClipLikeUIDefault(s, reach: 26, sharpEdge: false);
        }

#if UNITY_7000_0_OR_NEWER
        // Unity 7 gives each side of a mask its own softness. Sampled at the right side, which here is sharp
        // or narrower than the left one: the per-axis softness Unity 7 still hands older shaders is the wider
        // side of the two, and would fade it like the left.
        [TestCase(24, 0, Projection.Perspective)]
        [TestCase(24, 0, Projection.PixelOrtho)]
        [TestCase(24, 8, Projection.Perspective)]
        [TestCase(24, 8, Projection.PixelOrtho)]
        public void Every_shader_honours_each_sides_own_softness(int left, int right, Projection projection)
        {
            var s = Render(101f, new Vector4(left, 0, right, 0), projection,
                $"cliprect_{projection}_sides_{left}_{right}.png");
            AssertRowsClipLikeUIDefault(s, reach: 26, sharpEdge: right == 0);
        }
#endif
    }
}
