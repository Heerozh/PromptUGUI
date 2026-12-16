using System;
using System.Collections.Generic;
using PromptUGUI.Application;
using PromptUGUI.Controls.Internal;
using PromptUGUI.IR;
using PromptUGUI.Layout;
using PromptUGUI.Registry;
using R3;
using TMPro;
using UnityEngine;
using UnityImage = UnityEngine.UI.Image;

namespace PromptUGUI.Controls
{
    /// <summary>
    /// One column of a table, as a part element of <c>&lt;ScrollList&gt;</c> (spec 2026-12-09-scrolllist-table §4.1): the
    /// column's declaration — which cell of the row template it shows (<c>cell</c>), how wide it is (<c>width</c> /
    /// <c>grow</c>), whether and which way it sorts (<c>sort</c>) — and its header cell, a button.
    /// <para>The header cell is a <see cref="PuiButton"/> like <see cref="Btn"/>'s, with the state visuals of a
    /// <see cref="Tab"/>: <c>Selected</c> means "this column sorts the list" (<see cref="PuiButton.SetOn"/>), so
    /// <c>selectedColor</c> / <c>selectedModulate</c> / <c>selectedSprite</c> / <c>&lt;Show on="state-selected"&gt;</c> mark
    /// the sorting column. The direction is a state of its own: <c>sort-asc</c> / <c>sort-desc</c> / <c>sort-none</c>
    /// (spec §5.10). A click does not sort by itself — the list does, and tells the column (<see cref="SetSortState"/>).</para>
    /// <para>Geometry belongs to the list: it places the column in its header row and sizes it to the column's solved
    /// width and the header's height (<see cref="Place"/>). <c>width</c> is read as declared
    /// (<see cref="Control.OnDeclaredSize"/>) — the solved width may have grown past it.</para>
    /// </summary>
    public sealed class Column : ProceduralControl, ISfxActivationSink
    {
        internal const string TagName = "Column";

        private UnityImage _bg;
        private PuiButton _btn;
        private TMP_Text _label;
        private UnityImage _caret;
        private string _fontType = "default";
        private readonly Subject<Unit> _click = new();
        private UnityImage.Type _baseType;
        private StateTintReactor _bgReactor;
        private Sprite _selectedSprite;

        private string _color;
        private string _textColor;
        private string _hoverColor, _pressedColor, _selectedColor, _disabledColor;
        private string _hoverModulate, _pressedModulate, _selectedModulate, _disabledModulate;

        private string _align = "left";
        private SortDirection? _sortFirst;
        private bool _sorted;
        private SortDirection _direction = SortDirection.Descending;
        private bool _customSortVisual;
        private List<(int Want, Action Reevaluate)> _sortShows;

        // The caret's side, the padding beside the label, as fractions of the header's height.
        private const float CaretFraction = 0.4f;
        private const float PadFraction = 0.2f;
        private const float DefaultHeight = 32f;

        /// <summary>Set by the list that adopted this column: called when the column changes what the list lays out.</summary>
        internal Action LayoutChanged { get; set; }

        public override void OnAttached()
        {
            _bg = GameObject.GetComponent<UnityImage>() ?? GameObject.AddComponent<UnityImage>();
            _bg.color = ProceduralBuilders.DefaultBtnColor;
            ProceduralBuilders.ApplyDefaultSlicedSprite(_bg);
            _baseType = _bg.type;
            _btn = GameObject.GetComponent<PuiButton>() ?? GameObject.AddComponent<PuiButton>();
            _btn.targetGraphic = _bg;
            _btn.SfxSink = this;
            _btn.onClick.AddListener(() => _click.OnNext(Unit.Default));
            Internal.LocaleFonts.Add(this);
        }

        private protected override GameObject SurfaceHost => GameObject;
        private protected override UnityEngine.UI.Selectable SurfaceSelectable => _btn;

        // Chrome of the list: never a slot in a layout group, never a preferred size for one.
        protected internal override bool ParticipatesInLayout => false;

        // Whatever ApplyCommon writes, the list's Place writes over it; top-left keeps a numeric width valid.
        protected override AnchorPreset GetDefaultAnchor(SizeSpec sizeSpec)
            => new(AnchorVertical.Top, AnchorHorizontal.Left);

        // ───── the declaration ─────

        /// <summary>The row template's cell this column shows: the root's direct child with this <c>id</c>. Also the name
        /// of the column's sort key (<see cref="ScrollList.SortKey{T,TValue}"/>).</summary>
        [UIAttr, Preserve]
        public string Cell
        {
            get => _cell;
            set
            {
                var cell = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                if (cell == _cell) return;
                _cell = cell;
                LayoutChanged?.Invoke();
            }
        }

        private string _cell;

        /// <summary>The declared width, a plain number (spec §4.1); null when none was declared or it is not a number.</summary>
        internal float? DeclaredWidth { get; private set; }

        internal override void OnDeclaredSize(SizeSpec sizeSpec)
        {
            float? width = null;
            if (sizeSpec.HasWidth && !sizeSpec.IsNativeWidth && !sizeSpec.IsFlexibleWidth && !sizeSpec.IsHugWidth
                && !sizeSpec.IsFractionalWidth && !sizeSpec.IsClampedWidth)
                width = Mathf.Max(0f, sizeSpec.Width);
            if (width == DeclaredWidth) return;
            DeclaredWidth = width;
            LayoutChanged?.Invoke();
        }

        /// <summary>How much of a row's spare width this column takes, relative to the others (CSS <c>flex-grow</c>).</summary>
        [UIAttr, Preserve]
        public float Grow
        {
            get => _grow;
            set
            {
                var grow = Mathf.Max(0f, value);
                if (Mathf.Approximately(grow, _grow)) return;
                _grow = grow;
                LayoutChanged?.Invoke();
            }
        }

        private float _grow;

        /// <summary><c>none</c> (default): the column does not sort. <c>asc</c> / <c>desc</c>: it sorts, that way first.</summary>
        [UIAttr("sort"), Preserve]
        public string SortAttr
        {
            set
            {
                SortDirection? first;
                switch ((value ?? "").Trim().ToLowerInvariant())
                {
                    case "":
                    case "none": first = null; break;
                    case "asc": first = SortDirection.Ascending; break;
                    case "desc": first = SortDirection.Descending; break;
                    default:
                        UILog.Warn(this, $"<Column cell='{_cell}' sort='{value}'> is not none / asc / desc; the column does not sort.");
                        first = null;
                        break;
                }
                if (first == _sortFirst) return;
                _sortFirst = first;
                LayoutContent();
            }
        }

        /// <summary>The direction a first click sorts this column in; null when it does not sort.</summary>
        internal SortDirection? SortFirst => _sortFirst;

        /// <summary>Whether a click on this header sorts the list: a sorting column that is interactable.</summary>
        internal bool Sortable => _sortFirst.HasValue && Interactable;

        /// <summary>The header's text alignment: <c>left</c> (default), <c>center</c> or <c>right</c>.</summary>
        [UIAttr, Preserve]
        public string Align
        {
            set
            {
                var align = (value ?? "").Trim().ToLowerInvariant();
                if (align != "left" && align != "center" && align != "right")
                {
                    if (!string.IsNullOrEmpty(align))
                        UILog.Warn(this, $"<Column cell='{_cell}' align='{value}'> is not left / center / right; using left.");
                    align = "left";
                }
                _align = align;
                if (_label != null) _label.alignment = AlignmentOf(_align);
            }
        }

        private static TextAlignmentOptions AlignmentOf(string align) =>
            align == "center" ? TextAlignmentOptions.Center
            : align == "right" ? TextAlignmentOptions.Right
            : TextAlignmentOptions.Left;

        // ───── the label ─────

        private TMP_Text EnsureLabel()
        {
            if (_label != null) return _label;
            _label = ProceduralBuilders.AddText(RectTransform, "Label");
            _label.alignment = AlignmentOf(_align);
            _label.fontSize = 24;
#if UNITY_2023_1_OR_NEWER
            _label.textWrappingMode = TextWrappingModes.NoWrap;
#else
            _label.enableWordWrapping = false;
#endif
            _label.overflowMode = TextOverflowModes.Ellipsis;
            ApplyFont();
            LayoutContent();
            return _label;
        }

        internal override void ApplyLocaleFont() => ApplyFont();

        private void ApplyFont() => FontApplier.Apply(_label, _fontType);

        [UIAttr, Preserve]
        public string Text
        {
            set
            {
                if (string.IsNullOrEmpty(value) && _label == null) return;
                EnsureLabel().text = value ?? "";
            }
        }

        internal override string PeekDefaultText() => _label != null ? _label.text : null;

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

        /// <summary>Label (and default caret) colour; distinct from the background <c>color</c>. Empty = default ink.</summary>
        [UIAttr(IsColor = true), Preserve]
        public string TextColor
        {
            set
            {
                _textColor = value;
                LabelColorApplier.Apply(EnsureLabel(), value);
                ApplyCaretColor();
            }
        }

        public override Vector2? GetNativeSize()
        {
            var width = DeclaredWidth ?? 0f;
            if (_label != null && !string.IsNullOrEmpty(_label.text))
            {
                var pref = _label.GetPreferredValues(_label.text);
                return new Vector2(Mathf.Max(width, pref.x), Mathf.Max(DefaultHeight, pref.y));
            }
            return new Vector2(width, DefaultHeight);
        }

        // ───── the surface ─────

        [UIAttr(IsColor = true), Preserve]
        public string Color
        {
            set
            {
                _color = value;
                var spec = UI.Theme.ResolveSpec(value);
                ColorApplier.Apply(_bg, spec);
                Surface.SetFill(spec);
                if (!InApplyPass) _bgReactor?.SetBase(spec);
            }
        }

        private ColorSpec? AuthoredBase()
            => string.IsNullOrWhiteSpace(_color) ? (ColorSpec?)null : UI.Theme.ResolveSpec(_color);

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
                if (string.IsNullOrEmpty(value) || value == "none")
                {
                    _bg.sprite = null;
                    _bg.type = UnityImage.Type.Simple;
                    _baseType = UnityImage.Type.Simple;
                    return;
                }
                _bg.sprite = UI.ResolveSprite(value);
                ProceduralBuilders.AutoSlice(_bg);
                _baseType = _bg.type;
            }
        }

        /// <summary>The background sprite while this column sorts the list.</summary>
        [UIAttr(IsSprite = true), Preserve]
        public string SelectedSprite
        {
            set
            {
                _selectedSprite = string.IsNullOrEmpty(value) || value == "none" ? null : UI.ResolveSprite(value);
                ApplySelectedSprite();
            }
        }

        private void ApplySelectedSprite()
        {
            if (_bg == null) return;
            var show = _sorted && _selectedSprite != null;
            _bg.overrideSprite = show ? _selectedSprite : null;
            _bg.type = show ? ProceduralBuilders.DeriveType(_selectedSprite) : _baseType;
        }

        [UIAttr(IsColor = true), Preserve] public string HoverColor { set => _hoverColor = value; }
        [UIAttr(IsColor = true), Preserve] public string PressedColor { set => _pressedColor = value; }
        /// <summary>Background colour while this column sorts the list (at rest; hover / press / disabled compose on it).</summary>
        [UIAttr(IsColor = true), Preserve] public string SelectedColor { set => _selectedColor = value; }
        [UIAttr(IsColor = true), Preserve] public string DisabledColor { set => _disabledColor = value; }
        [UIAttr(IsColor = true), Preserve] public string HoverModulate { set => _hoverModulate = value; }
        [UIAttr(IsColor = true), Preserve] public string PressedModulate { set => _pressedModulate = value; }
        [UIAttr(IsColor = true), Preserve] public string SelectedModulate { set => _selectedModulate = value; }
        [UIAttr(IsColor = true), Preserve] public string DisabledModulate { set => _disabledModulate = value; }

        public override bool Interactable
        {
            get => base.Interactable;
            set
            {
                base.Interactable = value;
                if (_btn != null) _btn.interactable = value;
            }
        }

        public override bool Hidden
        {
            get => base.Hidden;
            set
            {
                if (value == base.Hidden) return;
                base.Hidden = value;
                LayoutChanged?.Invoke();
            }
        }

        internal override void OnAfterApply()
        {
            base.OnAfterApply();
            _btn.interactable = Interactable;
            var abs = StateColorSet.ResolveAbsolutes(_hoverColor, _pressedColor, null, _disabledColor);
            var mod = StateColorSet.ResolveModulates(_hoverModulate, _pressedModulate, _selectedModulate,
                StateColorSet.NoneToNull(_disabledModulate));
            ColorSpec? selectedBase = string.IsNullOrWhiteSpace(_selectedColor)
                ? (ColorSpec?)null
                : UI.Theme.ResolveSpec(_selectedColor);
            _bgReactor = StateTintInstaller.Install(GameObject, _btn, Children, abs, mod, selectedBase, _sorted,
                authoredBase: AuthoredBase());
            _btn.transition = _bgReactor != null || (!SurfaceIsDrawing && _selectedSprite != null)
                ? UnityEngine.UI.Selectable.Transition.None
                : UnityEngine.UI.Selectable.Transition.ColorTint;
            ApplySelectedSprite();
            if (string.IsNullOrWhiteSpace(_disabledColor) && string.IsNullOrWhiteSpace(_disabledModulate))
                DisabledGrayscaleInstaller.Install(GameObject, _btn, Children);
            LayoutContent();
            LayoutChanged?.Invoke();
        }

        // ───── placement (the list's) ─────

        /// <summary>
        /// Puts the header cell at <paramref name="x"/> of its parent (the header row, or its scrolled strip), the solved
        /// <paramref name="width"/> wide and as tall as the parent.
        /// </summary>
        internal void Place(float x, float width)
        {
            var rt = RectTransform;
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.sizeDelta = new Vector2(width, 0f);
            rt.anchoredPosition = new Vector2(x, 0f);
            LayoutContent();
        }

        // The label fills the cell beside the padding; the caret sits at the right end. The label keeps the caret's
        // room whether or not the column sorts the list right now, so the text does not move when it starts to.
        private void LayoutContent()
        {
            var h = RectTransform != null ? RectTransform.rect.height : 0f;
            if (h <= 0f) h = DefaultHeight;
            var pad = Mathf.Round(h * PadFraction);
            var caretSide = Mathf.Round(h * CaretFraction);
            var showsCaret = _sortFirst.HasValue && !_customSortVisual;
            if (showsCaret) EnsureCaret();
            if (_caret != null)
            {
                var crt = _caret.rectTransform;
                crt.sizeDelta = new Vector2(caretSide, caretSide);
                crt.anchoredPosition = new Vector2(-pad, 0f);
                _caret.gameObject.SetActive(showsCaret && _sorted);
                // The stock caret points down: descending as is, ascending turned over.
                crt.localEulerAngles = new Vector3(0f, 0f, _direction == SortDirection.Ascending ? 180f : 0f);
            }
            if (_label != null)
            {
                var lrt = _label.rectTransform;
                lrt.anchorMin = Vector2.zero;
                lrt.anchorMax = Vector2.one;
                lrt.offsetMin = new Vector2(pad, 0f);
                lrt.offsetMax = new Vector2(-(pad + (showsCaret ? caretSide + pad * 0.5f : 0f)), 0f);
            }
        }

        private void EnsureCaret()
        {
            if (_caret != null) return;
            _caret = ProceduralBuilders.AddImage(RectTransform, "Caret", raycast: false);
            ProceduralBuilders.ApplyDefaultSimpleSprite(_caret, ProceduralBuilders.SpriteCaret);
            var crt = _caret.rectTransform;
            crt.anchorMin = new Vector2(1f, 0.5f);
            crt.anchorMax = new Vector2(1f, 0.5f);
            crt.pivot = new Vector2(1f, 0.5f);
            ApplyCaretColor();
        }

        private void ApplyCaretColor()
        {
            if (_caret == null) return;
            if (string.IsNullOrWhiteSpace(_textColor)) _caret.color = ProceduralBuilders.DefaultLabelColor;
            else ColorApplier.Apply(_caret, UI.Theme.ResolveSpec(_textColor));
        }

        /// <summary>The default caret, for tests: null when the column has none.</summary>
        internal UnityImage CaretImage => _caret;

        internal TMP_Text LabelText => _label;

        // ───── the sort state (the list's) ─────

        /// <summary>Whether this column sorts the list now.</summary>
        public bool IsSorted => _sorted;

        /// <summary>The direction this column sorts the list in; meaningful while <see cref="IsSorted"/>.</summary>
        public SortDirection Direction => _direction;

        /// <summary>The list tells the column whether it sorts the list, and which way.</summary>
        internal void SetSortState(bool sorted, SortDirection direction)
        {
            var changed = sorted != _sorted || (sorted && direction != _direction);
            _sorted = sorted;
            _direction = direction;
            if (_btn != null) _btn.SetOn(sorted);
            _bgReactor?.SetSelected(sorted);
            ApplySelectedSprite();
            LayoutContent();
            if (!changed) return;
            NotifySortShows();
            _sortStateChanged?.OnNext(SortShowState);
        }

        // ── the sort-* <Show> blocks (spec §5.10) ──

        /// <summary>0 = <c>sort-none</c>, 1 = <c>sort-asc</c>, 2 = <c>sort-desc</c>.</summary>
        internal int SortShowState => !_sorted ? 0 : _direction == SortDirection.Ascending ? 1 : 2;

        /// <summary>The <see cref="SortShowState"/> a <c>sort-*</c> trigger kind stands for.</summary>
        internal static int SortShowStateOf(TriggerKind kind) =>
            kind switch { TriggerKind.SortAsc => 1, TriggerKind.SortDesc => 2, _ => 0 };

        private Subject<int> _sortStateChanged;

        /// <summary>The new <see cref="SortShowState"/> on every change: what <c>&lt;Trigger on="sort-*"&gt;</c> and
        /// <c>&lt;Animation on="sort-*"&gt;</c> listen to.</summary>
        internal Observable<int> OnSortShowState => _sortStateChanged ??= new Subject<int>();

        /// <summary>
        /// A <c>&lt;Show on="sort-*"&gt;</c> under this column: re-evaluated now and on every change. One of these replaces
        /// the default caret — the author draws the direction.
        /// </summary>
        internal void RegisterSortShow(int want, Action reevaluate)
        {
            (_sortShows ??= new List<(int, Action)>()).Add((want, reevaluate));
            if (!_customSortVisual)
            {
                _customSortVisual = true;
                if (_caret != null) _caret.gameObject.SetActive(false);
                LayoutContent();
            }
            reevaluate();
        }

        private void NotifySortShows()
        {
            if (_sortShows == null) return;
            foreach (var (_, act) in _sortShows) act();
        }

        // ───── events ─────

        /// <summary>Every click on the header, whether or not the column sorts. The list sorts on its own; this is for
        /// anything else a host wants to do with a header click.</summary>
        public Observable<Unit> OnClick => _click;

        /// <summary>The header cell's interaction state; <c>Selected</c> = this column sorts the list (at rest).</summary>
        public Observable<InteractState> OnState => _btn.OnState;

        void ISfxActivationSink.BeginSfxActivation(bool interactable) =>
            RaiseSfx(interactable ? PromptUGUI.Lint.SfxRules.Click : PromptUGUI.Lint.SfxRules.Deny);

        void ISfxActivationSink.EndSfxActivation() { }

        /// <summary>Test hook: a click without an EventSystem.</summary>
        internal void SimulateClick()
        {
            if (_btn != null && _btn.IsActive() && _btn.IsInteractable()) _btn.onClick.Invoke();
        }

        public override void Dispose()
        {
            Internal.LocaleFonts.Remove(this);
            _click.Dispose();
            _sortStateChanged?.Dispose();
            base.Dispose();
        }
    }
}
