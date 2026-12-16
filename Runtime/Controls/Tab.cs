using PromptUGUI.Application;
using PromptUGUI.Controls.Internal;
using PromptUGUI.Registry;
using R3;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityImage = UnityEngine.UI.Image;
using UnityToggle = UnityEngine.UI.Toggle;

namespace PromptUGUI.Controls
{
    public sealed class Tab : ProceduralControl, Internal.IToggleSource, ISfxActivationSink, Internal.IStateOffsetHost
    {
        private UnityImage _bg;
        private readonly SfxActivation _sfx = new();

        private protected override GameObject SurfaceHost => GameObject;
        private protected override UnityEngine.UI.Selectable SurfaceSelectable => _toggle;
        private UnityEngine.Sprite _selectedSprite;   // resolved selectedSprite, swapped onto _bg.overrideSprite while IsOn
        // bg 在未被 selectedSprite 覆盖时的 Image.Type：默认皮肤=Tiled（青苔/木纹边平铺），
        // 作者 sprite= 后由 border 推导（Sliced/Simple）。镜像 Btn._baseType。
        private UnityImage.Type _baseType;
        private StateTintReactor _bgReactor;
        private UnityImage _icon;
        private TMP_Text _label;
        private PuiToggle _toggle;
        private string _fontType = "default";
        private string _bindId;
        private bool _bindResolved;
        // Any control: usually a <Frame>, or a <Pages> when the page's own sub-views switch inside it
        // (spec 2026-09-17-pages-design §4.4).
        private IControl _boundFrame;
        private bool _warnedInactiveSelect;   // the "inactive tab next to an active one" refusal warns once
        private readonly Subject<bool> _changed = new();
        private readonly Subject<Unit> _selected = new();

        // Absolute per-state bg colours (set _bg). Resolved in OnAfterApply.
        private string _hoverColor;
        private string _pressedColor;
        private string _selectedColor;
        private string _disabledColor;
        // Relative per-state multipliers (fan out to _bg + descendants). Resolved in OnAfterApply.
        private string _hoverModulate;
        private string _pressedModulate;
        private string _selectedModulate;
        private string _disabledModulate;

        // Press/select content-offset (see StateOffsetInstaller). _offsetHolder lazily created.
        private Vector2? _pressedOffset;
        private Vector2? _selectedOffset;
        private RectTransform _offsetHolder;

        // Mirrors Btn: a Tab has no content-driven intrinsic size of its own, so an author who
        // omits width/height gets "as wide as the label + padding", never zero. This matters since
        // TabBar's LayoutGroup started honouring LayoutElement (childControlWidth=true) — without a
        // native size an unsized Tab's preferred width would resolve to 0 and the tab would vanish.
        private const float MinTapHeight = 44f;
        private const float LabelPaddingX = 14f;
        private const float LabelPaddingY = 6f;
        private const float DefaultIconTabWidth = 64f;

        public override Vector2? GetNativeSize()
        {
            if (_label != null && !string.IsNullOrEmpty(_label.text))
            {
                // Unconstrained natural size — NOT _label.preferredWidth, which TMP measures at the
                // live label-rect width; on a ReSolve that is the previous solve's value, so a grown
                // label would wrap and inflate the height. Mirrors Btn / Text.GetNativeSize.
                var pref = _label.GetPreferredValues(_label.text);
                return new Vector2(pref.x + LabelPaddingX * 2f,
                                   Mathf.Max(MinTapHeight, pref.y + LabelPaddingY * 2f));
            }
            return new Vector2(DefaultIconTabWidth, MinTapHeight);
        }

        public override void OnAttached()
        {
            _bg = GameObject.GetComponent<UnityImage>() ?? GameObject.AddComponent<UnityImage>();
            _bg.color = ProceduralBuilders.DefaultBtnColor;
            ProceduralBuilders.ApplyDefaultSlicedSprite(_bg);
            _baseType = _bg.type;

            _toggle = GameObject.GetComponent<PuiToggle>() ?? GameObject.AddComponent<PuiToggle>();
            _toggle.targetGraphic = _bg;
            _toggle.transition = Selectable.Transition.ColorTint;
            _toggle.InitStateBroadcast();
            _toggle.SfxSink = this;

            var group = FindAncestorToggleGroup();
            if (group != null) _toggle.group = group;
            else _groupPending = true;

            _toggle.onValueChanged.AddListener(OnIsOnChanged);
            Internal.LocaleFonts.Add(this);
        }

        // A tab inside a runtime subtree is attached while that subtree is off the screen's hierarchy (spec
        // 2026-12-16-virtual-list-rows §3.3): a bar outside the subtree is only reachable once it is back in place,
        // which is before its first attribute is applied — so the setters still run with the tab in its group.
        private bool _groupPending;

        internal override void OnBeforeApply()
        {
            base.OnBeforeApply();
            if (!_groupPending) return;
            _groupPending = false;
            var group = FindAncestorToggleGroup();
            if (group == null)
                UILog.Warn(this, $"Tab '{Id}' has no <TabBar> ancestor; mutual exclusion disabled.");
            else
                _toggle.group = group;
        }

        private TMP_Text EnsureLabel()
        {
            if (_label != null) return _label;
            _label = ProceduralBuilders.AddText(RectTransform, "Label");
            _label.alignment = TextAlignmentOptions.Center;
            _label.raycastTarget = false;
            _label.fontSize = 24;
            _label.text = "";
            var lrt = _label.rectTransform;
            lrt.anchorMin = Vector2.zero; lrt.anchorMax = Vector2.one;
            lrt.offsetMin = _icon != null ? new Vector2(32f, 0f) : Vector2.zero;
            lrt.offsetMax = Vector2.zero;
            ApplyFont();
            return _label;
        }

        private void OnIsOnChanged(bool isOn)
        {
            // A re-click of the selected tab (or an IsOn = false the group puts straight back) changed nothing: announce
            // nothing (spec 2026-11-23-input-correctness §3).
            if (_toggle.IsUnchanged(isOn)) return;
            // Before OnValueChanged / OnSelected, and so before the group's OnSelectionChanged (spec 2026-11-23-ui-sfx-cues
            // §7.4). The tab the group turns off is outside its own window and raises nothing.
            if (_sfx.TakeFlip(isOn))
                RaiseSfx(isOn ? PromptUGUI.Lint.SfxRules.Select : PromptUGUI.Lint.SfxRules.Deselect, SfxGroup());
            _changed.OnNext(isOn);
            NotifyCheckedShows();
            if (isOn) _selected.OnNext(Unit.Default);
            ApplyBindFrame(isOn);
            ApplySelectedSprite();
            _bgReactor?.SetSelected(isOn);
        }

        private void ApplyBindFrame(bool isOn)
        {
            if (_bindId == null && !_bindResolved) return;
            if (!_bindResolved)
            {
                try { _boundFrame = UI.OwnerScreenOf(this)?.Get<IControl>(_bindId); }
                catch { _boundFrame = null; }
                if (_boundFrame == null)
                    UILog.Warn(this, $"Tab.bind='{_bindId}' did not resolve to a control; ignoring.");
                _bindResolved = true;
                _bindId = null;     // prevent re-warn
            }
            if (_boundFrame == null) return;
            // Hiding a bound page during Screen.Open's apply pass would deactivate it before
            // its own auto-sized descendants (e.g. a <Btn> label TMP added via AddComponent)
            // are applied; a TMP created on an inactive GameObject never runs Awake/OnEnable
            // and mis-measures its preferredWidth. Defer the initial hide until Open finishes
            // measuring. Shows stay immediate (keeping the page active to measure), as do all
            // runtime toggles / ReSolve (the deferral window is only open during Open). The
            // deferred action re-reads IsOn at drain time rather than hard-coding SetActive
            // (false): the auto-select reconcile can queue a hide for a tab that is then
            // selected (so its page must end up shown) — syncing to the final IsOn is correct
            // for both, and idempotent with the immediate show above.
            var frame = _boundFrame;
            if (!isOn && UI.OwnerScreenOf(this) is PromptUGUI.Application.Screen owner)
                owner.DeferDuringOpen(() => { if (frame != null) frame.GameObject.SetActive(IsOn); });
            else
                frame.GameObject.SetActive(isOn);
        }

        internal void ForceSyncBindFrame(bool isOn) => ApplyBindFrame(isOn);

        private ToggleGroup FindAncestorToggleGroup()
        {
            // OnAttached runs before Screen._nodeMap is populated, so we can't look up
            // the TabBar control by GameObject yet. TabBar.OnAttached has already added
            // its ToggleGroup component to its own GameObject (parent created first
            // during DFS instantiation), so a transform-ancestor GetComponent walk
            // finds it directly without depending on _nodeMap.
            var t = RectTransform.parent;
            while (t != null)
            {
                var g = t.GetComponent<UnityEngine.UI.ToggleGroup>();
                if (g != null) return g;
                t = t.parent;
            }
            return null;
        }

        internal override void ApplyLocaleFont() => ApplyFont();

        private void ApplyFont()
        {
            FontApplier.Apply(_label, _fontType);
        }

        /// <summary>
        /// The selection. Setting <c>true</c> turns every other tab of the group off and shows the
        /// <c>bind</c>-ed page; the group's ToggleGroup does the former while this tab is active,
        /// <see cref="TabGroupCore"/>'s <c>EnforceExclusive</c> when every tab is inactive together.
        ///
        /// <para><b>An inactive tab next to an active one cannot be selected from code.</b>
        /// <c>hidden="true"</c>, or an inactive <c>&lt;Add&gt;</c> block, takes the tab out of the
        /// ToggleGroup (uGUI unregisters a toggle in <c>OnDisable</c> and skips the group logic in
        /// <c>Toggle.Set</c> for it), so turning the visible loser off goes through a group that sees
        /// no member on and — <c>allowSwitchOff=false</c> — flips it straight back on. The winner
        /// would end up off again after its page had already been shown: two pages at once and a
        /// selection announced that never held. The assignment is refused instead, with one warning
        /// per tab. A hidden tab is not a page switch; a page's sub-views switch inside the page.</para>
        /// </summary>
        [UIAttr, Preserve]
        public bool IsOn
        {
            get => _toggle != null && _toggle.isOn;
            set
            {
                if (_toggle == null) return;
                if (value && !_toggle.isOn && !_toggle.IsActive()
                    && _toggle.group != null && _toggle.group.AnyTogglesOn())
                {
                    if (!_warnedInactiveSelect)
                    {
                        _warnedInactiveSelect = true;
                        UILog.Warn(this,
                            $"Tab '{Id}' is inactive (hidden, or in an inactive block) while a visible tab of its " +
                            "group is on: uGUI's ToggleGroup would flip that tab straight back on, so IsOn = true is " +
                            "ignored. A hidden <Tab> is not a page switch — swap a page's sub-views inside the page " +
                            "(toggle Hidden on sibling <Frame>s, or use a nested <TabBar>).");
                    }
                    return;
                }
                var outer = _toggle.BeginOperation();
                try { _toggle.isOn = value; }
                finally { _toggle.EndOperation(outer); }
            }
        }

        /// <summary>
        /// <see cref="IsOn"/>, optionally without animation. <paramref name="animate"/> false lands every
        /// <c>&lt;Animation on="checked"&gt;</c> / <c>reverse-on="unchecked"</c> this change drives on its end
        /// state, the way the Screen's opening does, and snaps the state colours — for this tab and for the one
        /// the group turns off on the way. For syncing a selection from code (restoring it, re-binding a list)
        /// rather than answering the player. Events fire as usual.
        /// </summary>
        public void SetIsOn(bool isOn, bool animate)
        {
            if (animate) IsOn = isOn;
            else InstantState.Run(() => IsOn = isOn);
        }

        [UIAttr, Preserve]
        public string Bind
        {
            set => _bindId = string.IsNullOrWhiteSpace(value) ? null : value;
        }

        [UIAttr, Preserve]
        public string Text
        {
            set
            {
                if (string.IsNullOrEmpty(value) && _label == null) return;
                EnsureLabel().text = value ?? "";
                ContentChanged?.Invoke();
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
                if (_label != null) ApplyFont();
            }
        }

        [UIAttr("fontSize"), Preserve]
        public float FontSize
        {
            set => EnsureLabel().fontSize = value;
        }

        /// <summary>Label text color (theme token / hex / CSS / gradient / <c>/alpha</c>);
        /// distinct from the background <c>color</c>. Empty = default ink.</summary>
        [UIAttr(IsColor = true), Preserve]
        public string TextColor
        {
            set => LabelColorApplier.Apply(EnsureLabel(), value);
        }

        [UIAttr(IsSprite = true), Preserve]
        public string Icon
        {
            set
            {
                if (_icon == null)
                {
                    _icon = ProceduralBuilders.AddImage(RectTransform, "Icon", raycast: false);
                    var rt = _icon.rectTransform;
                    rt.anchorMin = new Vector2(0f, 0.5f);
                    rt.anchorMax = new Vector2(0f, 0.5f);
                    rt.pivot = new Vector2(0.5f, 0.5f);
                    rt.sizeDelta = new Vector2(24f, 24f);
                    rt.anchoredPosition = new Vector2(16f, 0f);     // 4px gap from left edge then center of 24
                    // Shift label right to make room for icon — only if label exists.
                    // If text is applied later, EnsureLabel() reads _icon != null and shifts itself.
                    if (_label != null) _label.rectTransform.offsetMin = new Vector2(32f, 0f);
                }
                _icon.sprite = UI.ResolveSprite(value);
                ContentChanged?.Invoke();
            }
        }

        [UIAttr(IsSprite = true), Preserve]
        public string Sprite
        {
            set
            {
                // sprite="" / sprite="none" → drop the built-in default bg sprite, leaving a
                // plain color-filled rect. Mirrors Btn/Toggle/Image, which null out the same way.
                if (string.IsNullOrEmpty(value) || value == "none")
                {
                    _bg.sprite = null;
                    _bg.type = UnityImage.Type.Simple;
                    _baseType = UnityImage.Type.Simple;
                    return;
                }
                ApplyBgSprite(UI.ResolveSprite(value));
            }
        }

        [UIAttr(IsSprite = true), Preserve]
        public string SelectedSprite
        {
            set
            {
                // "" / "none" → no selected sprite (no swap). No default overlay to clear.
                if (string.IsNullOrEmpty(value) || value == "none")
                {
                    _selectedSprite = null;
                    ReconcileTransition();
                    ApplySelectedSprite();
                    return;
                }
                _selectedSprite = UI.ResolveSprite(value);
                // Mirror <Btn pressedSprite>: the swapped sprite IS the selected feedback, so take the
                // bg off uGUI's built-in ColorTint to avoid double-tinting it.
                ReconcileTransition();
                ApplySelectedSprite();
            }
        }

        // Show the selected sprite by overriding the bg's displayed sprite while IsOn — the authored
        // `sprite` (_bg.sprite) is never touched. Keyed on IsOn (persistent), so hover/press of the
        // selected tab (transient state only) never disturb it.
        private void ApplySelectedSprite()
        {
            if (_bg == null) return;
            var showSelected = IsOn && _selectedSprite != null;
            _bg.overrideSprite = showSelected ? _selectedSprite : null;
            // overrideSprite shares the Image's single `type` field with `sprite`, so re-derive
            // 9-slice vs simple from whichever sprite is now displayed (the override when selected,
            // else the authored bg sprite) — otherwise a bordered selectedSprite over a Simple-typed
            // normal bg (e.g. sprite="") would render un-sliced. Mirrors ApplyBgSprite's rule.
            // Authored selectedSprite carries its own type; otherwise fall back to the base type
            // (default skin = Tiled — blanket "border -> Sliced" would un-tile the textured edges).
            _bg.type = showSelected
                ? ProceduralBuilders.DeriveType(_selectedSprite)
                : _baseType;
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

        /// <summary>
        /// Blend mode for how <see cref="Color"/> combines with the bg sprite — same
        /// <c>multiply</c> / <c>linear</c> (Linear Light) choice as <see cref="Btn"/> / <see cref="Image"/>.
        /// Applies to <c>_bg</c> (where <see cref="Color"/> lands); since <c>selectedSprite</c> swaps the
        /// bg's own <c>overrideSprite</c>, the selected sprite is tinted too. Orthogonal to the
        /// state-colour reactors (which drive <c>color</c>, not material).
        /// </summary>
        [UIAttr, Preserve]
        public string Tint
        {
            set => ImageTint.Apply(_bg, value);
        }

        private void ApplyBgSprite(UnityEngine.Sprite sprite)
        {
            if (sprite == null) return;
            _bg.sprite = sprite;
            _bg.type = ProceduralBuilders.DeriveType(sprite);
            _baseType = _bg.type;
        }

        /// <summary>Absolute bg colour while Hover.</summary>
        [UIAttr(IsColor = true), Preserve] public string HoverColor { set => _hoverColor = value; }
        /// <summary>Absolute bg colour while Pressed.</summary>
        [UIAttr(IsColor = true), Preserve] public string PressedColor { set => _pressedColor = value; }
        /// <summary>Absolute bg colour while this Tab is the active (isOn) one at rest.</summary>
        [UIAttr(IsColor = true), Preserve] public string SelectedColor { set => _selectedColor = value; }
        /// <summary>Absolute bg colour while Disabled.</summary>
        [UIAttr(IsColor = true), Preserve] public string DisabledColor { set => _disabledColor = value; }
        /// <summary>Relative colour multiplier (fans out to subtree) while Hover.</summary>
        [UIAttr(IsColor = true), Preserve] public string HoverModulate { set => _hoverModulate = value; }
        /// <summary>Relative colour multiplier while Pressed.</summary>
        [UIAttr(IsColor = true), Preserve] public string PressedModulate { set => _pressedModulate = value; }
        /// <summary>Relative colour multiplier while active (isOn) at rest.</summary>
        [UIAttr(IsColor = true), Preserve] public string SelectedModulate { set => _selectedModulate = value; }
        /// <summary>Relative colour multiplier while Disabled.</summary>
        [UIAttr(IsColor = true), Preserve] public string DisabledModulate { set => _disabledModulate = value; }

        /// <summary>Content offset (px, Unity sign: negative y = down) while Pressed. <c>""</c>/<c>none</c>=none.</summary>
        [UIAttr, Preserve] public string PressedOffset { set => _pressedOffset = StateOffsetSet.Parse(value); }
        /// <summary>Content offset held while Selected (isOn). Composes with pressedOffset (Pressed wins).</summary>
        [UIAttr, Preserve] public string SelectedOffset { set => _selectedOffset = StateOffsetSet.Parse(value); }

        /// <summary>Broadcasts the Tab's interaction state. Selected = this Tab is the active (isOn) one at rest.</summary>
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

        public Observable<bool> OnValueChanged => _changed;

        void ISfxActivationSink.BeginSfxActivation(bool interactable)
        {
            if (!interactable) RaiseSfx(PromptUGUI.Lint.SfxRules.Deny, SfxGroup());
            else _sfx.Begin(_toggle.isOn);
        }

        void ISfxActivationSink.EndSfxActivation() => _sfx.End();

        // The <TabBar> / <TabMenu> this tab belongs to — looked up after the tab itself (spec §5.3). Found through the
        // ToggleGroup on the group's own GameObject: a bound row has no logical parent to walk.
        private Control SfxGroup() => _toggle.group != null ? UILog.ControlAt(_toggle.group.gameObject) : null;
        public Observable<Unit> OnSelected => _selected;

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

        // ── Caption mirroring, for <TabMenu> (spec §5.2) ───────────────────────────────────
        // A TabMenu's collapsed handle shows whichever Tab is selected. It reads the displayed
        // text / icon back rather than the declared attribute values, so a caption also tracks a
        // BindItems bind() or a code-side assignment — anything that reached the live label.

        /// <summary>What the label currently shows, or null when this Tab never grew one.</summary>
        internal string CaptionText => _label != null ? _label.text : null;

        /// <summary>The icon sprite currently shown, or null when this Tab has no icon.</summary>
        internal UnityEngine.Sprite CaptionIcon => _icon != null ? _icon.sprite : null;

        /// <summary>Raised whenever <see cref="Text"/> or <see cref="Icon"/> changes what is shown.</summary>
        internal event System.Action ContentChanged;

        /// <summary>
        /// Every activation of this Tab, including a click that leaves <c>isOn</c> untouched — see
        /// <see cref="PuiToggle.OnClicked"/> for why <see cref="OnValueChanged"/> cannot serve.
        /// </summary>
        internal Observable<Unit> OnActivated => _toggle.OnClicked;

        /// <summary>Whether a click on it now would act — false when it, or a group around it, is disabled.</summary>
        internal bool AcceptsActivation => _toggle != null && _toggle.IsActive() && _toggle.IsInteractable();

        /// <summary>Test hook: raise <see cref="OnActivated"/> without a live EventSystem.</summary>
        internal void SimulateClickForTests() => _toggle.SimulateClickForTests();

        protected internal override Transform ChildHostTransform
            => _offsetHolder != null ? _offsetHolder : RectTransform;

        void Internal.IStateOffsetHost.EnsureOffsetHolder()
            => _offsetHolder = StateOffsetInstaller.EnsureHolder(GameObject, _offsetHolder);

        internal override void OnAfterApply()
        {
            base.OnAfterApply();
            _toggle.interactable = Interactable;
            _offsetHolder = StateOffsetInstaller.Install(GameObject, _offsetHolder, new StateOffsetSet(_pressedOffset, _selectedOffset));
            // selectedColor is the selection-aware BASE (not a Selected-state absolute), so pass null
            // for the Selected absolute; selectedModulate stays the Selected multiplier.
            var abs = StateColorSet.ResolveAbsolutes(_hoverColor, _pressedColor, null, _disabledColor);
            var mod = StateColorSet.ResolveModulates(_hoverModulate, _pressedModulate, _selectedModulate, StateColorSet.NoneToNull(_disabledModulate));
            ColorSpec? selectedBase = string.IsNullOrWhiteSpace(_selectedColor)
                ? (ColorSpec?)null
                : UI.Theme.ResolveSpec(_selectedColor);
            _bgReactor = StateTintInstaller.Install(GameObject, _toggle, Children, abs, mod, selectedBase, IsOn,
                authoredBase: AuthoredBase());
            ReconcileTransition();
            ApplySelectedSprite();
            // 默认禁用外观：作者未声明任何 disabled* 时整控件去色。
            if (string.IsNullOrWhiteSpace(_disabledColor) && string.IsNullOrWhiteSpace(_disabledModulate))
                DisabledGrayscaleInstaller.Install(GameObject, _toggle, Children);
        }

        /// <summary>
        /// uGUI's ColorTint and our own state visuals are mutually exclusive owners of the bg: a
        /// selected sprite or an installed <see cref="StateTintReactor"/> IS the feedback, so the
        /// built-in tint would double it.
        ///
        /// <para>Computed rather than set one-way. Clearing <c>selectedSprite</c> — a Variant flip, a
        /// theme switch — used to leave the Tab on <c>Transition.None</c> with nothing replacing it,
        /// i.e. no hover or press feedback at all and no attribute the author could write to get it
        /// back.</para>
        /// </summary>
        private void ReconcileTransition() =>
            // A procedural surface retires the Image selectedSprite swaps, so the swap shows
            // nothing — handing feedback to it would leave the Tab with none at all. Same reasoning
            // as the paragraph above, one step further.
            _toggle.transition = _bgReactor != null || (!SurfaceIsDrawing && _selectedSprite != null)
                ? Selectable.Transition.None
                : Selectable.Transition.ColorTint;

        public override void Dispose()
        {
            Internal.LocaleFonts.Remove(this);
            _changed.Dispose();
            _selected.Dispose();
            base.Dispose();
        }
    }
}
