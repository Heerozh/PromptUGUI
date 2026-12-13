using System;
using System.Collections.Generic;
using PromptUGUI.Application;
using PromptUGUI.Controls.Internal;
using PromptUGUI.Parser;
using PromptUGUI.Registry;
using R3;
using UnityEngine;
using UnityEngine.UI;
using UnityImage = UnityEngine.UI.Image;

namespace PromptUGUI.Controls
{
    public sealed class Carousel : Control
    {
        private CarouselView _view;
        private RectTransform _strip;
        private readonly Subject<int> _currentChanged = new();

        // itemTemplate / BindItems
        private string _itemTemplate = "Frame";
        private Func<RectTransform, IControl> _factory;
        private IDisposable _itemsSub;

        // 指示点样式（attr 暂存，OnAfterApply 时下发给 _view）
        private string _dotsAnchor;
        private Vector2 _dotSize = new(8f, 8f);
        private float _dotSpacing = 6f;
        private string _dotMargin;
        private string _dotSprite;
        private string _dotSelectedSprite;
        private string _dotTint;
        private string _dotColor;
        private string _dotSelectedColor;
        private string _dotHoverColor;
        private string _dotPressedColor;
        private bool _dotTriSlice;

        public override Vector2? GetNativeSize() => new Vector2(200f, 120f);

        public override void OnAttached()
        {
            var viewport = ProceduralBuilders.AddChild(RectTransform, "Viewport");
            // 透明 raycast catcher：保证视口任意位置都能起拖（拖动事件冒泡到 root 的 CarouselView）。
            var catcher = viewport.gameObject.AddComponent<UnityImage>();
            catcher.color = new Color(0f, 0f, 0f, 0f);
            catcher.raycastTarget = true;
            viewport.gameObject.AddComponent<RectMask2D>();

            _strip = ProceduralBuilders.AddChild(viewport, "Strip");
            var indicator = ProceduralBuilders.AddChild(RectTransform, "Indicator");

            _view = GameObject.AddComponent<CarouselView>();
            _view.Init(RectTransform, viewport, _strip, indicator);
            _view.OnCurrent = i =>
            {
                // A page the user turned, before OnCurrentChanged (spec 2026-11-23-ui-sfx-cues §7.8).
                if (_view.InUserGesture) RaiseSfx(PromptUGUI.Lint.SfxRules.Flip);
                _currentChanged.OnNext(i);
            };
        }

        // 静态 XML 子卡 + BindItems 建的卡都进 Strip。
        protected internal override Transform ChildHostTransform => _strip;

        [UIAttr, Preserve]
        public string ItemTemplate
        {
            set { _itemTemplate = string.IsNullOrEmpty(value) ? "Frame" : value; _factory = null; }
        }

        [UIAttr, Preserve]
        public bool Loop { set => _view.SetLoop(value); }

        [UIAttr, Preserve]
        public float Transition { set => _view.SetTransition(value); }

        [UIAttr, Preserve]
        public bool Fill { set => _view.SetFill(value); }

        [UIAttr, Preserve]
        public float Spacing { set => _view.SetSpacing(value); }

        // ── Edge curves and tilted cards (spec 2026-12-13-carousel-tilt §4) ─────────────────────────
        // Reset at the start of every attribute pass (OnBeforeApply), so a value only a variant declared goes
        // away with the variant; a write from C# outside a pass re-places the cards at once.

        /// <summary><c>edgeScale</c>: a number, or a comma list of the 1st, 2nd, … neighbour's scale.</summary>
        [UIAttr("edgeScale"), Preserve]
        public string EdgeScaleCurve
        {
            set { _view.SetEdgeScale(Curve("edgeScale", value, EdgeChannel.Scale)); EdgesChanged(); }
        }

        /// <summary><c>edgeAlpha</c>: a number, or a comma list of the 1st, 2nd, … neighbour's opacity.</summary>
        [UIAttr("edgeAlpha"), Preserve]
        public string EdgeAlphaCurve
        {
            set { _view.SetEdgeAlpha(Curve("edgeAlpha", value, EdgeChannel.Alpha)); EdgesChanged(); }
        }

        /// <summary>C# shorthand for a single <c>edgeScale</c> value.</summary>
        public float EdgeScale { set { _view.SetEdgeScale(value); EdgesChanged(); } }

        /// <summary>C# shorthand for a single <c>edgeAlpha</c> value.</summary>
        public float EdgeAlpha { set { _view.SetEdgeAlpha(value); EdgesChanged(); } }

        /// <summary>
        /// <c>edgeAngle</c>: how far the side cards turn, in degrees — a number or a comma list per neighbour.
        /// Positive brings a card's outer edge toward the viewer.
        /// </summary>
        [UIAttr, Preserve]
        public string EdgeAngle
        {
            set { _view.SetEdgeAngle(Curve("edgeAngle", value, EdgeChannel.Angle)); EdgesChanged(); }
        }

        /// <summary><c>edgeDim</c>: the side cards' brightness (0–1) — a number or a comma list per neighbour.</summary>
        [UIAttr, Preserve]
        public string EdgeDim
        {
            set { _view.SetEdgeDim(Curve("edgeDim", value, EdgeChannel.Dim)); EdgesChanged(); }
        }

        /// <summary><c>edgePerspective</c>: the eye distance in card widths (default 4); smaller = stronger perspective.</summary>
        [UIAttr, Preserve]
        public float EdgePerspective
        {
            set
            {
                if (!(value > EdgeCurveSyntax.MinPerspective))
                    UILog.Warn(this, $"<Carousel edgePerspective='{value.ToString(System.Globalization.CultureInfo.InvariantCulture)}'>: " +
                                     "must be above 0.5 card widths — at or below that the near edge of a turned card " +
                                     "reaches the eye; using 0.55.");
                _view.SetPerspective(value);
                EdgesChanged();
            }
        }

        /// <summary>
        /// <c>gap</c>: the visible gap between neighbouring cards' (projected) outlines. Declared, it lays the cards
        /// out by their projected widths and <c>spacing</c> no longer applies; negative overlaps them.
        /// </summary>
        [UIAttr, Preserve]
        public float Gap
        {
            set
            {
                if (float.IsNaN(value) || float.IsInfinity(value))
                {
                    UILog.Warn(this, "<Carousel gap>: must be a finite number; ignored.");
                    return;
                }
                _view.SetGap(value);
                EdgesChanged();
            }
        }

        private bool _inApplyPass;

        private void EdgesChanged()
        {
            if (!_inApplyPass) _view.Refresh();
        }

        private float[] Curve(string attr, string value, EdgeChannel channel)
        {
            if (!EdgeCurveSyntax.TryParse(attr, value, channel, out var values, out var error))
                UILog.Warn(this, "<Carousel>: " + error + ".");
            return values;
        }

        // 视口左右边缘的羽化淡出宽度(softness.x,设计单位)：卡片靠近屏幕边缘的像素渐隐。
        [UIAttr, Preserve]
        public int Softness { set => _view.SetSoftness(value); }

        [UIAttr, Preserve] public string Dots { set => _dotsAnchor = value; }
        [UIAttr, Preserve]
        public string DotSize
        {
            set
            {
                var parts = (value ?? "").Split('x');
                if (parts.Length == 2
                    && float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w)
                    && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h))
                    _dotSize = new Vector2(w, h);
                else
                {
                    _dotSize = new Vector2(8f, 8f);
                    if (!string.IsNullOrEmpty(value))
                        UILog.Warn(this, $"<Carousel dotSize='{value}'> not 'WxH'; using 8x8.");
                }
            }
        }
        [UIAttr, Preserve] public float DotSpacing { set => _dotSpacing = value; }
        [UIAttr, Preserve] public string DotMargin { set => _dotMargin = value; }
        [UIAttr(IsSprite = true), Preserve] public string DotSprite { set => _dotSprite = value; }
        [UIAttr(IsSprite = true), Preserve] public string DotSelectedSprite { set => _dotSelectedSprite = value; }
        [UIAttr(IsColor = true), Preserve] public string DotColor { set => _dotColor = value; }
        [UIAttr(IsColor = true), Preserve] public string DotSelectedColor { set => _dotSelectedColor = value; }
        [UIAttr(IsColor = true), Preserve] public string DotHoverColor { set => _dotHoverColor = value; }
        [UIAttr(IsColor = true), Preserve] public string DotPressedColor { set => _dotPressedColor = value; }
        [UIAttr, Preserve] public string DotTint { set => _dotTint = value; }
        // Slice the single dotSprite into 3 horizontal segments (left cap / tileable middle / right cap)
        // spread across the dots, so the row reads as one connected bar like  <= == == == =>  .
        [UIAttr, Preserve] public bool DotTriSlice { set => _dotTriSlice = value; }

        [UIAttr, Preserve] public float Interval { set => _view.SetInterval(value); }
        public bool Playing { get => _view.Playing; set => _view.Playing = value; }

        internal override void OnBeforeApply()
        {
            base.OnBeforeApply();
            _inApplyPass = true;
            _view.ResetEdges();
        }

        internal override void OnAfterApply()
        {
            _inApplyPass = false;
            base.OnAfterApply();
            _view.SetStaticCards(Children);
            _view.ConfigureDots(
                _dotsAnchor, _dotSize, _dotSpacing, _dotMargin,
                string.IsNullOrEmpty(_dotSprite) ? null : UI.ResolveSprite(_dotSprite),
                string.IsNullOrEmpty(_dotSelectedSprite) ? null : UI.ResolveSprite(_dotSelectedSprite),
                _dotTint,
                string.IsNullOrWhiteSpace(_dotColor) ? Color.white : UI.Theme.Resolve(_dotColor),
                _dotHoverColor, _dotPressedColor,
                string.IsNullOrWhiteSpace(_dotSelectedColor) ? (Color?)null : UI.Theme.Resolve(_dotSelectedColor),
                _dotTriSlice);
            _view.RebuildIndicator();
            _view.RelayoutNow();
        }

        // A ReSolve re-applies the cards after this carousel placed them (Control.OnScreenReSolved): place them again.
        internal override void OnScreenReSolved() => _view.RelayoutNow();

        public int Count => _view.CardCount;

        /// <summary>
        /// The card at <paramref name="index"/> in card order — the order the cards were declared or bound, which
        /// overlapping cards' paint order does not change; null when out of range.
        /// </summary>
        public IControl CardAt(int index) => _view.CardAt(index);

        [UIAttr, Preserve]
        public int Current
        {
            get => _view.CurrentIndex;
            set => _view.GoTo(value, animated: false);
        }

        internal override string PeekRuntimeState()
            => _view.CurrentIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// Where a press that turns this carousel's pages reports a user activation (its dots, a slide box's cards): inside
        /// it, a page committed is a user's flip (spec 2026-11-23-ui-sfx-cues §7.8).
        /// </summary>
        internal Internal.ISfxActivationSink SfxGestureSink => _view;

        /// <summary>A user gesture on this carousel is in progress — a real click, not a coded one.</summary>
        internal bool InSfxGesture => _view != null && _view.InUserGesture;

        public void GoTo(int index, bool animated = true) => _view.GoTo(index, animated);
        public void Next(bool animated = true) => _view.Next(animated);
        public void Previous(bool animated = true) => _view.Previous(animated);
        public Observable<int> OnCurrentChanged => _currentChanged;

        public IDisposable BindItems<T>(
            Observable<IReadOnlyList<T>> source,
            Action<IControl, T> bind,
            Func<T, object> key = null)
            => BindItems<T, IControl>(source, bind, key);

        public IDisposable BindItems<T, TSlot>(
            Observable<IReadOnlyList<T>> source,
            Action<TSlot, T> bind,
            Func<T, object> key = null) where TSlot : class, IControl
        {
            _itemsSub?.Dispose();
            IReadOnlyList<T> prev = null;
            _itemsSub = source.Subscribe(items =>
            {
                items ??= System.Array.Empty<T>();
                int? desired = ComputeDesiredIndex(prev, items, key);
                Rebuild(items, bind, desired);
                prev = items;
            });
            return _itemsSub;
        }

        // 重建前：按 key（无 key 则按默认相等/引用）在新列表找回"上一帧的居中项"。命中 → 其新 index；
        // 不命中（被删 / 引用对不上 / key 返回 null）→ null，由 OnItemsRebuilt 走就近夹位。
        private int? ComputeDesiredIndex<T>(IReadOnlyList<T> prev, IReadOnlyList<T> next, Func<T, object> key)
        {
            if (prev == null) return null;
            int cur = _view.CurrentIndex;
            if (cur < 0 || cur >= prev.Count) return null;
            var centered = prev[cur];
            if (key != null)
            {
                var ck = key(centered);
                if (ck == null) return null;                          // null key → 不做身份保持（避免 null==null 误命中）
                for (int i = 0; i < next.Count; i++)
                    if (Equals(ck, key(next[i]))) return i;
            }
            else
            {
                for (int i = 0; i < next.Count; i++)
                    if (EqualityComparer<T>.Default.Equals(centered, next[i])) return i;
            }
            return null;
        }

        private void Rebuild<T, TSlot>(IReadOnlyList<T> items, Action<TSlot, T> bind, int? desiredIndex)
            where TSlot : class, IControl
        {
            if (_factory == null) _factory = ResolveFactory(_itemTemplate);
            _view.ClearCards();
            for (int i = 0; i < items.Count; i++)
            {
                var node = _factory(_strip);
                if (node is TSlot typed) bind(typed, items[i]);
                else throw new InvalidCastException(
                    $"itemTemplate='{_itemTemplate}' instantiated {node.GetType().Name}, " +
                    $"but BindItems expected {typeof(TSlot).Name}");
                _view.AddCard(node);
            }
            _view.OnItemsRebuilt(desiredIndex);
        }

        private Func<RectTransform, IControl> ResolveFactory(string tag)
        {
            // Same resolver as ScrollList / TabBar / Screen.Instantiate; only the not-found error is ours.
            var owner = UI.OwnerScreenOf(this);
            if (TemplateFactoryResolver.TryResolve(owner, tag, $"itemTemplate='{tag}'", out var factory))
                return factory;
            throw new ParseException(
                $"<Carousel itemTemplate='{tag}'>: tag is neither a registered Control nor a Template");
        }

        public override void Dispose()
        {
            _itemsSub?.Dispose();
            // Dynamically-bound cards aren't in Screen._nodeMap, so dispose them explicitly
            // (matches ScrollList.Dispose -> ClearSlots); static cards double-dispose safely.
            _view.ClearCards();
            _currentChanged.Dispose();
            base.Dispose();
        }
    }
}
