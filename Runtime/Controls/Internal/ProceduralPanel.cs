using PromptUGUI.Application;
using PromptUGUI.Parser;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.UI;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// Draws a rounded rectangle — fill (optionally a vertical gradient), inner border, inner glow
    /// and outer glow — straight from a signed distance field, with no sprite involved. With
    /// <c>glass="true"</c> the fill becomes a blurred sample of the captured backdrop plus edge
    /// refraction and lighting; the shape, border and glow are the same SDF either way. Lazily
    /// attached by <see cref="Frame"/> the first time the author writes one of the procedural visual
    /// attributes; a Frame without them stays the pure RectTransform container it has always been.
    ///
    /// Performance shape (this is the whole point of the split between vertex and material data):
    /// <list type="bullet">
    /// <item>Colour / radius / border / glow-colour changes touch only the material, so a Variant
    /// flip or a colour tween never rebuilds the canvas mesh.</item>
    /// <item>Attribute writes only flag the material dirty; the parameters are resolved once per
    /// canvas rebuild (see <see cref="FlushParams"/>), so applying twenty-two attributes at
    /// instantiation costs one material lookup, not twenty-two.</item>
    /// <item>Geometry is dirtied only when the glow radius (which inflates the quad), the
    /// progress cut (<see cref="SetCut"/> — vertex data, so a value tween never touches the
    /// material) or overall visibility changes.</item>
    /// <item>A fully transparent panel emits no geometry at all — zero overdraw, which is the
    /// binding constraint on mobile UI.</item>
    /// <item><c>raycastTarget</c> is off by default and the owner decides: a Frame turns it on
    /// only for an authored <c>raycastTarget="true"</c>, a <see cref="ProceduralSurface"/> hands it
    /// the hit role of the Image it retires — both through <see cref="SetRaycastTarget"/>, never the
    /// bare property, so the decision survives a deferred <c>Awake</c>. Everything else stays out of
    /// the raycast list the EventSystem walks every pointer event (spec 2026-09-15 §3). A panel that
    /// draws nothing can still be a hit target — a transparent catcher with no geometry.</item>
    /// </list>
    /// </summary>
    // Graphic's own [RequireComponent(typeof(CanvasRenderer))] does NOT carry over to a subclass
    // added via AddComponent at runtime — without this the panel throws MissingComponentException
    // the first time uGUI rebuilds it, and draws nothing. Note that EditMode tests never run a
    // canvas rebuild, so only a real render (or CanvasRebuildTests) catches its absence.
    [RequireComponent(typeof(CanvasRenderer))]
    [NoAutoStaticsCleanup]
    internal sealed class ProceduralPanel : MaskableGraphic, ISelfGrayscale
    {
        private ColorSpec _fill = ColorSpec.Solid(Color.clear);
        private ColorSpec _borderColor = ColorSpec.Solid(Color.white);
        private ColorSpec _glowColor = ColorSpec.Solid(Color.white);
        private bool _glowColorExplicit;
        // No "explicit" twin: unlike the outer glow this one does not fall back to the fill, so
        // white IS the default rather than a stand-in for one (spec 2026-08-28 §5.4).
        private ColorSpec _innerGlowColor = ColorSpec.Solid(Color.white);
        private RadiusSpec _radius = RadiusSpec.Zero;
        private float _borderWidth;
        private float _glowSize;
        private float _innerGlowSize;
        // Exposure (spec 2026-09-12). 1 is "unlit" — the default has to be the identity, or every
        // panel in the library would light up.
        private float _intensity = IntensityAttrParser.Default;
        // The noise-fog layer (spec 2026-09-17 haze). Size 0 is "no fog"; the colour defaults to
        // white for the inner glow's reason (fog in the fill's own colour is invisible on an opaque
        // fill), and never follows the fill.
        private float _hazeSize;
        private ColorSpec _hazeColor = ColorSpec.Solid(Color.white);
        private float _hazeDrift;
        private float _hazeDensity = HazeDensityAttrParser.Default;
        // hazeSpace="self" (H-D9): sample the noise at the panel's own coordinates plus a seed, so
        // the fog travels with the panel. The seed is runtime state, not authored: see HazeSeed.
        private bool _hazeSelf;
        private bool _hazeSeeded;
        private Vector2 _hazeSeed;

        private bool _glass;
        private float _frost = GlassAttrParser.DefaultFrost;
        private float _depth = GlassAttrParser.DefaultDepth;
        private float _dispersion = GlassAttrParser.DefaultDispersion;
        private float _lightAngle = GlassAttrParser.DefaultLightAngle;
        private float _lightIntensity = GlassAttrParser.DefaultLightIntensity;
        private float _saturation = GlassAttrParser.DefaultSaturation;
        private float _noise = GlassAttrParser.DefaultNoise;

        // The progress cut (spec 2026-09-18 §5.2): the shape is intersected with a half-plane in
        // the shader, so <Progress> keeps its fill's rect at full size and drives the value here.
        // Vertex data, never a material parameter — see OnPopulateMesh.
        private float _cutCode;     // 0 = none; ±1 / ±2 flat along x / y; ±3 / ±4 round along x / y (+ fills towards +axis);
                                    // [5, 6) / [7, 8) radial flat / round-capped, the fraction = the sector's centre in turns
        private float _cutValue;    // linear: 0..1; radial: the half-angle in radians. Only meaningful while _cutCode != 0
        private bool _cutEmpty;     // value 0: nothing to draw — not even the glow along the start edge
        // <Cooldown> (spec 2026-10-13): the radial switch is a material key (the shader branches on
        // it so no other panel pays for a sector); the ring width is a style, so it is one too.
        private bool _radial;
        private float _ringWidth;

        private PanelParams _key;
        private bool _hasKey;
        private bool _paramsDirty = true;
        private bool _lastVisible;
        private float _lastGlowGeometry;
        private bool _countedAsGlass;
        private bool _suppressed;
        private bool _maskSource;
        private bool _grayed;

        private static bool _warnedFeedbackLoop;

        /// <summary>
        /// Set while this panel is a member of a <see cref="GlassGroupPanel"/>: the group draws the
        /// fused shape, so this panel contributes parameters but no geometry of its own.
        /// </summary>
        internal GlassGroupPanel Group { get; set; }

        private bool _raycastDecided;

        /// <summary>
        /// The owner's decision on the hit role (Frame.RaycastTarget for an authored
        /// <c>raycastTarget="true"</c>, ProceduralSurface for a control's retired hit layer). Goes
        /// through here rather than the bare property because Awake is NOT "at creation": a panel
        /// built under an inactive parent (a ScrollList row bound while its tab page is hidden) gets
        /// its Awake only when the parent is shown — after the owner already decided — and the
        /// click-through default in Awake used to clobber that, leaving a procedural Slider / Btn /
        /// catcher with no hit area at all (ssw_re_client 岗位页的滑块, 2026-09-16).
        /// </summary>
        internal void SetRaycastTarget(bool on)
        {
            _raycastDecided = true;
            raycastTarget = on;
        }

        protected override void Awake()
        {
            base.Awake();
            // Click-through until the owner says otherwise. uGUI's default is true, which is the
            // wrong default for a library where hit-testing is declared rather than painted. Only
            // while nobody has decided yet: see SetRaycastTarget for why Awake can run late.
            if (!_raycastDecided) raycastTarget = false;
        }

        protected override void OnEnable()
        {
            // A pinned fog takes a fresh seed each time the panel is shown — nobody saw it in
            // between, so nothing jumps. A virtual list's parked row is the case that needs it.
            _hazeSeeded = false;
            base.OnEnable();
            EnsureCanvasChannels();
            SyncGlassCount();
            // A block hidden by a Variant drops out of its weld group's fused shape and back in
            // again — the group has to re-pack either way.
            if (Group != null) Group.MarkMembersDirty();
            FlushParams();
        }

        protected override void OnDisable()
        {
            SyncGlassCount();
            if (Group != null) Group.MarkMembersDirty();
            base.OnDisable();
        }

        protected override void OnTransformParentChanged()
        {
            base.OnTransformParentChanged();
            EnsureCanvasChannels();
            WarnOnBackdropFeedbackLoop();
        }

        protected override void OnCanvasHierarchyChanged()
        {
            base.OnCanvasHierarchyChanged();
            EnsureCanvasChannels();
        }

        /// <summary>Re-arms the warn-once diagnostics; see <c>GlassRuntime</c>.</summary>
        internal static void ResetDiagnostics() => _warnedFeedbackLoop = false;

        protected override void OnDestroy()
        {
            // Leave the weld group before disappearing, so it never walks a destroyed member.
            var group = Group;
            Group = null;
            if (group != null) group.MarkMembersDirty();

            if (_countedAsGlass)
            {
                _countedAsGlass = false;
                GlassRuntime.PanelDeactivated();
            }
            if (_hasKey)
            {
                ProceduralMaterialCache.Release(_key);
                _hasKey = false;
            }
            base.OnDestroy();
        }

        /// <summary>
        /// The half-size input rides TEXCOORD1, which uGUI strips from the canvas mesh unless the
        /// Canvas opts in. Without this the shader reads zeros and every panel collapses.
        /// </summary>
        private void EnsureCanvasChannels()
        {
            var c = canvas;
            if (c == null) return;
            if ((c.additionalShaderChannels & AdditionalCanvasShaderChannels.TexCoord1) == 0)
                c.additionalShaderChannels |= AdditionalCanvasShaderChannels.TexCoord1;
        }

        // ---- authoring surface (called from Frame's [UIAttr] setters) ----

        public void SetFill(in ColorSpec fill)
        {
            _fill = fill;
            MarkDirty();
        }

        public void SetRadius(RadiusSpec radius)
        {
            _radius = radius;
            MarkDirty();
        }

        public void SetBorderWidth(float width)
        {
            _borderWidth = Mathf.Max(0f, width);
            MarkDirty();
        }

        public void SetBorderColor(Color color) => SetBorderColor(ColorSpec.Solid(color));

        public void SetBorderColor(in ColorSpec color)
        {
            _borderColor = color;
            MarkDirty();
        }

        public void SetGlowSize(float size)
        {
            _glowSize = Mathf.Max(0f, size);
            MarkDirty();
        }

        public void SetGlowColor(Color color) => SetGlowColor(ColorSpec.Solid(color));

        public void SetGlowColor(in ColorSpec color)
        {
            _glowColor = color;
            _glowColorExplicit = true;
            MarkDirty();
        }

        public void SetInnerGlowSize(float size)
        {
            _innerGlowSize = Mathf.Max(0f, size);
            MarkDirty();
        }

        public void SetInnerGlowColor(Color color) => SetInnerGlowColor(ColorSpec.Solid(color));

        public void SetInnerGlowColor(in ColorSpec color)
        {
            _innerGlowColor = color;
            MarkDirty();
        }

        /// <summary>
        /// Exposure of everything the panel paints; 1 = unchanged. Material-only: the curve
        /// brightens what is already drawn, so the geometry never changes for it.
        /// </summary>
        public void SetIntensity(float intensity)
        {
            _intensity = Mathf.Max(IntensityAttrParser.Min, intensity);
            MarkDirty();
        }

        /// <summary>Feature size of the fog's patches, px; 0 = no fog. Material-only, never geometry.</summary>
        public void SetHazeSize(float size)
        {
            _hazeSize = Mathf.Max(0f, size);
            MarkDirty();
        }

        /// <summary>The fog colour — a full gradient, which is also its directional mask (H-D2).</summary>
        public void SetHazeColor(in ColorSpec color)
        {
            _hazeColor = color;
            MarkDirty();
        }

        /// <summary>Flow speed in px per unscaled second; 0 = still.</summary>
        public void SetHazeDrift(float drift)
        {
            _hazeDrift = Mathf.Max(0f, drift);
            MarkDirty();
        }

        /// <summary>Coverage 0..1: sparse patches → the raw cloud field (H-D7).</summary>
        public void SetHazeDensity(float density)
        {
            _hazeDensity = Mathf.Clamp(density, HazeDensityAttrParser.Min, HazeDensityAttrParser.Max);
            MarkDirty();
        }

        /// <summary>
        /// Where the fog is sampled: the canvas (false, the default) or the panel itself (true,
        /// H-D9). Unlike the rest of the fog this one is also geometry — the seed rides
        /// <c>uv0.zw</c> — so a change rebuilds the quad.
        /// </summary>
        public void SetHazeSpace(bool self)
        {
            if (_hazeSelf == self) return;
            _hazeSelf = self;
            MarkDirty();
            SetVerticesDirty();
        }

        public void SetGlass(bool glass)
        {
            if (_glass == glass) return;
            _glass = glass;
            SyncGlassCount();
            WarnOnBackdropFeedbackLoop();
            // Membership in a weld group is decided by this flag, and ReSolve applies the container
            // before its children — so the group has already synced against the old value and only
            // finds out if we tell it.
            NotifyWeldGroup();
            MarkDirty();
        }

        /// <summary>
        /// Tells the weld group covering this panel that its membership may have changed. When the
        /// panel is already a member the group is known; when it is turning glass ON for the first
        /// time it is not, so the group is looked up among the parent's children — that is where
        /// <see cref="GlassGroupPanel.Attach"/> puts it.
        /// </summary>
        private void NotifyWeldGroup()
        {
            var group = Group;
            if (group == null)
            {
                var parent = transform.parent;
                if (parent == null) return;
                for (var i = 0; i < parent.childCount; i++)
                    if (parent.GetChild(i).TryGetComponent<GlassGroupPanel>(out var found))
                    {
                        group = found;
                        break;
                    }
            }
            if (group != null) group.RequestMemberRescan();
        }

        /// <summary>
        /// <c>&lt;Cooldown thickness&gt;</c> (spec 2026-10-13 §5.3): draws a band this wide along
        /// the shape's own edge instead of the solid shape — a ring on a circle, a rounded-square
        /// ring on a rounded square. Material-only; 0 (or less) is the solid shape.
        /// </summary>
        public void SetRingWidth(float width)
        {
            width = Mathf.Max(0f, width);
            if (Mathf.Approximately(width, _ringWidth)) return;
            _ringWidth = width;
            MarkDirty();
        }

        public void SetFrost(float v) { _frost = v; MarkDirty(); }
        public void SetDepth(float v) { _depth = v; MarkDirty(); }
        public void SetDispersion(float v) { _dispersion = v; MarkDirty(); }
        public void SetLightAngle(float v) { _lightAngle = v; MarkDirty(); }
        public void SetLightIntensity(float v) { _lightIntensity = v; MarkDirty(); }
        public void SetSaturation(float v) { _saturation = v; MarkDirty(); }
        public void SetNoise(float v) { _noise = v; MarkDirty(); }

        internal bool IsGlass => _glass;

        /// <summary>
        /// The fill as last authored — what the Frame / surface painted. Read by
        /// <see cref="ColorApplier.Peek"/>: on a panel the colour lives in the material and
        /// <c>Graphic.color</c> is only the multiplier (white at rest), so a state reactor that
        /// peeked <c>Graphic.color</c> for its fallback base would paint white into the fill.
        /// </summary>
        internal ColorSpec Fill => _fill;

        /// <summary>The shape — what a layer drawn over this one copies (a hold fill, spec 2026-12-13-btn-hold §8.1).</summary>
        internal RadiusSpec Radius => _radius;

        /// <summary>Whether the default disabled look is on (<see cref="SetDisabledGrayscale"/>).</summary>
        internal bool IsGrayscaled => _grayed;

        /// <summary>
        /// The glass values as written, regardless of whether glass mode is on. A weld container is
        /// not itself glass but carries the group-level parameters, so the group reads them here —
        /// <see cref="CurrentParams"/> deliberately zeroes them outside glass mode to protect the
        /// material cache.
        /// </summary>
        internal GlassParams RawGlassParams => new(_frost, _depth, _dispersion, _lightAngle,
                                                   _lightIntensity, _saturation, _noise);

        // Test observability — EditMode asserts read the resolved parameters without needing a
        // canvas rebuild to have run.
        internal PanelParams CurrentParams => BuildParams();
        internal bool IsPanelVisible => ComputeVisible();
        internal bool IsSuppressed => _suppressed;

        /// <summary>Runs the geometry pass on demand — EditMode has no canvas rebuild loop.</summary>
        internal void BuildMeshForTests(VertexHelper vh) => OnPopulateMesh(vh);

        private float _tiltPad;

        /// <summary>
        /// Room past the rect for a panel on a turned carousel card (spec 2026-12-13-carousel-tilt TILT-D16): a slanted
        /// edge anti-aliases over a band that is half outside the rect, and a quad that ends at the rect cuts that half
        /// off — the edge turns into stairs. Local units; 0 = none.
        /// </summary>
        internal void SetTiltPad(float pad)
        {
            pad = Mathf.Max(0f, pad);
            if (Mathf.Abs(pad - _tiltPad) < 1e-3f) return;
            _tiltPad = pad;
            SetVerticesDirty();
        }

        // ---- cloning ----

        /// <summary>
        /// Takes over another panel's authored parameters. Everything here is a private,
        /// non-serialized field, so <c>Object.Instantiate</c> hands a clone a blank panel — the
        /// <c>TMP_Dropdown</c> popup, cloned from its Template on every Show, is exactly that case
        /// (2026-09-12 spec §5.5). Runtime state (grayed / mask-source / suppressed / weld group)
        /// is deliberately not copied: the clone's own drivers set those.
        /// </summary>
        internal void CopyStateFrom(ProceduralPanel source)
        {
            if (source == null || source == this) return;
            _fill = source._fill;
            _borderColor = source._borderColor;
            _glowColor = source._glowColor;
            _glowColorExplicit = source._glowColorExplicit;
            _innerGlowColor = source._innerGlowColor;
            _radius = source._radius;
            _borderWidth = source._borderWidth;
            _glowSize = source._glowSize;
            _innerGlowSize = source._innerGlowSize;
            _intensity = source._intensity;
            _hazeSize = source._hazeSize;
            _hazeColor = source._hazeColor;
            _hazeDrift = source._hazeDrift;
            _hazeDensity = source._hazeDensity;
            _ringWidth = source._ringWidth;
            if (_hazeSelf != source._hazeSelf)
            {
                // The seed is not copied: it is where THIS panel was first drawn, taken by its own
                // first mesh pass.
                _hazeSelf = source._hazeSelf;
                SetVerticesDirty();
            }
            _frost = source._frost;
            _depth = source._depth;
            _dispersion = source._dispersion;
            _lightAngle = source._lightAngle;
            _lightIntensity = source._lightIntensity;
            _saturation = source._saturation;
            _noise = source._noise;
            // Through the setter: glass membership is counted and the weld group notified.
            SetGlass(source._glass);
            MarkDirty();
            FlushParams();
        }

        /// <summary>
        /// Copies every panel under <paramref name="source"/> onto the panel at the same hierarchy
        /// path under <paramref name="clone"/>. The clone is an <c>Instantiate</c> of the source, so
        /// the two trees have identical shape and sibling order.
        /// </summary>
        internal static void CopyStateToClone(Transform source, Transform clone)
        {
            if (source == null || clone == null) return;
            foreach (var panel in source.GetComponentsInChildren<ProceduralPanel>(true))
            {
                var target = Mirror(panel.transform, source, clone);
                if (target != null && target.TryGetComponent<ProceduralPanel>(out var twin))
                    twin.CopyStateFrom(panel);
            }
        }

        private static Transform Mirror(Transform node, Transform sourceRoot, Transform cloneRoot)
        {
            if (node == sourceRoot) return cloneRoot;
            var parent = node.parent;
            if (parent == null) return null;
            var mirroredParent = Mirror(parent, sourceRoot, cloneRoot);
            if (mirroredParent == null) return null;
            var index = node.GetSiblingIndex();
            return index < mirroredParent.childCount ? mirroredParent.GetChild(index) : null;
        }

        // ---- rendering ----

        private PanelParams BuildParams()
        {
            // An unset glowColor follows the fill so `glow="12"` alone reads as "this shape glows",
            // not "this shape gets a white halo".
            // It takes the WHOLE fill ramp — direction, stops, curves — at full alpha, so a gradient fill
            // glows in its own gradient (spec 2026-09-17 LG-D4).
            var glow = _glowColorExplicit
                ? _glowColor
                : (_fill.AnyVisible ? _fill.Opaque() : ColorSpec.Solid(Color.white));

            // Glass values are zeroed when the mode is off: they change nothing about how an opaque
            // panel draws, so letting them into the key would split the material cache into entries
            // that render identically — two draw calls where there should be one.
            GlassParams glassParams = _glass
                ? new GlassParams(_frost, _depth, _dispersion, _lightAngle,
                                  _lightIntensity, _saturation, _noise)
                : GlassParams.None;

            var fill = _fill;
            var border = _borderColor;
            var innerGlow = _innerGlowColor;
            // Glass paints the backdrop, which is not light the surface emits, so exposure has no
            // meaning there (spec 2026-09-12 §5.4); and a disabled control has to read as inert —
            // greyed AND lit is a white-hot grey panel that reads as switched on (§5.5). Both are
            // folded into the key rather than the shader so panels differing only in a value that
            // cannot show keep sharing one material.
            var intensity = _glass || _grayed ? IntensityAttrParser.Default : _intensity;
            // The fog lies on the pane's body (backdrop + tint) exactly as it lies on a fill — both
            // shaders composite it in the same slot (H-D8) — so glass keeps it; only a weld group
            // has no fog layer, and there the member panel is suppressed and draws nothing at all.
            // While the size is 0 the colour and the drift are canonicalised so a stray hazeColor=
            // never splits the cache. Disabled fog stops flowing (H-D5): grey but still moving reads
            // as alive, and a disabled control has to read as inert.
            var hazeSize = _hazeSize;
            var haze = hazeSize > 0f ? _hazeColor : ColorSpec.Solid(Color.white);
            var hazeDrift = hazeSize > 0f && !_grayed ? _hazeDrift : 0f;
            var hazeDensity = hazeSize > 0f ? _hazeDensity : HazeDensityAttrParser.Default;
            var hazeSelf = hazeSize > 0f && _hazeSelf;
            if (_grayed)
            {
                // Disabled greying has to happen HERE, inside the parameters, not by swapping the
                // material for UI-Grayscale the way DisabledGrayscaleController does for a plain
                // Image: this material carries the shape, the border and the glass, and replacing it
                // erases all three. It would also be a losing fight — FlushParams writes the cached
                // material back on the next parameter change and would undo the greying in turn.
                fill = fill.Desaturate();
                border = border.Desaturate();
                glow = glow.Desaturate();
                innerGlow = innerGlow.Desaturate();
                if (hazeSize > 0f) haze = haze.Desaturate();
                if (_glass)
                    // Grey glass AND thin glass: dropping saturation alone still reads as a live,
                    // refracting pane. A disabled control should look inert, so the bevel goes too.
                    glassParams = new GlassParams(_frost, _depth * DisabledGlassDepth, _dispersion,
                                                  _lightAngle, _lightIntensity * DisabledGlassLight,
                                                  0f, _noise);
            }

            return new PanelParams(fill, border, glow, innerGlow, _radius,
                                   _borderWidth, _glowSize, _innerGlowSize, _glass, glassParams,
                                   intensity, haze, hazeSize, hazeDrift, hazeDensity, hazeSelf,
                                   _ringWidth, _radial);
        }

        /// <summary>
        /// Hands drawing over to a <see cref="GlassGroupPanel"/> (or takes it back). A suppressed
        /// panel emits no geometry and holds no material — it exists only to carry its parameters
        /// into the group, while staying a normal RectTransform for layout and children.
        /// </summary>
        /// <summary>
        /// The default disabled look for a procedural surface: desaturated, and for glass also
        /// thinner and less lit. Driven by <c>DisabledGrayscaleController</c>, which greys plain
        /// Graphics by material swap — a swap this panel cannot survive (see <see cref="BuildParams"/>).
        /// </summary>
        public void SetDisabledGrayscale(bool value)
        {
            if (_grayed == value) return;
            _grayed = value;
            MarkDirty();
            FlushParams();
        }

        private const float DisabledGlassDepth = 0.35f;
        private const float DisabledGlassLight = 0.35f;

        /// <summary>
        /// Marks the panel as the mask source of a stencil <see cref="UnityEngine.UI.Mask"/> on the
        /// same GameObject. Driven by <c>Frame.ReconcileMask</c>; see <see cref="ComputeVisible"/>
        /// for why it matters.
        /// </summary>
        internal void SetMaskSource(bool value)
        {
            if (_maskSource == value) return;
            _maskSource = value;
            _lastVisible = ComputeVisible();
            SetVerticesDirty();
        }

        /// <summary>
        /// The progress cut (spec 2026-09-18 §5.2): keeps the part of the shape from its start edge
        /// up to <paramref name="value"/> of the way along <paramref name="direction"/> — one of
        /// the four axis vectors, the sign saying which way the fill grows — and discards the rest
        /// INSIDE the SDF. Border, glows, haze and glass refraction all follow the cut edge, and
        /// nothing is clipped by a stencil, so the glow escapes on every side and wraps the edge.
        ///
        /// <para>Two styles, the two meanings <c>&lt;Progress mode&gt;</c> already has for a bitmap
        /// fill. <paramref name="round"/> = <c>mode="scale"</c>: the shape itself shrinks to the cut
        /// line, corners included — the radius clamps to the shorter box, so a pill bar's leading
        /// end stays a half-circle (a stretched 9-slice keeps both rounded ends the same way). Flat
        /// = <c>mode="fill"</c>: the whole shape intersected with a half-plane, a straight leading
        /// edge (<c>Image.fillAmount</c>'s crop). The colour ramps are laid along the whole rect in
        /// both — the cut is a shape, not a colour.</para>
        ///
        /// <para>Vertex data only (<c>uv1.zw</c>; the offset needs the rect and is resolved in
        /// <see cref="OnPopulateMesh"/>), so a value tween dirties the four-vertex quad and never
        /// walks the material cache. <c>0</c> emits no geometry at all — the cut line would sit on
        /// the start edge, and the half-pixel AA band plus the outer glow would still draw a line
        /// there. <c>1</c> is encoded as no cut: it is the uncut shape, minus the edge-on-edge
        /// float fuss.</para>
        /// </summary>
        internal void SetCut(Vector2 direction, float value, bool round = false)
        {
            value = Mathf.Clamp01(value);
            var axis = Mathf.Abs(direction.x) >= Mathf.Abs(direction.y) ? 1f : 2f;
            var sign = (axis == 1f ? direction.x : direction.y) >= 0f ? 1f : -1f;
            var code = sign * (axis + (round ? 2f : 0f));
            var empty = value <= 0f;
            if (value >= 1f) code = 0f;

            if (code == _cutCode && empty == _cutEmpty && Mathf.Approximately(value, _cutValue)) return;
            _cutCode = code;
            _cutValue = value;
            _cutEmpty = empty;
            _lastVisible = ComputeVisible();
            SetVerticesDirty();
        }

        /// <summary>
        /// The radial cut (spec 2026-10-13 §5.2) — what <c>&lt;Cooldown&gt;</c> draws with: keeps the
        /// sector centred on <paramref name="centreTurns"/> (0 = straight up, growing clockwise,
        /// wrapped to one turn) that reaches <paramref name="halfAngle"/> radians to either side,
        /// and discards the rest INSIDE the SDF. The whole shape is cut, so a square is swept
        /// corners and all; border, glows and haze follow the two cut edges.
        ///
        /// <para><paramref name="roundCap"/> gives the ends of a RING (<see cref="SetRingWidth"/>)
        /// half-circle caps; the shader only has an exact form for a circular ring, so the caller
        /// asks for it only when the shape is a circle.</para>
        ///
        /// <para>Vertex data like <see cref="SetCut"/>: a sweep re-emits four vertices and never
        /// touches the material — except the first call, which turns on the radial switch in the
        /// material key (<see cref="ClearCut"/> turns it off). A half-angle of 0 emits no geometry;
        /// π is encoded as no cut.</para>
        /// </summary>
        internal void SetRadialCut(float centreTurns, float halfAngle, bool roundCap = false)
        {
            halfAngle = Mathf.Clamp(halfAngle, 0f, Mathf.PI);
            var turns = centreTurns - Mathf.Floor(centreTurns);
            if (turns >= 1f) turns = 0f;
            var code = (roundCap ? 7f : 5f) + turns;
            var empty = halfAngle <= 0f;
            if (halfAngle >= Mathf.PI) code = 0f;

            if (!_radial)
            {
                _radial = true;
                MarkDirty();
            }

            if (code == _cutCode && empty == _cutEmpty && Mathf.Approximately(halfAngle, _cutValue)) return;
            _cutCode = code;
            _cutValue = halfAngle;
            _cutEmpty = empty;
            _lastVisible = ComputeVisible();
            SetVerticesDirty();
        }

        /// <summary>Back to the uncut shape; the spelling for a panel that stops being a progress fill.</summary>
        internal void ClearCut()
        {
            if (_radial)
            {
                _radial = false;
                MarkDirty();
            }
            if (_cutCode == 0f && !_cutEmpty) return;
            _cutCode = 0f;
            _cutValue = 0f;
            _cutEmpty = false;
            _lastVisible = ComputeVisible();
            SetVerticesDirty();
        }

        internal void SetSuppressed(bool suppressed)
        {
            if (_suppressed == suppressed) return;
            _suppressed = suppressed;

            if (suppressed && _hasKey)
            {
                ProceduralMaterialCache.Release(_key);
                _hasKey = false;
                m_Material = null;
            }
            _paramsDirty = true;
            _lastVisible = ComputeVisible();
            SetVerticesDirty();
            SetMaterialDirty();
        }

        private bool ComputeVisible()
        {
            if (_suppressed) return false;
            // 0 % of a progress fill is nothing at all — see SetCut.
            if (_cutEmpty) return false;
            // A stencil mask source has to emit geometry even when it paints nothing: the stencil is
            // written by its fragments, so culling it for being invisible clips every child away.
            // That is precisely the invisible-rounded-clipper form (mask="self" showMask="false"
            // with no fill), which is the most useful one.
            if (_maskSource) return true;
            // The blurred backdrop is itself the visual, so a glass panel with no fill still draws.
            if (_glass) return true;
            if (_fill.AnyVisible) return true;
            if (_borderWidth > 0f && _borderColor.AnyVisible) return true;
            if (_glowSize > 0f) return true;
            // A ring of light with no fill behind it is a legitimate look, same standing as the
            // border-only hollow box above.
            if (_innerGlowSize > 0f && _innerGlowColor.AnyVisible) return true;
            // A patch of light in an otherwise empty rect, same standing as the ring above.
            if (_hazeSize > 0f && _hazeColor.AnyVisible) return true;
            return false;
        }

        private void SyncGlassCount()
        {
            var shouldCount = _glass && isActiveAndEnabled;
            if (shouldCount == _countedAsGlass) return;
            _countedAsGlass = shouldCount;
            if (shouldCount) GlassRuntime.PanelActivated();
            else GlassRuntime.PanelDeactivated();
        }

        /// <summary>
        /// Records that the parameters changed, without touching the material. Resolving is deferred
        /// to <see cref="FlushParams"/> so a run of attribute writes — instantiation applies up to
        /// twenty-two of them — collapses into a single cache lookup.
        /// </summary>
        private void MarkDirty()
        {
            _paramsDirty = true;
            if (Group != null) Group.MarkMembersDirty();

            var visible = ComputeVisible();
            if (visible != _lastVisible || !Mathf.Approximately(_glowSize, _lastGlowGeometry))
            {
                _lastVisible = visible;
                _lastGlowGeometry = _glowSize;
                SetVerticesDirty();
            }

            SetMaterialDirty();
        }

        protected override void OnRectTransformDimensionsChange()
        {
            base.OnRectTransformDimensionsChange();
            // The group packs every member's rect into its uniforms, so a member that moves or
            // resizes has to re-publish. Its own geometry is rect-relative and needs nothing.
            if (Group != null) Group.MarkMembersDirty();
        }

        /// <summary>
        /// Resolves the current parameters into a shared material. Called once per canvas rebuild,
        /// and eagerly by <c>Frame.OnAfterApply</c> so freshly instantiated panels have their
        /// material before anything renders.
        /// </summary>
        /// <param name="fromRebuild">
        /// True when called from <see cref="UpdateMaterial"/>. Re-registering for a graphic rebuild
        /// from inside the rebuild loop makes uGUI complain, so the dirty flag is skipped there —
        /// the caller is already about to push the material through.
        /// </param>
        internal void FlushParams(bool fromRebuild = false)
        {
            if (_suppressed) return;
            if (!_paramsDirty && _hasKey) return;
            _paramsDirty = false;

            var next = BuildParams();
            if (_hasKey && next.Equals(_key)) return;

            // Acquire before release so a shared material never drops to zero refs and back.
            var mat = ProceduralMaterialCache.Acquire(next);
            if (_hasKey) ProceduralMaterialCache.Release(_key);
            _key = next;
            _hasKey = true;

            // Assign the backing field rather than the `material` property: the property setter
            // calls SetMaterialDirty, which would re-enter this during a canvas rebuild.
            m_Material = mat;
            if (!fromRebuild) SetMaterialDirty();
        }

        protected override void UpdateMaterial()
        {
            FlushParams(fromRebuild: true);
            base.UpdateMaterial();
        }

        /// <summary>
        /// A glass panel on a canvas rendered <em>by</em> the capture camera samples a backdrop that
        /// already contains itself — the feedback smears over a few frames. Not an error (a
        /// multi-camera rig can legitimately capture a different camera), so it warns once.
        /// </summary>
        private void WarnOnBackdropFeedbackLoop()
        {
            if (!_glass || _warnedFeedbackLoop) return;
            var c = canvas;
            if (c == null || c.renderMode == RenderMode.ScreenSpaceOverlay) return;
            var capture = GlassRuntime.Camera != null ? GlassRuntime.Camera : Camera.main;
            if (capture == null || c.worldCamera != capture) return;

            _warnedFeedbackLoop = true;
            UILog.Warn(this,
                $"PromptUGUI: glass Frame '{name}' is on a canvas rendered by the same camera the " +
                "glass backdrop is captured from, so it will sample a blurred copy of itself and " +
                "smear over successive frames. Put glass Screens on an Overlay canvas (the default) " +
                "and give UI that should appear blurred behind them CanvasMode.Camera, or point " +
                "UI.Glass.Camera at a different camera.");
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            if (!ComputeVisible()) return;

            var r = GetPixelAdjustedRect();
            var hx = r.width * 0.5f;
            var hy = r.height * 0.5f;
            var cx = r.x + hx;
            var cy = r.y + hy;

            // Only a glow — or a turned carousel card's slanted edge (SetTiltPad) — needs the quad to
            // reach past the rect; without one the geometry stays exactly the layout rect so there is
            // no transparent overdraw around every panel.
            var pad = Mathf.Max(_glowSize, _tiltPad);
            var ex = hx + pad;
            var ey = hy + pad;

            // uv1.zw carry the progress cut: the axis code and the cut line's signed distance from
            // the rect's centre, (2·value − 1) · half-size along that axis — so 0.5 cuts on the
            // centre line and the shader needs nothing but a dot product. Code 0 (every panel
            // that is not a progress fill) leaves the channels at zero, and PuguiSdCut treats
            // that as "no cut" — bit-for-bit what those panels always drew.
            // A radial code carries its half-angle as is — it needs no rect.
            var cutOffset = 0f;
            if (_cutCode > 4.5f) cutOffset = _cutValue;
            else if (_cutCode != 0f)
            {
                var axis = Mathf.Abs(_cutCode);
                if (axis > 2.5f) axis -= 2f;    // round codes sit two above the flat ones
                cutOffset = (2f * _cutValue - 1f) * (axis < 1.5f ? hx : hy);
            }
            // A round cap is exact only on a circular ring (the shader's sdArc), and whether this is
            // one depends on the rect — so it is settled here, where the rect is known, and a resize
            // re-decides it. Anything else gets the flat-ended form of the same sector.
            var cutCode = _cutCode;
            if (cutCode > 6.5f && !IsCircularRing(hx, hy))
            {
                cutCode -= 2f;
                WarnRoundCapOnce();
            }
            var half = new Vector4(hx, hy, cutCode, cutOffset);
            var tint = (Color32)color;

            // uv0.zw carry the seed of a pinned fog (hazeSpace="self", H-D9): vertex data like the
            // half-size, so it differs per panel without splitting the material. A canvas-space
            // panel leaves them at zero — the vertex stream every panel has always had.
            var seed = _hazeSelf ? HazeSeed(cx, cy) : Vector2.zero;

            var v = UIVertex.simpleVert;
            v.color = tint;
            v.uv1 = half;

            v.position = new Vector3(cx - ex, cy - ey);
            v.uv0 = new Vector4(-ex, -ey, seed.x, seed.y);
            vh.AddVert(v);

            v.position = new Vector3(cx - ex, cy + ey);
            v.uv0 = new Vector4(-ex, ey, seed.x, seed.y);
            vh.AddVert(v);

            v.position = new Vector3(cx + ex, cy + ey);
            v.uv0 = new Vector4(ex, ey, seed.x, seed.y);
            vh.AddVert(v);

            v.position = new Vector3(cx + ex, cy - ey);
            v.uv0 = new Vector4(ex, -ey, seed.x, seed.y);
            vh.AddVert(v);

            vh.AddTriangle(0, 1, 2);
            vh.AddTriangle(2, 3, 0);
        }

        /// <summary>A ring on a square rect whose corners make it a circle (<c>pill</c>, or a radius reaching half the side).</summary>
        private bool IsCircularRing(float hx, float hy)
        {
            if (_ringWidth <= 0f || Mathf.Abs(hx - hy) >= 0.5f) return false;
            if (_radius.Shape == PanelShape.Pill) return true;
            if (_radius.Shape != PanelShape.None) return false;
            var r = Mathf.Min(hx, hy) - 0.5f;
            return Covers(_radius.TopLeftCorner, r) && Covers(_radius.TopRightCorner, r)
                && Covers(_radius.BottomRightCorner, r) && Covers(_radius.BottomLeftCorner, r);
        }

        private static bool Covers(in CornerSpec corner, float r) => corner.Kind == CornerKind.Round && corner.Width >= r;

        private bool _warnedRoundCap;

        private void WarnRoundCapOnce()
        {
            if (_warnedRoundCap) return;
            _warnedRoundCap = true;
            UILog.Warn(this,
                "PromptUGUI: cap=\"round\" is drawn only on a circular ring — thickness= on a square rect " +
                "with radius=\"pill\". This shape gets flat ends (PUI-CD-ROUND-CAP).");
        }

        /// <summary>
        /// The seed of a pinned fog (H-D9): the rect centre's position in the root canvas — the
        /// space a canvas-sampled fog reads — so local + seed IS the canvas position at this moment
        /// and the picture does not change until the panel moves. Taken on the first mesh pass after
        /// the panel is shown, then kept: re-seeding on a later rebuild (a hover tint, a resize, a
        /// row that moved) would make the fog jump on screen.
        ///
        /// <para>Scrolling is taken back out: inside a <see cref="ScrollRect"/>'s content the seed is
        /// where the panel would sit with that list at its start. Otherwise the seed would be a
        /// screen slot, and every row a list draws into the same slot — each new message of a chat
        /// stuck to its end, rows bound while the list is scrolled by whole rows — would get the same
        /// fog as the row that was there first. A list at its start, and everything outside a list,
        /// is unaffected.</para>
        /// </summary>
        private Vector2 HazeSeed(float cx, float cy)
        {
            if (_hazeSeeded) return _hazeSeed;
            var c = canvas;
            var root = c != null ? c.rootCanvas.transform : null;
            var world = transform.TransformPoint(new Vector3(cx, cy));
            for (var t = transform.parent; t != null && t != root; t = t.parent)
            {
                if (!t.TryGetComponent<ScrollRect>(out var scroll)) continue;
                var content = scroll.content;
                // The list's own surface sits outside its content and does not scroll.
                if (content == null || content.parent == null || !transform.IsChildOf(content)) continue;
                world -= content.parent.TransformVector(content.anchoredPosition);
            }
            _hazeSeed = root != null ? (Vector2)root.InverseTransformPoint(world) : (Vector2)world;
            _hazeSeeded = true;
            return _hazeSeed;
        }

        /// <summary>The pinned fog's seed if one has been taken by a mesh pass; test observability.</summary>
        internal Vector2? HazeSeedForTests => _hazeSeeded ? _hazeSeed : (Vector2?)null;
    }
}
