using System;
using PromptUGUI.Application;
using PromptUGUI.Controls.Internal;
using PromptUGUI.Registry;
using R3;
using TMPro;
using UnityEngine;
using UnityImage = UnityEngine.UI.Image;

namespace PromptUGUI.Controls
{
    public sealed class Btn : ProceduralControl, IPointerEventSource, ISfxActivationSink, Internal.IStateOffsetHost
    {
        private UnityImage _bg;
        private PuiButton _btn;
        private TMP_Text _autoLabel;
        private string _fontType = "default";
        // Label fit. Held, because a style shared with icon buttons may set these on a <Btn> that has no
        // label (yet) — writing them must not create one. _labelSize is the authored size: the TMP's own
        // fontSize is where the last fit landed (see TextFit).
        private float _labelSize = DefaultLabelSize;
        private bool _labelWrap = true;
        private bool _labelAutosize;
        private readonly Subject<Unit> _click = new();
        private PointerEventRelay _pointerRelay;
        private Sprite _pressedSprite;
        private bool _pressedSpriteAuthored;
        // bg 在无 state override 时的 Image.Type：默认皮肤=Tiled，作者 sprite= 后由 AutoSlice 决定。
        private UnityImage.Type _baseType;
        private Sprite _disabledSprite;
        private IDisposable _stateSpriteSub;
        private StateTintReactor _bgReactor;

        // Absolute per-state bg colours (set targetGraphic). Resolved in OnAfterApply.
        private string _hoverColor;
        private string _pressedColor;
        private string _disabledColor;
        // Relative per-state multipliers (fan out to bg + descendants). Resolved in OnAfterApply.
        private string _hoverModulate;
        private string _pressedModulate;
        private string _disabledModulate;
        // Press-offset: content-holder shift while Pressed. _offsetHolder lazily created by
        // StateOffsetInstaller (full-stretch wrapper around the content; bg stays on this GO).
        private Vector2? _pressedOffset;
        private RectTransform _offsetHolder;

        private const float HorizontalPadding = 16f;
        private const float VerticalPadding = 6f;
        private const float MinTapHeight = 44f;
        private const float DefaultIconBtnWidth = 80f;
        private const float DefaultLabelSize = 24f;  // 默认 prefab Button label 字号；AddText 默认 14 是 Toggle/Dropdown 字号
        // The label's rect is the whole button, so a fitted text would run from border to border; this
        // keeps it off both, in em of the authored size.
        private const float FitInset = 0.3f;

        private PointerEventRelay EnsureRelay()
            => _pointerRelay ??= GameObject.AddComponent<PointerEventRelay>();

        public Observable<Unit> OnPointerEnter => EnsureRelay().OnPointerEnter;
        public Observable<Unit> OnPointerExit => EnsureRelay().OnPointerExit;
        public Observable<Unit> OnPointerDown => EnsureRelay().OnPointerDown;

        // <Btn> keeps its background Image on its own node, so the procedural surface becomes a
        // child of the Btn itself and covers exactly the same rect.
        private protected override GameObject SurfaceHost => GameObject;
        private protected override UnityEngine.UI.Selectable SurfaceSelectable => _btn;

        public override void OnAttached()
        {
            _bg = GameObject.GetComponent<UnityImage>() ?? GameObject.AddComponent<UnityImage>();
            _bg.color = PromptUGUI.Controls.Internal.ProceduralBuilders.DefaultBtnColor;
            PromptUGUI.Controls.Internal.ProceduralBuilders.ApplyDefaultSlicedSprite(_bg);
            _baseType = _bg.type;
            _btn = GameObject.GetComponent<PuiButton>() ?? GameObject.AddComponent<PuiButton>();
            _btn.targetGraphic = _bg;
            _btn.SfxSink = this;
            _btn.onClick.AddListener(() => _click.OnNext(Unit.Default));
            _stateSpriteSub = _btn.OnState.Subscribe(ApplyStateSprite);
            Internal.LocaleFonts.Add(this);
        }

        /// <summary>
        /// Broadcasts this Btn's uGUI interaction state (Normal / Hover / Pressed / Disabled).
        /// Descendants and C# can subscribe to react to press / hover beyond the single
        /// <c>targetGraphic</c> that Selectable's ColorTint drives. The underlying
        /// <see cref="ReactiveProperty{T}"/> replays the current value (Normal at start) to
        /// new subscribers.
        /// </summary>
        public Observable<InteractState> OnState => _btn.OnState;

        // Children parent into the press-offset holder when it exists (so Add blocks land inside too),
        // else directly onto this GO (identical to the default Control behaviour — no holder, no cost).
        protected internal override Transform ChildHostTransform
            => _offsetHolder != null ? _offsetHolder : RectTransform;

        void Internal.IStateOffsetHost.EnsureOffsetHolder()
            => _offsetHolder = StateOffsetInstaller.EnsureHolder(GameObject, _offsetHolder);

        /// <summary>
        /// Runtime override so setting <see cref="Interactable"/> from code (e.g. a modal
        /// <c>Configure</c> hook gating the OK button) also drives the underlying
        /// <see cref="UnityEngine.UI.Button"/> — greying it out + emitting
        /// <see cref="InteractState.Disabled"/> — not just the base CanvasGroup. Mirrors the
        /// XML-attr path (<see cref="OnAfterApply"/>), so code-applied and Variant-applied
        /// disables look identical. The CanvasGroup side (from base) still blocks raycasts.
        /// </summary>
        public override bool Interactable
        {
            get => base.Interactable;
            set
            {
                base.Interactable = value;
                if (_btn != null) _btn.interactable = value;
            }
        }

        /// <summary>
        /// Bridges the common <c>interactable</c> attribute (already applied by
        /// <see cref="ControlAttributeApplier"/> via <c>ApplyCommon</c> → base
        /// <see cref="Control.Interactable"/>, CanvasGroup-backed) to the underlying
        /// <see cref="UnityEngine.UI.Button"/>. Setting <c>Button.interactable = false</c>
        /// synchronously runs <c>DoStateTransition(Disabled)</c>, so <see cref="OnState"/>
        /// emits <see cref="InteractState.Disabled"/>. Runs after every <c>ApplyCommon</c>
        /// (initial apply + each Variant ReSolve), composing with — not replacing — the
        /// CanvasGroup behaviour.
        /// </summary>
        internal override void OnAfterApply()
        {
            base.OnAfterApply();
            _btn.interactable = Interactable;
            _offsetHolder = StateOffsetInstaller.Install(GameObject, _offsetHolder, new StateOffsetSet(_pressedOffset, null),
                                                         needHolder: _holdShake > 0f);
            // Before the state visuals: a hold fill built here is part of the background they fan out to.
            ReconcileHoldFill();
            ReconcileHoldShake();
            InstallStateVisuals();
        }

        private void InstallStateVisuals()
        {
            var abs = StateColorSet.ResolveAbsolutes(_hoverColor, _pressedColor, null, _disabledColor);
            var mod = StateColorSet.ResolveModulates(_hoverModulate, _pressedModulate, null, StateColorSet.NoneToNull(_disabledModulate));
            _bgReactor = StateTintInstaller.Install(GameObject, _btn, Children, abs, mod,
                authoredBase: AuthoredBase());
            // A pressed/disabled sprite is itself a state visual: drop uGUI's built-in ColorTint so
            // the swapped image isn't double-darkened. COMPUTED, not set one-way — clearing the
            // sprite (a Variant flip, a theme switch) has to hand feedback back to ColorTint, or the
            // Btn is left with none at all and no attribute can restore it.
            //
            // A procedural surface counts as clearing them: the Image those sprites swap is retired
            // and invisible while it draws, so the swap shows nothing. Giving up ColorTint for a
            // visual that cannot appear is the same dead end from the other direction, and it moves
            // with the surface, so it is computed here rather than latched.
            var stateSpriteShows = !SurfaceIsDrawing
                                   && (_pressedSprite != null || _disabledSprite != null);
            _btn.transition = _bgReactor != null || stateSpriteShows
                ? UnityEngine.UI.Selectable.Transition.None
                : UnityEngine.UI.Selectable.Transition.ColorTint;
            // 默认禁用外观：作者未声明任何 disabled* 时整控件去色。与 transition 无关（ColorTint/None 皆可）。
            if (string.IsNullOrWhiteSpace(_disabledColor)
                && string.IsNullOrWhiteSpace(_disabledModulate)
                && _disabledSprite == null)
                DisabledGrayscaleInstaller.Install(GameObject, _btn, Children);
        }

        private TMP_Text EnsureLabel()
        {
            if (_autoLabel != null) return _autoLabel;
            var go = new GameObject("Label", typeof(RectTransform));
            go.transform.SetParent(GameObject.transform, worldPositionStays: false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            _autoLabel = go.AddComponent<TextMeshProUGUI>();
            // What TMP's Awake would set, now: GetNativeSize measures this label before that Awake
            // runs on a Btn bound into a hidden page. See TmpPrimer.
            PromptUGUI.Controls.Internal.TmpPrimer.Prime(_autoLabel);
            _autoLabel.alignment = TextAlignmentOptions.Center;
            _autoLabel.raycastTarget = false;
            _autoLabel.fontSize = _labelSize;
            _autoLabel.color = PromptUGUI.Controls.Internal.ProceduralBuilders.DefaultLabelColor;
            ApplyFont();
            ApplyLabelFit();
            return _autoLabel;
        }

        private void ApplyLabelFit()
        {
            if (_autoLabel == null) return;
#if UNITY_2023_1_OR_NEWER
            _autoLabel.textWrappingMode = _labelWrap ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
#else
            _autoLabel.enableWordWrapping = _labelWrap;
#endif
            if (_labelAutosize) TextFit.On(_autoLabel, _labelSize);
            else TextFit.Off(_autoLabel, _labelSize);
            _autoLabel.overflowMode = _labelAutosize ? TextOverflowModes.Ellipsis : TextOverflowModes.Overflow;
            var margin = _labelAutosize && !_labelWrap ? TextFit.Slack(_autoLabel, _labelSize) : Vector4.zero;
            if (_labelAutosize) margin.x = margin.z = _labelSize * FitInset;
            _autoLabel.margin = margin;
        }

        internal override void ApplyLocaleFont() => ApplyFont();

        private void ApplyFont()
        {
            FontApplier.Apply(_autoLabel, _fontType);
        }

        [UIAttr, Preserve]
        public string Text
        {
            set
            {
                if (string.IsNullOrEmpty(value) && _autoLabel == null) return;
                EnsureLabel().text = value ?? "";
            }
        }

        internal override string PeekDefaultText() => _autoLabel != null ? _autoLabel.text : null;

        [UIAttr, Preserve]
        public string Font
        {
            set
            {
                _fontType = string.IsNullOrEmpty(value) ? "default" : value;
                ApplyFont();
            }
        }

        [UIAttr("fontSize"), Preserve]
        public float FontSize
        {
            set
            {
                _labelSize = value;
                EnsureLabel();
                ApplyLabelFit();
            }
        }

        /// <summary>Whether the label may break into lines. Default true; a label with its own
        /// <c>&lt;Text&gt;</c> child is that text's business.</summary>
        [UIAttr, Preserve]
        public bool Wrap
        {
            set
            {
                _labelWrap = value;
                ApplyLabelFit();
            }
        }

        /// <summary>Fit a label that is too long for the button, the way <c>&lt;Text autosize&gt;</c>
        /// does: a little narrower, a little smaller, then an ellipsis (spec 2026-12-23-text-fit). Pair it
        /// with <c>wrap="false"</c>, or the label breaks into lines first.</summary>
        [UIAttr, Preserve]
        public bool Autosize
        {
            set
            {
                _labelAutosize = value;
                ApplyLabelFit();
            }
        }

        /// <summary>Label text color (theme token / hex / CSS / gradient / <c>/alpha</c>).
        /// Distinct from <see cref="Color"/>, which is the background. Empty = default ink.</summary>
        [UIAttr(IsColor = true), Preserve]
        public string TextColor
        {
            set => Internal.LabelColorApplier.Apply(EnsureLabel(), value);
        }

        [UIAttr(IsColor = true), Preserve]
        public string Color
        {
            set
            {
                // Held, not just applied: StateTintInstaller needs the DECLARATION to hand the state
                // reactor its base. Reading the graphic back instead would pick up whatever tint the
                // reactor last painted. See StateTintReactor's remarks.
                _color = value;
                var spec = UI.Theme.ResolveSpec(value);
                Internal.ColorApplier.Apply(_bg, spec);
                // §7: color is the fill in BOTH modes. Handing it to the surface as well costs
                // nothing when there is no surface and keeps the two in step when there is.
                Surface.SetFill(spec);
                // Written by code: the state reactor's base has to follow, or the next hover returns
                // the bg to the colour declared at build. Inside a pass OnAfterApply hands it over.
                if (!InApplyPass) _bgReactor?.SetBase(spec);
            }
        }

        private string _color;

        /// <summary>What <c>color=</c> currently declares, or null when the author declared none —
        /// then the reactor keeps the control's own built-in bg colour as its base.</summary>
        private ColorSpec? AuthoredBase()
            => string.IsNullOrWhiteSpace(_color) ? (ColorSpec?)null : UI.Theme.ResolveSpec(_color);

        /// <summary>Absolute bg colour while Hover.</summary>
        [UIAttr(IsColor = true), Preserve] public string HoverColor { set => _hoverColor = value; }
        /// <summary>Absolute bg colour while Pressed.</summary>
        [UIAttr(IsColor = true), Preserve] public string PressedColor { set => _pressedColor = value; }
        /// <summary>Absolute bg colour while Disabled.</summary>
        [UIAttr(IsColor = true), Preserve] public string DisabledColor { set => _disabledColor = value; }
        /// <summary>Relative colour multiplier (fans out to subtree) while Hover.</summary>
        [UIAttr(IsColor = true), Preserve] public string HoverModulate { set => _hoverModulate = value; }
        /// <summary>Relative colour multiplier while Pressed.</summary>
        [UIAttr(IsColor = true), Preserve] public string PressedModulate { set => _pressedModulate = value; }
        /// <summary>Relative colour multiplier while Disabled.</summary>
        [UIAttr(IsColor = true), Preserve] public string DisabledModulate { set => _disabledModulate = value; }

        /// <summary>Content offset (pixels, Unity sign: negative y = down) while Pressed. <c>""</c> / <c>none</c> = none.</summary>
        [UIAttr, Preserve] public string PressedOffset { set => _pressedOffset = StateOffsetSet.Parse(value); }

        [UIAttr, Preserve]
        public string Tint
        {
            set => ImageTint.Apply(_bg, value);
        }

        [UIAttr(IsSprite = true), Preserve]
        public string Sprite
        {
            set
            {
                _bg.sprite = UI.ResolveSprite(value);
                // 作者 sprite 按 border 选 Sliced/Simple（默认钉木框的 Tiled 只属于内置皮肤）；
                // 透明 normal（""）不动 type，留给 ApplyStateSprite 按 override 调。
                PromptUGUI.Controls.Internal.ProceduralBuilders.AutoSlice(_bg);
                _baseType = _bg.type;
            }
        }

        [UIAttr(IsSprite = true), Preserve]
        public string PressedSprite
        {
            set
            {
                _pressedSpriteAuthored = true;
                // "" / "none" => no pressed swap (mirrors Tab.selectedSprite). Otherwise resolve
                // through the same path as `sprite`; a Variant ReSolve re-invokes this setter.
                _pressedSprite = string.IsNullOrEmpty(value) || value == "none"
                    ? null
                    : UI.ResolveSprite(value);
                // Re-evaluate for the live state so a Variant-driven change takes effect immediately.
                ApplyStateSprite(_btn.Current);
            }
        }

        [UIAttr(IsSprite = true), Preserve]
        public string DisabledSprite
        {
            set
            {
                // Same contract as pressedSprite: "" / "none" => no swap. Shown while the Btn is
                // disabled (interactable=false / runtime Interactable=false).
                _disabledSprite = string.IsNullOrEmpty(value) || value == "none"
                    ? null
                    : UI.ResolveSprite(value);
                ApplyStateSprite(_btn.Current);
            }
        }

        // Swaps the bg's overrideSprite (never its authored `sprite`) so revert is overrideSprite=null.
        // Priority Disabled > Pressed (states are mutually exclusive); authored bg.sprite shows otherwise.
        // Pressed falls back to the built-in pressed skin when the author customized nothing
        // (keeps ColorTint — only AUTHORED pressed/disabled sprites flip transition=None in OnAfterApply).
        // overrideSprite 与 type 共用一个 Image：AUTHORED override 按自己的 border 选 Sliced/Simple
        // （内置 pressed 兜底沿用基础 type=Tiled），松开后回落 _baseType。
        private void ApplyStateSprite(InteractState state)
        {
            var authored = state == InteractState.Disabled ? _disabledSprite
                         : state == InteractState.Pressed ? _pressedSprite
                         : null;
            _bg.overrideSprite = authored
                ?? (state == InteractState.Pressed ? DefaultPressedSprite() : null);
            _bg.type = authored != null
                ? PromptUGUI.Controls.Internal.ProceduralBuilders.DeriveType(authored)
                : _baseType;
            // A sprite button's hold fill is masked by the sprite it shows now — the pressed one while held.
            if (_fillLayer != null && !SurfaceIsDrawing) _fillLayer.SyncShape(null, _bg);
        }

        private Sprite DefaultPressedSprite()
        {
            // authored ''/none 也算 opt-out（此时 _pressedSprite 同为 null，仅此标志能区分"从未写过"）
            if (_pressedSpriteAuthored) return null;
            var round = PromptUGUI.Controls.Internal.ProceduralBuilders.GetDefaultSprite(
                PromptUGUI.Controls.Internal.ProceduralBuilders.SpriteRoundedRect);
            if (round == null || _bg.sprite != round) return null;   // 作者换过 sprite= → 让位
            return PromptUGUI.Controls.Internal.ProceduralBuilders.GetDefaultSprite(
                PromptUGUI.Controls.Internal.ProceduralBuilders.SpritePressed);
        }

        public override Vector2? GetNativeSize()
        {
            if (_autoLabel != null && !string.IsNullOrEmpty(_autoLabel.text))
            {
                // Unconstrained natural size — NOT _autoLabel.preferredHeight, which TMP measures at
                // the live label-rect width. On a ReSolve that width is the previous solve's value, so
                // a grown label would wrap and inflate the height. Mirrors Text.GetNativeSize.
                var pref = _autoLabel.GetPreferredValues(_autoLabel.text);
                // TMP counts a positive margin into the preferred size; the fit inset is a limit for a
                // button whose width is given, not extra width for one that hugs its text.
                var margin = _autoLabel.margin;
                var w = pref.x - margin.x - margin.z + HorizontalPadding * 2f;
                var h = Mathf.Max(MinTapHeight, pref.y + VerticalPadding * 2f);
                return new Vector2(w, h);
            }
            return new Vector2(DefaultIconBtnWidth, MinTapHeight);
        }

        public Observable<Unit> OnClick => _click;

        // ───── hold to confirm (spec 2026-12-13-btn-hold) ─────

        private const float BuiltInDefaultHold = 0.6f;
        private const float MinDefaultHold = 0.05f;

        private BtnHold _hold;
        private float _holdSeconds;
        private float _longPressSeconds;
        private bool _warnedHoldAndLongPress;

        private BtnHold EnsureHold()
        {
            if (_hold != null) return _hold;
            _hold = new BtnHold(this, _btn);
            ConfigureHoldDriver();
            _btn.HoldSink = _hold;
            return _hold;
        }

        /// <summary>
        /// One driver, two modes (spec 2026-12-22-btn-long-press §4): a <c>hold</c> confirms, else a <c>longPress</c> long-presses.
        /// A hold wins when both are set (LP-D10).
        /// </summary>
        private void ConfigureHoldDriver()
        {
            if (_hold == null) return;
            if (_holdSeconds > 0f)
            {
                _hold.Mode = HoldMode.Confirm;
                _hold.Hold = _holdSeconds;
                if (_longPressSeconds > 0f && !_warnedHoldAndLongPress)
                {
                    _warnedHoldAndLongPress = true;
                    UILog.Warn(this, $"[{PromptUGUI.Lint.HoldRules.LongPressHoldCode}] hold and longPress on one button: the " +
                                     "hold takes every press, so the long press never fires.");
                }
            }
            else if (_longPressSeconds > 0f)
            {
                _hold.Mode = HoldMode.LongPress;
                _hold.Hold = _longPressSeconds;
            }
            else
            {
                _hold.Hold = 0f;
            }
        }

        /// <summary>
        /// <c>hold</c>: <c>true</c> (the settings' default), a duration (<c>0.6</c> / <c>0.6s</c> / <c>600ms</c>), or
        /// <c>false</c> / <c>none</c> / <c>0</c> for a plain button (HOLD-D1). Runtime-owned: once code writes <see cref="Hold"/>,
        /// a ReSolve no longer replays it (HOLD-D2).
        /// </summary>
        [UIAttr("hold"), Preserve]
        public string HoldAttr
        {
            set
            {
                if (!PromptUGUI.Lint.HoldSyntax.TryParse(value, out var kind, out var seconds))
                {
                    UILog.Warn(this,
                        $"[{PromptUGUI.Lint.HoldSyntax.ValueCode}] hold='{value}' is not true / false / none / a duration " +
                        "(0.6 / 0.6s / 600ms); keeping the previous value.");
                    return;
                }
                Hold = kind == PromptUGUI.Lint.HoldValueKind.Default ? DefaultHold : seconds;
            }
        }

        /// <summary>
        /// Seconds the button must be held before it clicks; 0 = a plain button. Negative and NaN count as 0. A write affects the
        /// next press — one made while a hold is charging ends that hold — and, like <see cref="Control.Interactable"/>, is
        /// kept through a ReSolve.
        /// </summary>
        public float Hold
        {
            get => _holdSeconds;
            set
            {
                var v = float.IsNaN(value) || value < 0f ? 0f : value;
                _holdSeconds = v;
                if (v > 0f || _longPressSeconds > 0f) EnsureHold();
                ConfigureHoldDriver();
                // Inside a pass OnAfterApply does this, before the state visuals; from code, the layer a hold needs is
                // built on the spot and joins the background's modulate and disabled look at once.
                if (!InApplyPass && ReconcileHoldFill()) InstallStateVisuals();
            }
        }

        /// <summary>
        /// <c>holdColor</c>: the default fill's colour — token / hex / gradient / <c>/alpha</c>; <c>white/0.3</c> when blank. A
        /// gradient is laid along the whole button and then cut (spec §8.1). Not used with <c>holdFill</c>.
        /// </summary>
        [UIAttr(IsColor = true), Preserve]
        public string HoldColor
        {
            set
            {
                _holdColor = value;
                _fillLayer?.SetColor(HoldColorSpec());
            }
        }

        /// <summary>
        /// <c>holdFill</c>: the id of a <c>&lt;Progress&gt;</c> inside this button that shows the hold instead of the default
        /// fill (spec §8.2). Looked up in the button's subtree, not inside a nested <c>&lt;Btn&gt;</c>.
        /// </summary>
        [UIAttr, Preserve]
        public string HoldFill
        {
            set
            {
                _holdFillId = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                if (!InApplyPass && ReconcileHoldFill()) InstallStateVisuals();
            }
        }

        private string _holdColor;
        private string _holdFillId;
        private string _warnedHoldFill;
        private HoldFillLayer _fillLayer;
        private Progress _fillTarget;

        private ColorSpec HoldColorSpec() =>
            string.IsNullOrWhiteSpace(_holdColor) ? HoldFillLayer.DefaultColor : UI.Theme.ResolveSpec(_holdColor);

        /// <summary>
        /// Settles what shows the hold: the <c>holdFill</c> Progress when it names one, else the default layer, built the first
        /// time a hold needs it and never destroyed. True when it built the layer just now.
        /// </summary>
        private bool ReconcileHoldFill()
        {
            _fillTarget = ResolveHoldFill();
            var wantLayer = _holdSeconds > 0f && _fillTarget == null;
            var built = false;
            if (wantLayer && _fillLayer == null)
            {
                _fillLayer = HoldFillLayer.Create(GameObject.transform);
                _fillLayer.SetColor(HoldColorSpec());
                built = true;
            }
            if (_fillLayer == null) return false;
            _fillLayer.Place();
            _fillLayer.SyncShape(SurfaceIsDrawing ? SurfacePanelOrNull : null, _bg);
            _fillLayer.Show(wantLayer ? HoldProgress : 0f);
            return built;
        }

        private Progress ResolveHoldFill()
        {
            if (_holdFillId == null)
            {
                _warnedHoldFill = null;
                return null;
            }
            var found = FindInButton(this, _holdFillId);
            if (found is Progress progress)
            {
                _warnedHoldFill = null;
                return progress;
            }
            // Once per value: a ReSolve looks again, quietly.
            if (_warnedHoldFill != _holdFillId)
            {
                _warnedHoldFill = _holdFillId;
                UILog.Warn(this, found == null
                    ? $"[PUI-HOLD-FILL] holdFill='{_holdFillId}' names no <Progress> inside this <Btn>; showing the " +
                      "default fill instead."
                    : $"[PUI-HOLD-FILL] holdFill='{_holdFillId}' is a <{found.GetType().Name}>, not a <Progress>; " +
                      "showing the default fill instead.");
            }
            return null;
        }

        // The button's own subtree, not a nested <Btn>'s (spec §8.2).
        private static IControl FindInButton(Control node, string id)
        {
            foreach (var child in node.Children)
            {
                if (child.Id == id) return child;
                if (child is Btn || child is not Control c) continue;
                var deeper = FindInButton(c, id);
                if (deeper != null) return deeper;
            }
            return null;
        }

        /// <summary>A round starts: the fill follows the button as it is now (a theme may have changed its shape).</summary>
        internal void OnHoldRoundStarted()
        {
            var built = ReconcileHoldFill();
            ReconcileHoldShake();
            if (built) InstallStateVisuals();
            var screen = UI.OwnerScreenOf(this);
            _shakeWholePixels = screen != null && screen.IsPixelMode;
        }

        /// <summary>
        /// The hold's progress changed (0..1): shown on the <c>holdFill</c> Progress or the default layer, and — while it
        /// charges — as the shake (spec §8.3).
        /// </summary>
        internal void ShowHoldProgress(float progress)
        {
            if (_fillTarget != null && _fillTarget.GameObject != null) _fillTarget.Value = progress;
            else _fillLayer?.Show(progress);

            if (!(_holdShake > 0f) && _shakeOffset == Vector2.zero) return;
            var s = _hold != null && _hold.IsHolding
                ? HoldShakeEffect.OffsetAt(_holdShake, progress, _hold.Elapsed)
                : Vector2.zero;
            if (_shakeWholePixels) s = new Vector2(Mathf.Round(s.x), Mathf.Round(s.y));
            ApplyShake(s);
        }

        // ───── hold shake (spec 2026-12-13-btn-hold §8.3, HOLD-D19) ─────

        private float _holdShake;
        private bool _shakeWholePixels;
        private Vector2 _shakeOffset;
        private System.Collections.Generic.List<HoldShakeEffect> _shakeEffects;

        /// <summary>
        /// <c>holdShake</c>: how far, at most, the button trembles while it charges — design pixels, like
        /// <c>pressedOffset</c>; 0 (the default) = still. The content moves in its holder and the background's mesh by the
        /// same amount; the button and its hit area never move.
        /// </summary>
        [UIAttr, Preserve]
        public string HoldShake
        {
            set
            {
                if (!PromptUGUI.Lint.HoldSyntax.TryParseShake(value, out var amplitude))
                {
                    UILog.Warn(this,
                        $"[{PromptUGUI.Lint.HoldSyntax.ValueCode}] holdShake='{value}' is not a non-negative number of " +
                        "design pixels; keeping the previous value.");
                    return;
                }
                _holdShake = amplitude;
                if (InApplyPass) return;
                _offsetHolder = StateOffsetInstaller.Install(GameObject, _offsetHolder,
                                                             new StateOffsetSet(_pressedOffset, null),
                                                             needHolder: _holdShake > 0f);
                ReconcileHoldShake();
            }
        }

        // The background half: the bg Image, the procedural surface and the hold fill get a HoldShakeEffect, behind the
        // flip and gradient slots (TILT-D14). Never removed — idle, it costs a call.
        private void ReconcileHoldShake()
        {
            if (!(_holdShake > 0f))
            {
                if (_shakeOffset != Vector2.zero) ApplyShake(Vector2.zero);
                return;
            }
            AttachShake(_bg);
            AttachShake(SurfacePanelOrNull);
            if (_fillLayer != null)
            {
                AttachShake(_fillLayer.MaskImage);
                AttachShake(_fillLayer.Panel);
            }
        }

        private void AttachShake(UnityEngine.UI.Graphic g)
        {
            if (g == null || g.GetComponent<HoldShakeEffect>() != null) return;
            RotateFlipApplier.ReserveSlot(g);
            if (g.GetComponent<GradientTint>() == null) g.gameObject.AddComponent<GradientTint>().enabled = false;
            var effect = g.gameObject.AddComponent<HoldShakeEffect>();
            effect.SetOffset(RectTransform, _shakeOffset);
            (_shakeEffects ??= new System.Collections.Generic.List<HoldShakeEffect>()).Add(effect);
        }

        private void ApplyShake(Vector2 s)
        {
            _shakeOffset = s;
            if (_offsetHolder != null && _offsetHolder.TryGetComponent<PressOffsetController>(out var holder))
                holder.SetExtraOffset(s);
            if (_shakeEffects == null) return;
            for (var i = _shakeEffects.Count - 1; i >= 0; i--)
            {
                var effect = _shakeEffects[i];
                if (effect == null) _shakeEffects.RemoveAt(i);
                else effect.SetOffset(RectTransform, s);
            }
        }

        // ───── long press (spec 2026-12-22-btn-long-press) ─────

        /// <summary>
        /// <c>longPress</c>: <c>true</c> (the settings' default, <see cref="DefaultHold"/>), a duration (<c>0.6</c> / <c>0.6s</c> /
        /// <c>600ms</c>), or <c>false</c> / <c>none</c> / <c>0</c> for none (LP-D1). Not runtime-owned (LP-D2): a ReSolve replays
        /// the value written in the XML.
        /// </summary>
        [UIAttr("longPress"), Preserve]
        public string LongPressAttr
        {
            set
            {
                if (!PromptUGUI.Lint.HoldSyntax.TryParse(value, out var kind, out var seconds))
                {
                    UILog.Warn(this,
                        $"[{PromptUGUI.Lint.HoldSyntax.LongPressValueCode}] longPress='{value}' is not true / false / none / a " +
                        "duration (0.6 / 0.6s / 600ms); keeping the previous value.");
                    return;
                }
                LongPress = kind == PromptUGUI.Lint.HoldValueKind.Default ? DefaultHold : seconds;
            }
        }

        /// <summary>
        /// Seconds a press must last to be a long press; 0 = none. A shorter press clicks as usual; a full one raises
        /// <see cref="OnLongPress"/> and its release does not click (LP-D4, D5). Negative and NaN count as 0. A write affects
        /// the next press; one made while a long press is charging ends it. A <see cref="Hold"/> on the same button wins.
        /// </summary>
        public float LongPress
        {
            get => _longPressSeconds;
            set
            {
                var v = float.IsNaN(value) || value < 0f ? 0f : value;
                _longPressSeconds = v;
                if (v > 0f) EnsureHold();
                ConfigureHoldDriver();
            }
        }

        /// <summary>A press held for <see cref="LongPress"/> seconds: raised once, the pointer or the Submit key still down (LP-D5).</summary>
        public Observable<Unit> OnLongPress => EnsureHold().OnLongPress;

        /// <summary><c>hold="true"</c>'s duration: <c>PromptUGUISettings.holdDuration</c> (at least 0.05 s), 0.6 s without a settings asset.</summary>
        public static float DefaultHold
        {
            get
            {
                var settings = PromptUGUISettings.Instance;
                var v = settings != null ? settings.holdDuration : BuiltInDefaultHold;
                return float.IsNaN(v) || v < MinDefaultHold ? MinDefaultHold : v;
            }
        }

        /// <summary>
        /// The hold's progress, 0..1: replays the current value, then every change — each frame while charging, 1 when full (held
        /// until the release), 0 on a release or a cancel (HOLD-D15).
        /// </summary>
        public Observable<float> OnHold => EnsureHold().OnProgress;

        /// <summary>The hold's progress now, 0..1.</summary>
        public float HoldProgress => _hold?.Progress ?? 0f;

        /// <summary>The <c>holding</c> state (a round is charging) — the XML triggers' source.</summary>
        internal bool IsHolding => _hold != null && _hold.IsHolding;

        internal Observable<bool> OnHoldingChanged => EnsureHold().OnHoldingChanged;

        internal Observable<Unit> OnHoldDone => EnsureHold().OnDone;

        internal Observable<Unit> OnHoldCancel => EnsureHold().OnCancel;

        internal Observable<Unit> OnHoldShort => EnsureHold().OnShort;

        internal BtnHold HoldDriver => _hold;

        internal override string PeekRuntimeState() =>
            _holdSeconds.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>A full hold is the user's click: <c>OnClick</c>, the click triggers and a click popover see a real activation.</summary>
        internal void ClickAsUser()
        {
            InSfxActivation = true;
            try { _btn.onClick.Invoke(); }
            finally { InSfxActivation = false; }
        }

        // A user activation always does what it says: it clicks, or it is refused (spec 2026-11-23-ui-sfx-cues §7.2).
        // Raised before base handles it, so the cue comes before onClick → OnClick.
        void ISfxActivationSink.BeginSfxActivation(bool interactable)
        {
            RaiseSfx(interactable ? PromptUGUI.Lint.SfxRules.Click : PromptUGUI.Lint.SfxRules.Deny);
            InSfxActivation = interactable;
        }

        void ISfxActivationSink.EndSfxActivation() => InSfxActivation = false;

        /// <summary>
        /// True while a real user click or Submit runs this button's OnClick — not <c>onClick.Invoke()</c>. What a
        /// <c>&lt;Popover on="click@…"&gt;</c> reads to tell a user open from a coded one (spec 2026-11-23-ui-sfx-cues §7.6).
        /// </summary>
        internal bool InSfxActivation { get; private set; }

        internal void SimulateClick() => _click.OnNext(Unit.Default);

        public override void Dispose()
        {
            Internal.LocaleFonts.Remove(this);
            _stateSpriteSub?.Dispose();
            _hold?.TearDown();
            _click.Dispose();
            base.Dispose();
        }
    }
}
