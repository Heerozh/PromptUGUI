using System;
using PromptUGUI.Application;
using PromptUGUI.Controls.Internal;
using PromptUGUI.Registry;
using R3;
using TMPro;
using UnityEngine;

namespace PromptUGUI.Controls
{
    public sealed class Text : Control
    {
        private const string LinkContradiction =
            "has OnLinkClicked subscribers, so its links can never be clicked. Drop raycastTarget=\"false\" — " +
            "the links alone catch the pointer, the rest of the text stays click-through.";

        private TMP_Text _tmp;
        private string _fontType = "default";
        private bool _autosize;
        // The authored size. _tmp.fontSize is where the last fit landed — see TextFit.
        private float _size;
        // The margin the TMP came with (a prefab's; zero for ours) — autosize adds its slack to it.
        private Vector4 _margin;
        // `overflow` was written (declared or from code), so autosize's ellipsis default stays out.
        private bool _overflowWritten;
        private RaycastIntent _raycast;

        // drag= / drop= fold into the same decision (spec 2026-11-16-drag-drop, 7.3).
        private protected override void ApplyDragHit(bool persistent, bool session) => _raycast.SetDrag(persistent, session);

        private Subject<string> _linkClicked;

        internal TMP_Text TmpComponent => _tmp;

        public override void OnAttached()
        {
            _tmp = GameObject.GetComponent<TMP_Text>();
            if (_tmp == null)
            {
                _tmp = GameObject.AddComponent<TextMeshProUGUI>();
                // Everything TMP's Awake would set, now — the Awake itself may run long after this
                // node has been measured and applied (a row bound into a hidden page). See TmpPrimer.
                TmpPrimer.Prime(_tmp);
                _tmp.color = ProceduralBuilders.DefaultLabelColor;
                // An unwritten `align` is the documented left + middle, not TMP's own top-left: a
                // one-line label in a box taller than its line sits in the middle of the box, the
                // way the label a <Btn> draws does. ParseAlign(null) is that default, so the two
                // cannot drift apart. A prefab-backed text keeps the alignment its prefab was given.
                var (h, v) = ParseAlign(null);
                _tmp.horizontalAlignment = h;
                _tmp.verticalAlignment = v;
            }
            // TMP defaults to true, which silently put every <Text> in the raycast list — text is
            // click-through unless the author writes raycastTarget="true" (spec 2026-09-15 §3), or
            // something subscribes to its links.
            _raycast = new RaycastIntent(_tmp, this, LinkContradiction);
            _size = _tmp.fontSize;
            _margin = _tmp.margin;
            ApplyFont();
            Internal.LocaleFonts.Add(this);
        }

        public override void Dispose()
        {
            Internal.LocaleFonts.Remove(this);
            _linkClicked?.Dispose();
            base.Dispose();
        }

        /// <summary>
        /// The id of the TMP <c>&lt;link="id"&gt;</c> the user clicked, looked up in the layout on
        /// screen when the click lands — a row a list recycled, or a text rewritten since, reports what
        /// it shows now (spec 2026-09-30-text-link-click). Subscribe once per bind, <c>.AddTo(row)</c>.
        /// <para>Reading it makes the links hit-testable — only the links, unless the author wrote
        /// <c>raycastTarget="true"</c>. Left button only; <c>interactable="false"</c> on the text or an
        /// ancestor mutes them. Any other click on the text goes on to its ancestors.</para>
        /// </summary>
        public Observable<string> OnLinkClicked
        {
            get
            {
                if (_linkClicked == null)
                {
                    _linkClicked = new Subject<string>();
                    GameObject.AddComponent<TextLinkClicker>()
                        .Init(_tmp, () => _raycast.Authored == true, _linkClicked.OnNext);
                }
                _raycast.Want();
                return _linkClicked;
            }
        }

        internal override void ApplyLocaleFont() => ApplyFont();

        private void ApplyFont()
        {
            FontApplier.Apply(_tmp, _fontType);
        }

        [UIAttr("text"), Preserve]
        public string TextValue
        {
            set => _tmp.text = value ?? "";
        }

        internal override string PeekDefaultText() => _tmp != null ? _tmp.text : null;

        [UIAttr("fontSize"), Preserve]
        public float Size
        {
            set
            {
                _size = value;
                if (_autosize) ApplyFit();
                else _tmp.fontSize = value;
            }
        }

        /// <summary>
        /// Fit a text that is too long for its box: glyphs up to 10 % narrower, then the font down to
        /// 80 %, then — unless <c>overflow</c> is written — an ellipsis (spec 2026-12-23-text-fit). With
        /// <c>wrap="false"</c> only the width counts; a text that wraps is fitted to the height as well.
        /// </summary>
        [UIAttr, Preserve]
        public bool Autosize
        {
            set
            {
                if (_tmp == null || value == _autosize) return;
                _autosize = value;
                if (_autosize)
                {
                    ApplyFit();
                }
                else
                {
                    TextFit.Off(_tmp, _size);
                    _tmp.margin = _margin;
                }
                if (!_overflowWritten)
                    _tmp.overflowMode = _autosize ? TextOverflowModes.Ellipsis : TextOverflowModes.Overflow;
            }
        }

        // `fontSize`, `wrap` and `align` all feed the fit and may be applied in any order, so each re-runs it.
        private void ApplyFit()
        {
            if (!_autosize) return;
            TextFit.On(_tmp, _size);
            _tmp.margin = TextFit.Wraps(_tmp) ? _margin : _margin + TextFit.Slack(_tmp, _size);
        }

        // The last value written (`color` is runtime-owned — the RuntimeStateAttr, compared by what was
        // written), and whether code wrote it: a code-written token is re-resolved at the end of every
        // pass, so it follows the theme like a declared one does — the applier only skips the declaration.
        private string _color;
        private bool _colorFromCode;

        internal override string PeekRuntimeState() => _color;

        /// <summary>
        /// Text colour (theme token / hex / CSS / gradient / <c>/alpha</c>). Runtime-owned: the declared
        /// value is the initial one, and once code has written another, a ReSolve (resize / Variant /
        /// Theme) keeps the code's — a token the code wrote is still resolved by the current theme. An
        /// untouched text follows its <c>color.variant</c> override and its theme's style pack.
        /// </summary>
        [UIAttr(IsColor = true), Preserve]
        public string Color
        {
            set
            {
                _color = value;
                _colorFromCode = !InApplyPass;
                ApplyColor(value);
            }
        }

        private void ApplyColor(string value)
        {
            var spec = UI.Theme.ResolveSpec(value);
            Internal.GradientStopWarning.IfMoved(spec, GameObject, "<Text> color=");
            if (spec.IsGradient)
            {
                _tmp.enableVertexGradient = true;
                _tmp.colorGradient = spec.ToVertexGradient();
                _tmp.color = UnityEngine.Color.white;
            }
            else
            {
                _tmp.enableVertexGradient = false;
                _tmp.color = spec.Start;
            }
        }

        [UIAttr, Preserve]
        public string Align
        {
            set
            {
                var (h, v) = ParseAlign(value);
                _tmp.horizontalAlignment = h;
                _tmp.verticalAlignment = v;
                ApplyFit();
            }
        }

        private static readonly char[] AlignSeparators = { '-', ' ' };

        // Maps the `align` string onto TMP's two independent alignment axes. Tokens are
        // hyphen- or space-separated and order-independent (e.g. "bottom-right" == "right-bottom");
        // the last token seen per axis wins. Horizontal defaults to Left, vertical to Middle, so the
        // legacy `left`/`center`/`right` values keep their old vertically-centred behaviour while the
        // full TMP grid (6 horizontal × 6 vertical) is now reachable.
        internal static (HorizontalAlignmentOptions, VerticalAlignmentOptions) ParseAlign(string value)
        {
            var h = HorizontalAlignmentOptions.Left;
            var v = VerticalAlignmentOptions.Middle;
            if (!string.IsNullOrEmpty(value))
            {
                foreach (var raw in value.Split(AlignSeparators, StringSplitOptions.RemoveEmptyEntries))
                {
                    switch (raw.Trim().ToLowerInvariant())
                    {
                        case "left": h = HorizontalAlignmentOptions.Left; break;
                        case "center": h = HorizontalAlignmentOptions.Center; break;
                        case "right": h = HorizontalAlignmentOptions.Right; break;
                        case "justified": h = HorizontalAlignmentOptions.Justified; break;
                        case "flush": h = HorizontalAlignmentOptions.Flush; break;
                        case "geo": h = HorizontalAlignmentOptions.Geometry; break;
                        case "top": v = VerticalAlignmentOptions.Top; break;
                        case "middle": v = VerticalAlignmentOptions.Middle; break;
                        case "bottom": v = VerticalAlignmentOptions.Bottom; break;
                        case "baseline": v = VerticalAlignmentOptions.Baseline; break;
                        case "midline": v = VerticalAlignmentOptions.Geometry; break;
                        case "capline": v = VerticalAlignmentOptions.Capline; break;
                        default:
                            throw new ArgumentException(
                                $"align token '{raw}' is not a horizontal "
                                + "(left|center|right|justified|flush|geo) or vertical "
                                + "(top|middle|bottom|baseline|midline|capline) keyword");
                    }
                }
            }
            return (h, v);
        }

        [UIAttr, Preserve]
        public bool Wrap
        {
            set
            {
#if UNITY_2023_1_OR_NEWER
                _tmp.textWrappingMode = value ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
#else
                _tmp.enableWordWrapping = value;
#endif
                ApplyFit();
            }
        }

        // What to do once auto-sizing (if any) has done its best and the text still doesn't fit the
        // rect. Orthogonal to `wrap`. Omitting the attribute leaves TMP's default (Overflow) untouched,
        // except under `autosize`, which ends in an ellipsis unless told otherwise.
        [UIAttr, Preserve]
        public string Overflow
        {
            set
            {
                _tmp.overflowMode = ParseOverflow(value);
                _overflowWritten = true;
            }
        }

        internal static TextOverflowModes ParseOverflow(string value)
        {
            switch ((value ?? "").Trim().ToLowerInvariant())
            {
                case "overflow": return TextOverflowModes.Overflow;
                case "ellipsis": return TextOverflowModes.Ellipsis;
                case "truncate": return TextOverflowModes.Truncate;
                default:
                    throw new ArgumentException(
                        $"overflow value '{value}' is not one of overflow|ellipsis|truncate");
            }
        }

        /// <summary>
        /// Whether the whole text catches the pointer. Default false (spec 2026-09-15 §3); turn it on
        /// for a label that must be hit in its own right — inside a control it is never needed, the
        /// control's own hit layer is under it. Unwritten, <see cref="OnLinkClicked"/> subscribers make
        /// the links alone hit; an explicit false wins over them and is reported once.
        /// </summary>
        [UIAttr, Preserve]
        public bool RaycastTarget
        {
            set => _raycast.SetAuthored(value);
        }

        // Cleared per pass so a variant-only raycastTarget.mobile turns off again when the variant
        // leaves — a setter that does not run is the only signal that the attribute is gone.
        internal override void OnBeforeApply() => _raycast.BeginPass();

        // The per-pass settle: an attribute the pass did not declare reads as the default. (Not a
        // workaround for TMP's Awake — OnAttached defuses that at creation, which is the only place
        // that also covers a node whose Awake runs after this pass.)
        internal override void OnAfterApply()
        {
            _raycast.EndPass();
            // A pass that skipped the declared colour because code owns it: the code's token, under the
            // theme this pass resolves against.
            if (_colorFromCode && _color != null) ApplyColor(_color);
        }

        [UIAttr, Preserve]
        public string Font
        {
            set
            {
                _fontType = string.IsNullOrEmpty(value) ? "default" : value;
                ApplyFont();
            }
        }

        public override Vector2? GetNativeSize()
        {
            if (_tmp == null || string.IsNullOrEmpty(_tmp.text)) return null;
            // Measure the text's *unconstrained* natural size (TMP's k_LargePositiveVector2 margin),
            // NOT _tmp.preferredHeight — that getter measures against the live RectTransform width.
            // On a ReSolve (e.g. locale switch) the rect still holds the PREVIOUS solve's width, so a
            // short→long text change (narrow zh → wide en) wrapped the new text against that stale
            // narrow width and doubled the reported height (the demo plaque <Text anchor="center">
            // jumped 21→42 px on zh→en). GetPreferredValues ignores the rect, giving the true
            // unwrapped height — consistent with the fresh-build path (rect width 0 → also unconstrained).
            return _tmp.GetPreferredValues(_tmp.text);
        }

        // TMP_Text is itself a live ILayoutElement, so inside a V/HStack an author-omitted axis is left
        // to TMP's own dynamic measurement instead of a frozen native snapshot — height then follows the
        // wrapped content. See Control.UsesIntrinsicLayoutSize. Free-positioning still uses GetNativeSize.
        protected internal override bool UsesIntrinsicLayoutSize => true;
    }
}
