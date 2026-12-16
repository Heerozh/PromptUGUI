using LitMotion;
using PromptUGUI.Application;
using PromptUGUI.Controls.Internal;
using PromptUGUI.Registry;
using R3;
using TMPro;
using UnityEngine;
using UnityImage = UnityEngine.UI.Image;

namespace PromptUGUI.Controls
{
    public sealed class Toggle : ProceduralControl, Internal.IToggleSource, ISfxActivationSink, Internal.IStateOffsetHost
    {
        private UnityImage _bg;
        private readonly SfxActivation _sfx = new();

        // The checkbox background is a child; the surface goes inside it so it covers exactly
        // the box and not the label.
        private protected override GameObject SurfaceHost => _bg.gameObject;
        private protected override UnityEngine.UI.Selectable SurfaceSelectable => _toggle;
        private StateTintReactor _bgReactor;
        private UnityImage _checkmark;
        private CanvasGroup _checkGroup;
        private MotionHandle _checkFade;
        private PuiToggle _toggle;
        private TMP_Text _label;
        private string _fontType = "default";
        private string _groupName;
        private readonly Subject<bool> _changed = new();

        // Absolute per-state bg colours (set targetGraphic). Resolved in OnAfterApply.
        private string _hoverColor;
        private string _pressedColor;
        private string _selectedColor;
        private string _disabledColor;
        // Relative per-state multipliers (fan out to bg + descendants). Resolved in OnAfterApply.
        private string _hoverModulate;
        private string _pressedModulate;
        private string _selectedModulate;
        private string _disabledModulate;
        // Press/select content-offset (see StateOffsetInstaller). _offsetHolder lazily created.
        private Vector2? _pressedOffset;
        private Vector2? _selectedOffset;
        private RectTransform _offsetHolder;

        // Bound to OnAttached layout — changing these without changing OnAttached breaks the formula.
        // CheckmarkZoneWidth = Background sizeDelta.x (20) + 3px gap = Label offsetMin.x (23)
        // RightPadding       = -Label offsetMax.x (5)
        private const float CheckmarkZoneWidth = 23f;
        private const float RightPadding = 5f;
        private const float VerticalPadding = 6f;
        private const float MinTapHeight = 44f;
        private const float DefaultIconOnlySize = 44f;
        // uGUI Toggle's ToggleTransition.Fade duration.
        private const float CheckFade = 0.1f;

        public override void OnAttached()
        {
            _toggle = GameObject.GetComponent<PuiToggle>() ?? GameObject.AddComponent<PuiToggle>();
            _toggle.SfxSink = this;

            // Background：左侧垂直居中 20x20 box。
            // 默认 prefab 是 (0,1) 锚到 top-left + 20x20 + pos(10,-10)，因为 Toggle 固定 20 高刚好满；
            // PromptUGUI 里 Toggle 经常被 VStack 拉高，必须用 left-middle 锚点才能让 checkmark
            // 始终跟 label 视觉同行。这是对 prefab 的有意偏离 (M5.1 跟随式调整)。
            var bgRt = ProceduralBuilders.AddChild(RectTransform, "Background");
            bgRt.anchorMin = new Vector2(0f, 0.5f);
            bgRt.anchorMax = new Vector2(0f, 0.5f);
            bgRt.pivot = new Vector2(0.5f, 0.5f);
            bgRt.sizeDelta = new Vector2(20f, 20f);
            bgRt.anchoredPosition = new Vector2(10f, 0f);
            _bg = bgRt.gameObject.AddComponent<UnityImage>();
            _bg.color = ProceduralBuilders.DefaultControlBgColor;
            ProceduralBuilders.ApplyDefaultSlicedSprite(_bg);
            _toggle.targetGraphic = _bg;

            // Checkmark：放在 Background 内部，居中 20x20 simple sprite
            _checkmark = ProceduralBuilders.AddImage(bgRt, "Checkmark", raycast: false);
            _checkmark.rectTransform.anchorMin = new Vector2(0.5f, 0.5f);
            _checkmark.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
            _checkmark.rectTransform.sizeDelta = new Vector2(20f, 20f);
            _checkmark.rectTransform.anchoredPosition = Vector2.zero;
            _checkmark.color = ProceduralBuilders.DefaultGlyphColor;
            ProceduralBuilders.ApplyDefaultSimpleSprite(_checkmark, ProceduralBuilders.SpriteCheckmark);
            // The check shows through a CanvasGroup on its own node, NOT uGUI's Toggle.graphic: that
            // fades the graphic's CanvasRenderer alpha, the very colour *Modulate multiplies through
            // (StateTintReactor). Sharing it, a hover would reveal an unchecked check, and uGUI's
            // alpha tween writes its start RGB back every frame — a press tint landing with the click
            // would be lost.
            _checkGroup = _checkmark.gameObject.AddComponent<CanvasGroup>();
            ShowCheck(_toggle.isOn, instant: true);
            _toggle.InitStateBroadcast();

            // Label：从 Background 右边开始水平 stretch，垂直填满；raycastTarget=true 让整条 toggle 都能点击
            _label = ProceduralBuilders.AddText(RectTransform, "Label");
            _label.alignment = TextAlignmentOptions.Left;
            _label.raycastTarget = true;
            var labelRt = _label.rectTransform;
            labelRt.anchorMin = new Vector2(0f, 0f);
            labelRt.anchorMax = new Vector2(1f, 1f);
            labelRt.pivot = new Vector2(0.5f, 0.5f);
            // offsetMin.x=23：Background 占 0-20，留 3px gap (跟默认 prefab Label 实际可视区一致)
            // offsetMax.x=-5：右侧 5px padding
            // Y 全 stretch (0/0)：让 TMP 垂直居中渲染时跟 checkmark 同行
            labelRt.offsetMin = new Vector2(23f, 0f);
            labelRt.offsetMax = new Vector2(-5f, 0f);

            ApplyFont();

            _toggle.onValueChanged.AddListener(v =>
            {
                // A re-click of the on radio changed nothing: announce nothing (spec 2026-11-23-input-correctness §3).
                if (_toggle.IsUnchanged(v)) return;
                // Before OnValueChanged: a cue the handler causes (a dialog it opens) comes after this one.
                if (_sfx.TakeFlip(v))
                    RaiseSfx(v ? PromptUGUI.Lint.SfxRules.Checked : PromptUGUI.Lint.SfxRules.Unchecked);
                _changed.OnNext(v);
                _bgReactor?.SetSelected(v);
                ShowCheck(v, instant: false);
                NotifyCheckedShows();
            });
            Internal.LocaleFonts.Add(this);
        }

        /// <summary>
        /// uGUI's own check effect, on the CanvasGroup: a 0.1s fade on the UI clock, instant before
        /// the first rendered frame (an authored <c>isOn</c> shows from the start) and in Edit Mode.
        /// </summary>
        private void ShowCheck(bool on, bool instant)
        {
            var to = on ? 1f : 0f;
            if (_checkFade.IsActive()) _checkFade.TryCancel();
            if (instant || !UnityEngine.Application.isPlaying || _toggle.InBornFrame
                || Internal.InstantState.Active || Mathf.Approximately(_checkGroup.alpha, to))
            {
                _checkGroup.alpha = to;
                return;
            }
            _checkFade = LMotion.Create(_checkGroup.alpha, to, CheckFade)
                .WithScheduler(MotionScheduler.UpdateIgnoreTimeScale)
                .Bind(_checkGroup, static (a, g) => { if (g) g.alpha = a; });
        }

        internal override void ApplyLocaleFont() => ApplyFont();

        private void ApplyFont()
        {
            FontApplier.Apply(_label, _fontType);
        }

        [UIAttr, Preserve]
        public string Text
        {
            set
            {
                if (_label != null) _label.text = value ?? "";
            }
        }

        internal override string PeekDefaultText() => _label != null ? _label.text : null;

        internal override string PeekRuntimeState() => IsOn ? "true" : "false";

        [UIAttr, Preserve]
        public string Font
        {
            set
            {
                _fontType = string.IsNullOrEmpty(value) ? "default" : value;
                ApplyFont();
            }
        }

        /// <summary>Label point size; the label is built at 14 (<c>ProceduralBuilders.AddText</c>).</summary>
        [UIAttr("fontSize"), Preserve]
        public float FontSize
        {
            set => _label.fontSize = value;
        }

        /// <summary>Label text color (theme token / hex / CSS / gradient / <c>/alpha</c>);
        /// distinct from the background <c>color</c>. Empty = default ink.</summary>
        [UIAttr(IsColor = true), Preserve]
        public string TextColor
        {
            set => LabelColorApplier.Apply(_label, value);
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
                Surface.SetFill(spec);
                // Written by code: the reactor's base follows (see Btn.Color).
                if (!InApplyPass) _bgReactor?.SetBase(spec);
            }
        }

        private string _color;

        /// <summary>What <c>color=</c> currently declares, or null when the author declared none —
        /// then the reactor keeps the control's own built-in bg colour as its base.</summary>
        private ColorSpec? AuthoredBase()
            => string.IsNullOrWhiteSpace(_color) ? (ColorSpec?)null : UI.Theme.ResolveSpec(_color);

        [UIAttr, Preserve]
        public string Tint
        {
            set => ImageTint.Apply(_bg, value);
        }

        /// <summary>
        /// 勾选框（20×20 box）的 sprite —— 与 <c>color</c> 指向同一层，跟其它所有控件一致。
        /// 注意这是行为修正：它过去指向 checkmark，跟 <c>color</c> 指的不是一层。
        /// 想换对勾图形用 <c>checkmark</c>。
        /// </summary>
        [UIAttr(IsSprite = true), Preserve]
        public string Sprite
        {
            set => _bg.sprite = UI.ResolveSprite(value);
        }

        /// <summary>对勾图形的 sprite。<c>""</c> = 无图（纯色方块）。</summary>
        [UIAttr(IsSprite = true), Preserve]
        public string Checkmark
        {
            set => _checkmark.sprite = UI.ResolveSprite(value);
        }

        /// <summary>对勾颜色；支持 token / <c>/alpha</c> / 渐变。</summary>
        [UIAttr(IsColor = true), Preserve]
        public string CheckmarkColor
        {
            set => Internal.ColorApplier.Apply(_checkmark, UI.Theme.ResolveSpec(value));
        }

        [UIAttr, Preserve]
        public bool IsOn
        {
            get => _toggle.isOn;
            set
            {
                var outer = _toggle.BeginOperation();
                try { _toggle.isOn = value; }
                finally { _toggle.EndOperation(outer); }
            }
        }

        /// <summary>
        /// <see cref="IsOn"/>, optionally without animation: <paramref name="animate"/> false lands every
        /// <c>checked</c> / <c>unchecked</c> <c>&lt;Animation&gt;</c> on its end state and shows / hides the
        /// check at once (and so for every toggle of its group the change turns off). Events fire as usual.
        /// </summary>
        public void SetIsOn(bool isOn, bool animate)
        {
            if (animate) IsOn = isOn;
            else Internal.InstantState.Run(() => IsOn = isOn);
        }

        [UIAttr, Preserve]
        public string Group
        {
            set
            {
                _groupName = value;
                if (string.IsNullOrEmpty(value)) { _toggle.group = null; return; }
                var screen = PromptUGUI.Application.UI.OwnerScreenOf(this);
                _toggle.group = screen?.ToggleGroups.GetOrCreate(value);
            }
        }

        public Observable<bool> OnValueChanged => _changed;

        // spec 2026-11-23-ui-sfx-cues §7.3: a refused activation is a deny; an accepted one opens the window in which the
        // flip it makes — and only that — is a cue.
        void ISfxActivationSink.BeginSfxActivation(bool interactable)
        {
            if (!interactable) RaiseSfx(PromptUGUI.Lint.SfxRules.Deny);
            else _sfx.Begin(_toggle.isOn);
        }

        void ISfxActivationSink.EndSfxActivation() => _sfx.End();

        // ── IToggleSource (checked / unchecked, FND §4) ───────────────────────────────────

        private System.Collections.Generic.List<(bool Want, System.Action Act)> _checkedShows;

        void Internal.IToggleSource.RegisterCheckedShow(bool wantOn, System.Action reevaluate)
        {
            _checkedShows ??= new System.Collections.Generic.List<(bool, System.Action)>();
            _checkedShows.Add((wantOn, reevaluate));
            reevaluate();   // establish the block at open, before anything is clicked
        }

        private void NotifyCheckedShows()
        {
            if (_checkedShows == null) return;
            foreach (var (_, act) in _checkedShows) act();
        }

        /// <summary>Absolute bg colour while Hover.</summary>
        [UIAttr(IsColor = true), Preserve] public string HoverColor { set => _hoverColor = value; }
        /// <summary>Absolute bg colour while Pressed.</summary>
        [UIAttr(IsColor = true), Preserve] public string PressedColor { set => _pressedColor = value; }
        /// <summary>Absolute bg colour while checked (isOn) at rest.</summary>
        [UIAttr(IsColor = true), Preserve] public string SelectedColor { set => _selectedColor = value; }
        /// <summary>Absolute bg colour while Disabled.</summary>
        [UIAttr(IsColor = true), Preserve] public string DisabledColor { set => _disabledColor = value; }
        /// <summary>Relative colour multiplier (fans out to subtree) while Hover.</summary>
        [UIAttr(IsColor = true), Preserve] public string HoverModulate { set => _hoverModulate = value; }
        /// <summary>Relative colour multiplier while Pressed.</summary>
        [UIAttr(IsColor = true), Preserve] public string PressedModulate { set => _pressedModulate = value; }
        /// <summary>Relative colour multiplier while checked (isOn) at rest.</summary>
        [UIAttr(IsColor = true), Preserve] public string SelectedModulate { set => _selectedModulate = value; }
        /// <summary>Relative colour multiplier while Disabled.</summary>
        [UIAttr(IsColor = true), Preserve] public string DisabledModulate { set => _disabledModulate = value; }

        /// <summary>Content offset (px, Unity sign: negative y = down) while Pressed. <c>""</c>/<c>none</c>=none.</summary>
        [UIAttr, Preserve] public string PressedOffset { set => _pressedOffset = StateOffsetSet.Parse(value); }
        /// <summary>Content offset held while Selected (isOn). Composes with pressedOffset (Pressed wins).</summary>
        [UIAttr, Preserve] public string SelectedOffset { set => _selectedOffset = StateOffsetSet.Parse(value); }

        /// <summary>Broadcasts the Toggle's interaction state. Selected = checked (isOn) and at rest.</summary>
        public Observable<InteractState> OnState => _toggle.OnState;

        /// <summary>
        /// Runtime override so setting <see cref="Interactable"/> from code also drives the
        /// underlying Toggle — greying it + emitting <see cref="InteractState.Disabled"/> — not
        /// just the base CanvasGroup. Mirrors the XML-attr path (<see cref="OnAfterApply"/>) and
        /// <c>Btn.Interactable</c>, so code- and Variant-applied disables look identical.
        /// </summary>
        public override bool Interactable
        {
            get => base.Interactable;
            set
            {
                base.Interactable = value;
                if (_toggle != null) _toggle.interactable = value;
            }
        }

        protected internal override Transform ChildHostTransform
            => _offsetHolder != null ? _offsetHolder : RectTransform;

        void Internal.IStateOffsetHost.EnsureOffsetHolder()
            => _offsetHolder = StateOffsetInstaller.EnsureHolder(GameObject, _offsetHolder);

        internal override void OnAfterApply()
        {
            base.OnAfterApply();
            _toggle.interactable = Interactable;
            _offsetHolder = StateOffsetInstaller.Install(GameObject, _offsetHolder, new StateOffsetSet(_pressedOffset, _selectedOffset));
            // selectedColor is the selection-aware BASE (not a Selected-state absolute); selectedModulate
            // stays the Selected multiplier. Toggle keeps its Checkmark overlay unchanged.
            var abs = StateColorSet.ResolveAbsolutes(_hoverColor, _pressedColor, null, _disabledColor);
            var mod = StateColorSet.ResolveModulates(_hoverModulate, _pressedModulate, _selectedModulate, StateColorSet.NoneToNull(_disabledModulate));
            ColorSpec? selectedBase = string.IsNullOrWhiteSpace(_selectedColor)
                ? (ColorSpec?)null
                : UI.Theme.ResolveSpec(_selectedColor);
            _bgReactor = StateTintInstaller.Install(GameObject, _toggle, Children, abs, mod, selectedBase, IsOn,
                authoredBase: AuthoredBase());
            // 默认禁用外观：作者未声明任何 disabled* 时整控件去色。
            if (string.IsNullOrWhiteSpace(_disabledColor) && string.IsNullOrWhiteSpace(_disabledModulate))
                DisabledGrayscaleInstaller.Install(GameObject, _toggle, Children);
            // Reconciled each pass, not only on onValueChanged: an isOn change that skips the
            // callback (SetIsOnWithoutNotify) would otherwise leave the check showing the old value.
            if (!_checkFade.IsActive() && !Mathf.Approximately(_checkGroup.alpha, IsOn ? 1f : 0f))
                ShowCheck(IsOn, instant: true);
        }

        public override Vector2? GetNativeSize()
        {
            if (_label != null && !string.IsNullOrEmpty(_label.text))
            {
                // Unconstrained natural size — NOT _label.preferredHeight, which TMP measures at the
                // live label-rect width. On a ReSolve that width is the previous solve's value, so a
                // grown label would wrap and inflate the height. Mirrors Text.GetNativeSize.
                var pref = _label.GetPreferredValues(_label.text);
                var w = pref.x + CheckmarkZoneWidth + RightPadding;
                var h = Mathf.Max(MinTapHeight, pref.y + VerticalPadding * 2f);
                return new Vector2(w, h);
            }
            return new Vector2(DefaultIconOnlySize, DefaultIconOnlySize);
        }

        public override void Dispose()
        {
            Internal.LocaleFonts.Remove(this);
            if (_checkFade.IsActive()) _checkFade.TryCancel();
            _changed.Dispose();
            base.Dispose();
        }
    }
}
