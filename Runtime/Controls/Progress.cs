using PromptUGUI.Application;
using PromptUGUI.Controls.Internal;
using PromptUGUI.Parser;
using PromptUGUI.Registry;
using UnityEngine;
using UnityImage = UnityEngine.UI.Image;

namespace PromptUGUI.Controls
{
    /// Linear progress bar (horizontal / vertical, scale or Image.Type.Filled).
    /// Radial fill (cooldown ring) is intentionally out of scope; introduce a
    /// <Cooldown> control instead — see spec PB-D6.
    ///
    /// <para>The FILL is the primary surface (spec 2026-09-18): every procedural attribute —
    /// <c>glow</c>, <c>haze</c>, <c>borderWidth</c>, <c>glass</c> … — lands on the filled segment.
    /// A procedural fill keeps a full-size rect and hands <c>value</c> to the SDF as a cut
    /// (<see cref="ProceduralPanel.SetCut"/> — the shape shrunk to the value for <c>mode="scale"</c>,
    /// a half-plane for <c>mode="fill"</c>), so its glow escapes the track on every side and wraps
    /// the leading end; no stencil is built for it. <c>radius</c> is the bar's shape and is
    /// shared three ways (§5.1): the fill when procedural, the colour bg through an inner surface,
    /// and — when the fill is a bitmap, which cannot round itself — the clip mask on
    /// <c>MaskWrapper</c>. A track that wants a border or glass of its own is a <c>&lt;Frame&gt;</c>
    /// wrapped around the bar.</para>
    ///
    /// <para><b>Only the layers that draw are built</b> (spec 2026-12-16 progress-slim). Each layer — bg, fill, frame —
    /// has two faces, an Image (<c>Bg</c> / <c>Fill</c> / <c>Frame</c>) and an SDF panel (<c>BgSurface</c> /
    /// <c>FillSurface</c> / <c>FrameSurface</c>), siblings in the same parent. A face is built the first time the layer
    /// draws in that form and only switched on and off after — never destroyed, so a Variant or a theme switch
    /// round-trips. <c>MaskWrapper</c> exists only once a mask is needed; the bg and fill faces live inside it then, the
    /// frame never does. The attribute setters record the state and push it to the faces that exist; a face built
    /// later is built from that state.</para>
    public sealed class Progress : ProceduralControl
    {
        internal const string BgName = "Bg";
        internal const string FillName = "Fill";
        internal const string FrameName = "Frame";
        internal const string BgSurfaceName = "BgSurface";
        internal const string FillSurfaceName = "FillSurface";
        internal const string FrameSurfaceName = "FrameSurface";
        internal const string MaskWrapperName = "MaskWrapper";

        private static ColorSpec White => ColorSpec.Solid(Color.white);

        // ── What each layer shows. Whether a sprite / colour was authored decides whether the bg and frame layers are
        // on (either one turns a layer on, so the two setters cannot race each other in a pass); _fillSprite also
        // decides where radius goes (RouteRadius). The colours default to the Image's own white.
        private bool _bgSprite, _bgColor, _frameSprite, _frameColor, _fillSprite;
        private Sprite _bgSpriteRef, _fillSpriteRef, _frameSpriteRef;
        private ColorSpec _bgSpec = White, _fillSpec = White, _frameSpec = White;
        private string _tint;
        // Declared this pass (cleared in OnBeforeApply); the frame takes it only while the frame layer is on.
        private RadiusSpec? _frameRadius;

        private float _value;
        private string _direction = "horizontal";
        private string _mode = "scale";

        // ── The faces, each null until the layer first draws in that form. No Selectable: a Progress is display-only.
        private UnityImage _bgImage, _fillImage, _frameImage;
        private ProceduralPanel _bgPanel, _fillPanel, _framePanel;
        private ProceduralSurface _bgSurface, _frameSurface;
        private RectTransform _maskWrapper;

        // ── The clip mask on MaskWrapper: a sprite (mask=) or a procedural shape (maskRadius / auto-tracked radius).
        private UnityImage _maskGraphic;
        private UnityEngine.UI.Mask _stencilMask;
        private bool _maskRadiusExplicit;
        private bool _maskSpriteExplicit;
        private RadiusSpec? _maskRadius;
        private ProceduralPanel _maskPanel;

        /// <summary>Unused: <see cref="CreateSurface"/> builds the fill's SDF face itself.</summary>
        private protected override GameObject SurfaceHost => GameObject;

        /// <summary>The fill's SDF face is a sibling of its Image face, not a layer under it.</summary>
        private protected override ProceduralSurface CreateSurface() => new ProceduralSurface(BuildFillPanel, () => _fillSpec);

        // The colour track's own surface. It takes exactly one thing, the bar's radius (RouteRadius);
        // a track that wants border / glow / glass is a <Frame> around the bar.
        private ProceduralSurface BgSurface => _bgSurface ??= AddInnerSurface(BuildBgPanel, () => _bgSpec);

        private ProceduralSurface FrameSurface => _frameSurface ??= AddInnerSurface(BuildFramePanel, () => _frameSpec);

        [UIAttr, Preserve]
        public float Value
        {
            get => _value;
            set
            {
                _value = Mathf.Clamp01(value);
                if (!InApplyPass) ReconcileFill();
            }
        }

        internal override string PeekRuntimeState() =>
            _value.ToString(System.Globalization.CultureInfo.InvariantCulture);

        [UIAttr, Preserve]
        public string Direction
        {
            set
            {
                if (string.IsNullOrEmpty(value)) return;
                _direction = value;
                if (!InApplyPass) ReconcileFill();
            }
        }

        /// <summary>
        /// How the fill advances — the same word for both kinds of fill (spec 2026-09-18 §5.3).
        /// <c>scale</c>: the fill's shape itself shrinks to the value — a bitmap's rect is anchored
        /// to it (a 9-slice keeps both rounded ends), a procedural fill's SDF box is shrunk in the
        /// shader (the radius clamps to it, so a pill bar keeps a round leading end). <c>fill</c>:
        /// cropped at the value — <c>Image.fillAmount</c> for a bitmap, a half-plane intersection
        /// for the SDF; the leading edge is straight either way.
        /// </summary>
        [UIAttr, Preserve]
        public string Mode
        {
            set
            {
                if (string.IsNullOrEmpty(value)) return;
                _mode = value;
                if (!InApplyPass) ReconcileFill();
            }
        }

        /// <summary>
        /// The Image faces' tint mode. Reaches every face built so far, and a face built later takes it when it is
        /// built — so the order of this and the colour setters does not matter. The SDF faces own their material and
        /// ignore it, as they always have.
        /// </summary>
        [UIAttr, Preserve]
        public string Tint
        {
            set
            {
                _tint = value;
                ImageTint.Apply(_fillImage, value);
                ImageTint.Apply(_bgImage, value);
                ImageTint.Apply(_frameImage, value);
            }
        }

        /// <summary>Fill bitmap. <c>""</c> / <c>none</c> = no bitmap — the spelling that lets radius shape the fill itself.</summary>
        [UIAttr(IsSprite = true), Preserve]
        public string Fill
        {
            set
            {
                _fillSprite = !(string.IsNullOrEmpty(value) || value == "none");
                _fillSpriteRef = _fillSprite ? UI.ResolveSprite(value) : null;
                if (_fillImage != null) _fillImage.sprite = _fillSpriteRef;
                if (!InApplyPass) ReconcileFill();
            }
        }

        /// <summary>Fill colour: token / <c>/alpha</c> / gradient; the SDF fill once the fill is procedural.</summary>
        [UIAttr(IsColor = true), Preserve]
        public string FillColor
        {
            set
            {
                var spec = UI.Theme.ResolveSpec(value);
                _fillSpec = spec;
                if (_fillImage != null) ColorApplier.Apply(_fillImage, spec);
                Surface.SetFill(spec);
            }
        }

        [UIAttr(IsSprite = true), Preserve]
        public string Bg
        {
            set
            {
                _bgSprite = !(string.IsNullOrEmpty(value) || value == "none");
                _bgSpriteRef = _bgSprite ? UI.ResolveSprite(value) : null;
                if (_bgImage != null)
                {
                    _bgImage.sprite = _bgSpriteRef;
                    if (_bgSprite) ProceduralBuilders.AutoSlice(_bgImage);
                }
                if (!InApplyPass) ReconcileLayers();
            }
        }

        [UIAttr(IsColor = true), Preserve]
        public string BgColor
        {
            set
            {
                var spec = UI.Theme.ResolveSpec(value);
                _bgSpec = spec;
                if (_bgImage != null) ColorApplier.Apply(_bgImage, spec);
                BgSurface.SetFill(spec);
                _bgColor = true;
                if (!InApplyPass) ReconcileLayers();
            }
        }

        [UIAttr(IsSprite = true), Preserve]
        public string Frame
        {
            set
            {
                _frameSprite = !(string.IsNullOrEmpty(value) || value == "none");
                _frameSpriteRef = _frameSprite ? UI.ResolveSprite(value) : null;
                if (_frameImage != null)
                {
                    _frameImage.sprite = _frameSpriteRef;
                    if (_frameSprite) ProceduralBuilders.AutoSlice(_frameImage);
                }
                if (!InApplyPass) ReconcileLayers();
            }
        }

        [UIAttr(IsColor = true), Preserve]
        public string FrameColor
        {
            set
            {
                var spec = UI.Theme.ResolveSpec(value);
                _frameSpec = spec;
                if (_frameImage != null) ColorApplier.Apply(_frameImage, spec);
                FrameSurface.SetFill(spec);
                _frameColor = true;
                if (!InApplyPass) ReconcileLayers();
            }
        }

        /// <summary>
        /// 边框层的圆角。Held until <see cref="OnAfterApply"/>: it shapes the frame only while the frame layer is on,
        /// which <c>frame=</c> / <c>frameColor=</c> may settle later in the same pass.
        /// </summary>
        [UIAttr, Preserve]
        public string FrameRadius
        {
            set => _frameRadius = RadiusParser.Parse(value);
        }

        /// <summary>
        /// Clips bg + fill to one rounded shape. Only a BITMAP fill needs it (a bitmap cannot round
        /// itself), so that is the only case where it auto-tracks <c>radius</c> — a procedural fill
        /// rounds itself and is cut in the shader, and a mask here would clip its glow. Writing any
        /// value — including <c>""</c> — opts out of auto-tracking. Mutually exclusive with
        /// <c>mask=</c>: one Graphic per GameObject.
        /// </summary>
        [UIAttr, Preserve]
        public string MaskRadius
        {
            set
            {
                _maskRadiusExplicit = true;
                _maskRadius = string.IsNullOrWhiteSpace(value) ? null : (RadiusSpec?)RadiusParser.Parse(value);
                ReconcileProceduralMask();
            }
        }

        [UIAttr(IsSprite = true), Preserve]
        public string Mask
        {
            set
            {
                _maskSpriteExplicit = true;
                if (string.IsNullOrEmpty(value)) return;
                if (_maskGraphic == null)
                {
                    var wrapper = EnsureMaskWrapper();
                    _maskGraphic = wrapper.gameObject.AddComponent<UnityImage>();
                    _maskGraphic.raycastTarget = false;
                    _stencilMask = wrapper.gameObject.AddComponent<UnityEngine.UI.Mask>();
                }
                _maskGraphic.sprite = UI.ResolveSprite(value);
                ProceduralBuilders.AutoSlice(_maskGraphic);
                ReconcileMaskVisibility();
            }
        }

        /// <summary>
        /// Held rather than declared: which layer takes the bar's corner depends on whether
        /// <c>fill=</c> carried a bitmap, and that setter may run later in the same pass.
        /// <see cref="RouteRadius"/> settles it in <see cref="OnAfterApply"/>.
        /// </summary>
        private protected override void DeclareRadius(RadiusSpec radius) { }

        internal override void OnBeforeApply()
        {
            base.OnBeforeApply();
            _frameRadius = null;
        }

        /// <summary>
        /// Spec 2026-09-18 §5.1 — <c>radius</c> is the bar's shape, three consumers:
        /// <list type="bullet">
        /// <item>the fill, unless a bitmap was authored for it (radius alone never retires a bitmap
        /// fill — that is what the mask is for; any OTHER procedural attribute does, per
        /// <c>PUI-PROC-SPRITE-CONFLICT</c>);</item>
        /// <item>the colour bg — a bitmap bg has its corners baked in and is left alone;</item>
        /// <item>the clip mask, only for a bitmap fill (<see cref="ReconcileProceduralMask"/>).</item>
        /// </list>
        /// <c>frameRadius</c> goes to the frame, and only while the frame layer is on: the frame's SDF face is a
        /// sibling of the rest, not inside a switched-off <c>Frame</c> node, so nothing else would keep it from drawing.
        /// </summary>
        private void RouteRadius()
        {
            var radius = DeclaredRadius;
            if (radius.HasValue)
            {
                var r = radius.Value;
                if (!_fillSprite) Surface.Declare(p => p.SetRadius(r));
                if (_bgColor && !_bgSprite) BgSurface.Declare(p => p.SetRadius(r));
            }
            if (_frameRadius.HasValue && (_frameSprite || _frameColor))
            {
                var fr = _frameRadius.Value;
                FrameSurface.Declare(p => p.SetRadius(fr));
            }
        }

        internal override void OnAfterApply()
        {
            // The mask first: it decides where the faces are built, and it reads only what the setters recorded.
            // Then the radius, which has to be declared before base reconciles the surfaces (that builds or switches
            // the SDF faces). The Image faces and the fill's rect / cut after: they follow whether each surface is
            // drawing, which is only settled once the surfaces have reconciled this pass.
            ReconcileProceduralMask();
            RouteRadius();
            base.OnAfterApply();
            ProceduralBuilders.AutoSlice(_bgImage);
            ProceduralBuilders.AutoSlice(_frameImage);
            ProceduralBuilders.AutoSlice(_maskGraphic);
            ReconcileLayers();
            ReconcileFill();
        }

        /// <summary>
        /// Shows each layer's face for what is declared now, building an Image face the first time one is needed.
        ///
        /// <para>A layer is on when EITHER a sprite or a colour was authored for it — derived from both flags rather
        /// than switched inside each setter, so <c>bg=""</c> can turn the layer back off (a Variant flip, a theme
        /// switch) and the two setters cannot race each other in a pass. Which face shows follows whether the layer's
        /// surface is drawing; radius alone does not switch the bg on: a shape with no bgColor is a rounded fill over
        /// nothing, not a white track (09-18 §5.4).</para>
        ///
        /// <para>Called from the setters too when code writes them outside a pass — that write never goes through
        /// <see cref="OnAfterApply"/>. Never inside a pass: a face built mid-pass, before the radius is routed, may be
        /// the one the pass is about to hide.</para>
        /// </summary>
        private void ReconcileLayers()
        {
            var bgOn = _bgSprite || _bgColor;
            var bgSdf = bgOn && _bgSurface != null && _bgSurface.IsActive;
            if (bgOn && !bgSdf) EnsureBgImage();
            Show(_bgImage, bgOn && !bgSdf);
            Show(_bgPanel, bgSdf);

            var frameOn = _frameSprite || _frameColor;
            var frameSdf = frameOn && _frameSurface != null && _frameSurface.IsActive;
            if (frameOn && !frameSdf) EnsureFrameImage();
            Show(_frameImage, frameOn && !frameSdf);
            Show(_framePanel, frameSdf);

            // The fill is always on (PB-D7); its SDF face is switched by its surface.
            if (!SurfaceIsDrawing) EnsureFillImage();
            Show(_fillImage, !SurfaceIsDrawing);

            ReconcileMaskVisibility();
        }

        private void ReconcileMaskVisibility()
        {
            if (_stencilMask == null) return;
            // Only the SPRITE mask keeps its dual role (PB-D9: with no bg authored, the mask sprite
            // doubles as the track). A procedural mask is a pure clipper — bg is the track, and
            // painting the mask as well would just stack two shapes on top of each other.
            _stencilMask.showMaskGraphic = _maskGraphic != null && !(_bgSprite || _bgColor);
        }

        /// <summary>
        /// Clips bg AND fill to one rounded shape — how a BITMAP fill gets a bar that is rounded at
        /// both ends, since a bitmap cannot round itself. A procedural fill never needs it (it has
        /// the radius and the shader cut), and a mask over it would clip its glow — so the
        /// auto-tracking only fires for a bitmap fill; an explicit <c>maskRadius</c> is the author's
        /// call either way.
        ///
        /// <para>Recomputed every pass rather than latched, so a Variant that changes the radius (or
        /// stops declaring one, or swaps the fill between bitmap and SDF) is honoured. Never
        /// destroys: the wrapper, the panel and the Mask are created once and only enabled/disabled
        /// after that.</para>
        /// </summary>
        private void ReconcileProceduralMask()
        {
            var spec = _maskRadiusExplicit ? _maskRadius : (_fillSprite ? DeclaredRadius : null);
            // An authored sprite mask owns the Graphic slot on MaskWrapper, and Graphic is
            // [DisallowMultipleComponent] — so it wins outright and lint reports the pair.
            var want = spec.HasValue && !_maskSpriteExplicit;

            if (!want)
            {
                if (_maskPanel != null)
                {
                    _maskPanel.SetMaskSource(false);
                    _maskPanel.enabled = false;
                    if (_stencilMask != null && _maskGraphic == null) _stencilMask.enabled = false;
                }
                return;
            }

            var wrapper = EnsureMaskWrapper();
            if (_maskPanel == null)
            {
                if (wrapper.GetComponent<UnityEngine.UI.Graphic>() != null) return;
                _maskPanel = wrapper.gameObject.AddComponent<ProceduralPanel>();
                if (_stencilMask == null) _stencilMask = wrapper.gameObject.AddComponent<UnityEngine.UI.Mask>();
            }

            _maskPanel.enabled = true;
            // The clip is the SHAPE, so the panel has to emit geometry even though it paints
            // nothing — the stencil is written by its fragments.
            _maskPanel.SetMaskSource(true);
            _maskPanel.SetRadius(spec.Value);
            _maskPanel.FlushParams();
            _stencilMask.enabled = true;
        }

        private Vector2 CutDirection() => _direction switch
        {
            "reverse-horizontal" => Vector2.left,
            "vertical" => Vector2.up,
            "reverse-vertical" => Vector2.down,
            _ => Vector2.right,
        };

        private void ReconcileFill()
        {
            if (SurfaceIsDrawing)
            {
                // Procedural: the face is the whole bar and the value is a cut in the SDF (spec 2026-09-18 §5.2) —
                // round for scale, flat for fill. No layout write per value: the quad re-emits its four vertices
                // and the material is untouched.
                _fillPanel.SetCut(CutDirection(), _value, round: _mode != "fill");
                return;
            }
            // Back on the bitmap path (a theme switch): the parked panel forgets the cut so it
            // comes back whole if the next skin asks for it again.
            if (_fillPanel != null) _fillPanel.ClearCut();

            var fill = EnsureFillImage();
            var rt = fill.rectTransform;
            if (_mode == "fill")
            {
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                fill.type = UnityImage.Type.Filled;
                (fill.fillMethod, fill.fillOrigin) = _direction switch
                {
                    "horizontal" => (UnityImage.FillMethod.Horizontal, (int)UnityImage.OriginHorizontal.Left),
                    "reverse-horizontal" => (UnityImage.FillMethod.Horizontal, (int)UnityImage.OriginHorizontal.Right),
                    "vertical" => (UnityImage.FillMethod.Vertical, (int)UnityImage.OriginVertical.Bottom),
                    "reverse-vertical" => (UnityImage.FillMethod.Vertical, (int)UnityImage.OriginVertical.Top),
                    _ => (UnityImage.FillMethod.Horizontal, (int)UnityImage.OriginHorizontal.Left),
                };
                fill.fillAmount = _value;
            }
            else // scale (default)
            {
                // Reset away from Filled, then pick type via DeriveType (hint tiled → Tiled, border → Sliced, else Simple).
                fill.fillAmount = 1f;
                fill.type = ProceduralBuilders.DeriveType(fill.sprite);
                (rt.anchorMin, rt.anchorMax) = _direction switch
                {
                    "horizontal" => (Vector2.zero, new Vector2(_value, 1f)),
                    "reverse-horizontal" => (new Vector2(1f - _value, 0f), Vector2.one),
                    "vertical" => (Vector2.zero, new Vector2(1f, _value)),
                    "reverse-vertical" => (new Vector2(0f, 1f - _value), Vector2.one),
                    _ => (Vector2.zero, new Vector2(_value, 1f)),
                };
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
            }
        }

        /// <summary>
        /// The frame's sprite, else the bg's, else 160×16. Read from what was declared, not from an Image:
        /// <c>ApplyCommon</c> sizes the control before <see cref="OnAfterApply"/>, so on the first pass no face exists yet.
        /// </summary>
        public override Vector2? GetNativeSize()
        {
            if (_frameSprite && _frameSpriteRef != null) return NativeOf(_frameSpriteRef);
            if (_bgSprite && _bgSpriteRef != null) return NativeOf(_bgSpriteRef);
            return new Vector2(160f, 16f);
        }

        /// <summary><c>Image.pixelsPerUnit</c>'s arithmetic: the sprite's pixels per unit over the canvas's reference (100 without one).</summary>
        private Vector2 NativeOf(Sprite sprite)
        {
            var canvas = RectTransform.GetComponentInParent<Canvas>();
            var reference = canvas != null ? canvas.referencePixelsPerUnit : 100f;
            var ppu = sprite.pixelsPerUnit / reference;
            return new Vector2(sprite.rect.width / ppu, sprite.rect.height / ppu);
        }

        // ── Faces ───────────────────────────────────────────────────────────────────────────

        /// <summary>The bg and fill faces' parent: <c>MaskWrapper</c> once a mask was needed, else the root.</summary>
        private RectTransform Layers => _maskWrapper != null ? _maskWrapper : RectTransform;

        private UnityImage EnsureBgImage()
        {
            if (_bgImage == null)
            {
                _bgImage = NewImageFace(BgName, Layers, _bgSprite ? _bgSpriteRef : null, _bgSpec);
                OrderFaces();
            }
            return _bgImage;
        }

        private UnityImage EnsureFillImage()
        {
            if (_fillImage == null)
            {
                _fillImage = NewImageFace(FillName, Layers, _fillSprite ? _fillSpriteRef : null, _fillSpec);
                OrderFaces();
            }
            return _fillImage;
        }

        private UnityImage EnsureFrameImage()
        {
            if (_frameImage == null)
            {
                _frameImage = NewImageFace(FrameName, RectTransform, _frameSprite ? _frameSpriteRef : null, _frameSpec);
                OrderFaces();
            }
            return _frameImage;
        }

        private ProceduralPanel BuildBgPanel()
        {
            _bgPanel = NewPanelFace(BgSurfaceName, Layers);
            OrderFaces();
            return _bgPanel;
        }

        private ProceduralPanel BuildFillPanel()
        {
            _fillPanel = NewPanelFace(FillSurfaceName, Layers);
            OrderFaces();
            return _fillPanel;
        }

        private ProceduralPanel BuildFramePanel()
        {
            _framePanel = NewPanelFace(FrameSurfaceName, RectTransform);
            OrderFaces();
            return _framePanel;
        }

        /// <summary>An Image face, click-through (PB-D16), built from the layer's recorded state.</summary>
        private UnityImage NewImageFace(string name, RectTransform parent, Sprite sprite, in ColorSpec colour)
        {
            var image = ProceduralBuilders.AddImage(parent, name, raycast: false);
            if (sprite != null)
            {
                image.sprite = sprite;
                ProceduralBuilders.AutoSlice(image);
            }
            if (!colour.Equals(White)) ColorApplier.Apply(image, colour);
            if (_tint != null) ImageTint.Apply(image, _tint);
            return image;
        }

        /// <summary>
        /// An SDF face: stretched over its parent, click-through like every layer of the bar. No
        /// <c>LayoutElement(ignoreLayout)</c> — that is for a surface under a host with a layout group, and neither
        /// the root nor <c>MaskWrapper</c> has one.
        /// </summary>
        private static ProceduralPanel NewPanelFace(string name, RectTransform parent)
        {
            var panel = ProceduralBuilders.AddChild(parent, name).gameObject.AddComponent<ProceduralPanel>();
            panel.SetRaycastTarget(false);
            return panel;
        }

        /// <summary>
        /// Puts the faces in drawing order — the bg's two, the fill's two, then the frame's two — whichever was built
        /// first. Under the root the wrapper, when there is one, holds the bg and fill faces at index 0; anything else
        /// hung on the root later stays above the faces.
        /// </summary>
        private void OrderFaces()
        {
            var index = 0;
            Place(_bgImage, ref index);
            Place(_bgPanel, ref index);
            Place(_fillImage, ref index);
            Place(_fillPanel, ref index);
            if (_maskWrapper != null) index = 1;
            Place(_frameImage, ref index);
            Place(_framePanel, ref index);
        }

        private static void Place(Component face, ref int index)
        {
            if (face == null) return;
            var t = face.transform;
            if (t.GetSiblingIndex() != index) t.SetSiblingIndex(index);
            index++;
        }

        private static void Show(Component face, bool on)
        {
            if (face != null && face.gameObject.activeSelf != on) face.gameObject.SetActive(on);
        }

        /// <summary>
        /// The wrapper the clip mask sits on, built the first time one is needed: stretched, first under the root, and
        /// the bg and fill faces built before it move in, in drawing order (their rects are local and the wrapper is
        /// the whole bar, so nothing moves on screen). The frame stays outside — it is never clipped.
        /// </summary>
        private RectTransform EnsureMaskWrapper()
        {
            if (_maskWrapper != null) return _maskWrapper;
            _maskWrapper = ProceduralBuilders.AddChild(RectTransform, MaskWrapperName);
            _maskWrapper.SetSiblingIndex(0);
            MoveIntoWrapper(_bgImage);
            MoveIntoWrapper(_bgPanel);
            MoveIntoWrapper(_fillImage);
            MoveIntoWrapper(_fillPanel);
            OrderFaces();
            return _maskWrapper;
        }

        private void MoveIntoWrapper(Component face)
        {
            if (face != null) face.transform.SetParent(_maskWrapper, worldPositionStays: false);
        }
    }
}
