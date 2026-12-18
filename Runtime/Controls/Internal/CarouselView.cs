using System;
using System.Collections.Generic;
using LitMotion;
using PromptUGUI.Application;
using PromptUGUI.IR;
using PromptUGUI.Layout;
using PromptUGUI.Parser;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityImage = UnityEngine.UI.Image;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// 轮播运行机制：连续 _scroll 翻页模型 + LitMotion 吸附 + Update 自动播放 +
    /// IDragHandler 拖动 + OnRectTransformDimensionsChange resize 重排 + 指示点驱动。
    /// 挂在 Carousel root 上（拖动事件从卡片冒泡到这里，同 ScrollRect）。
    /// 真实运行状态（_current / _scroll / 计时器）都在这里，跨 Screen.ReSolve 存活。
    /// </summary>
    internal sealed class CarouselView : UIBehaviour,
        IInitializePotentialDragHandler, IBeginDragHandler, IDragHandler, IEndDragHandler, ISfxActivationSink
    {
        private RectTransform _root;
        private RectTransform _viewport;
        private RectTransform _strip;
        private RectTransform _indicator;
        private RectMask2D _mask;   // 视口裁剪遮罩(Carousel.OnAttached 建)；softness.x = 水平边缘羽化

        private readonly List<IControl> _cards = new();
        private readonly List<UnityImage> _dotImages = new();
        private readonly List<StateTintReactor> _dotReactors = new();

        // 翻页状态
        private float _scroll;       // 连续页位置；静止时 == _current
        private int _current;        // 已提交页（PeekRuntimeState 读它）
        private int _lastDotCurrent = -2;
        private float _pageWidth = 1f;
        private float _pageHeight = 1f;

        // peek 布局（CAR-D25/D27）
        private bool _fill = true;          // 默认 v1 全幅
        private float _spacing = 0f;        // fill=false 时相邻卡间距；负 = 重叠（步距下限 0.1 卡宽，TILT-D9）
        // 边卡曲线（spec 2026-12-13-carousel-tilt §5）：空 = 恒等。单值 = 经典 edgeScale / edgeAlpha（CAR-D32：
        // 焦点卡恒等、邻卡到此值、更远保持）；列表 = 第 1、2…张邻卡的值，更远沿最后一段外推。
        private float[] _edgeScale = Array.Empty<float>();
        private float[] _edgeAlpha = Array.Empty<float>();   // 透明度走懒加的 CanvasGroup
        private float[] _edgeAngle = Array.Empty<float>();   // 度；正 = 外侧边靠近观众
        private float[] _edgeDim = Array.Empty<float>();     // 亮度（rgb 乘数）
        private float _perspective = EdgeCurveSyntax.DefaultPerspective;   // 视距，卡宽的倍数
        private float _gap;                 // 相邻卡投影轮廓之间的空隙；_hasGap 时按投影宽度累加排位，覆盖 spacing
        private bool _hasGap;
        private readonly List<float> _gapPrefix = new();   // gap 排位表：X(k)，懒建
        private bool _gapPrefixValid;
        private float _pxPerUnit = 1f;      // Strip 处每单位多少设备像素（细分格数用）
        private int _gridCols = 1;
        private int _gridRows = 1;
        private bool _gridValid;
        private readonly List<CardTiltState> _tiltStates = new();   // 每卡本帧的转角 / 视距 / 亮度 / 格数
        private readonly List<float> _distances = new();             // 每卡本帧的 |off|（绘制顺序用）
        private readonly List<int> _paintOrder = new();
        private bool _sortedPaint;          // 兄弟次序已按距离改过；不再可能重叠时恢复成卡序号
        private float _cardW = 1f;          // 卡槽宽（fill=true → 视口；false → resolved 卡尺寸）
        private float _cardH = 1f;
        private float _stride = 1f;         // 相邻卡中心距（fill=true → 视口宽；false → _cardW+_spacing）

        // 行为参数
        private float _interval = 5f;
        private bool _loop = true;
        private float _transition = 0.3f;
        private bool _playing = true;

        // 运行标志
        private float _elapsed;
        private bool _dragging;
        private bool _animating;
        private MotionHandle _handle;

        // 拖动翻页状态（像素级跟手：把屏幕指针映射进 viewport 本地坐标，与卡片 anchoredPosition
        // 同一坐标系，CanvasScaler.scaleFactor≠1 时也 1:1 跟手，不变快/变慢——同 ScrollRect 的做法）
        private float _dragStartScroll;
        private Vector2 _dragStartLocal;   // 按下时指针在 viewport 本地坐标
        private float _dragLocalX;         // 距按下点的本地 X 位移（钳进 ±一步距），EndDrag 判翻页用
        private const float SnapThreshold = 0.2f;   // 翻页所需位移占卡步距比例（fill=true 时步距==视口宽）

        // 指示点样式
        private string _dotsAnchor;
        private Vector2 _dotSize = new(8f, 8f);
        private float _dotSpacing = 6f;
        private string _dotMargin;
        private Sprite _dotSprite;
        private Sprite _dotSelectedSprite;
        private string _dotTint;
        private Color _dotBaseColor = Color.white;
        private string _dotHoverColor;
        private string _dotPressedColor;
        private Color? _dotSelectedColor;
        private bool _dotTriSlice;
        private Sprite[] _slices;       // [left, mid, right] sub-sprites of _dotSprite when tri-sliced
        private Sprite _sliceSource;    // the sprite _slices was cut from (rebuild only when this changes)

        private bool _staticCollected;
        private bool _bound;

        public Action<int> OnCurrent { get; set; }

        // ── UI sound cues (spec 2026-11-23-ui-sfx-cues §7.8) ───────────────────────────────────────
        // A page the user turns — a swipe past the snap threshold, a dot, a slide box's card — commits inside this window;
        // autoplay, GoTo / Next / Current= and a rebind commit outside it.
        private int _userGestures;
        private bool _sinkBegun;

        /// <summary>A user gesture is committing a page (or, on a slide box's card, confirming it).</summary>
        internal bool InUserGesture => _userGestures > 0;

        // The dots' and the slide box cards' PuiButtons report here. Refused (a disabled carousel): nothing — no deny in v1.
        void ISfxActivationSink.BeginSfxActivation(bool interactable)
        {
            _sinkBegun = interactable;
            if (interactable) _userGestures++;
        }

        void ISfxActivationSink.EndSfxActivation()
        {
            if (_sinkBegun) _userGestures--;
            _sinkBegun = false;
        }

        public RectTransform StripRect => _strip;
        internal float ScrollForTests => _scroll;   // test seam: observe the live (mid-drag) scroll position
        public int CardCount => _cards.Count;

        /// <summary>A card's content is being dragged (spec 2026-11-16-drag-drop P21): autoplay waits, or the card would slide away under it.</summary>
        internal bool HeldByDrag;

        /// <summary>The index of the card whose transform is <paramref name="host"/>; -1 when it is not one of them.</summary>
        internal int IndexOfCard(Transform host)
        {
            for (var i = 0; i < _cards.Count; i++)
            {
                var card = _cards[i];
                var rt = card is Control c ? c.LayoutHost : card?.RectTransform;
                if (rt == host) return i;
            }
            return -1;
        }
        public int CurrentIndex => _current;

        /// <summary>The card at <paramref name="index"/> (card order, not paint order); null when out of range.</summary>
        public IControl CardAt(int index) => index >= 0 && index < _cards.Count ? _cards[index] : null;

        internal CardTiltState TiltStateForTests(int index)
            => index >= 0 && index < _tiltStates.Count ? _tiltStates[index] : CardTiltState.Identity;

        /// <summary>Test seam: place the strip at a fractional page, as a drag or a tween would.</summary>
        internal void ScrubForTests(float scroll)
        {
            _scroll = scroll;
            Reposition();
        }

        public bool Playing
        {
            get => _playing;
            set { _playing = value; _elapsed = 0f; }
        }

        public void Init(RectTransform root, RectTransform viewport, RectTransform strip, RectTransform indicator)
        {
            _root = root;
            _viewport = viewport;
            _strip = strip;
            _indicator = indicator;
            _mask = viewport.GetComponent<RectMask2D>();
        }

        // —— 行为参数 setter（Carousel 转发）——
        public void SetInterval(float v) => _interval = v;
        public void SetLoop(bool v) => _loop = v;
        public void SetTransition(float v) => _transition = Mathf.Max(0f, v);
        public void SetFill(bool v) => _fill = v;
        public void SetSpacing(float v) { _spacing = v; InvalidateTilt(); }
        // 单值 = C# 便捷写法；求值时按通道夹取（缩放挡负值 —— 负 localScale 翻转几何；允许 >1）。
        public void SetEdgeScale(float v) => SetEdgeScale(new[] { v });
        public void SetEdgeAlpha(float v) => SetEdgeAlpha(new[] { v });
        public void SetEdgeScale(float[] curve) { _edgeScale = curve ?? Array.Empty<float>(); InvalidateTilt(); }
        public void SetEdgeAlpha(float[] curve) => _edgeAlpha = curve ?? Array.Empty<float>();
        public void SetEdgeAngle(float[] curve) { _edgeAngle = curve ?? Array.Empty<float>(); InvalidateTilt(); }
        public void SetEdgeDim(float[] curve) => _edgeDim = curve ?? Array.Empty<float>();
        public void SetPerspective(float p) { _perspective = EdgeCurveSyntax.ClampPerspective(p); InvalidateTilt(); }
        public void SetGap(float gap) { _gap = gap; _hasGap = true; InvalidateTilt(); }

        /// <summary>
        /// Start of an attribute pass: every edge curve, the eye distance and the gap back to their defaults, so
        /// a value only a variant declared goes away with the variant (compute, don't latch; TILT-D20).
        /// </summary>
        public void ResetEdges()
        {
            _edgeScale = Array.Empty<float>();
            _edgeAlpha = Array.Empty<float>();
            _edgeAngle = Array.Empty<float>();
            _edgeDim = Array.Empty<float>();
            _perspective = EdgeCurveSyntax.DefaultPerspective;
            _hasGap = false;
            _gap = 0f;
            InvalidateTilt();
        }

        /// <summary>A setting changed outside an attribute pass (from C#): re-place the cards where they are.</summary>
        public void Refresh()
        {
            if (!_fill) _stride = PeekStride();
            Reposition();
        }

        private void InvalidateTilt()
        {
            _gapPrefixValid = false;
            _gridValid = false;
        }
        // 视口 RectMask2D 的水平边缘羽化：靠近视口左右边缘的卡片像素渐隐——
        // 空间淡出(融进背景)，区别于 edgeAlpha 的整卡变暗。上下两边保持 0(只左右淡，不切顶底)。
        // Unity 7 的 uGUI 把按轴的 softness(Vector2Int)换成了按边的 edgeSoftness(x 左 y 下 z 右 w 上)，
        // 旧属性标为过时；更早的版本只有 softness。
        public void SetSoftness(int v)
        {
            if (_mask == null) return;
            v = Mathf.Max(0, v);
#if UNITY_7000_0_OR_NEWER
            var edges = _mask.edgeSoftness;
            edges.x = v;
            edges.z = v;
            _mask.edgeSoftness = edges;
#else
            _mask.softness = new Vector2Int(v, _mask.softness.y);
#endif
        }

        // —— 卡片管理 ——
        // 首次 OnAfterApply 把已建好的静态子卡（在 Strip 下）收进 _cards；只跑一次，
        // 且 BindItems 调过之后（_bound）不再收（避免 ReSolve 时把已 Dispose 的旧引用收回）。
        public void SetStaticCards(IReadOnlyList<IControl> children)
        {
            if (_staticCollected || _bound) return;
            _staticCollected = true;
            foreach (var c in children) _cards.Add(c);
        }
        public void AddCard(IControl card) { _cards.Add(card); }

        public void ClearCards()
        {
            _bound = true;   // 标记已动态绑定：之后 ReSolve 的 SetStaticCards 不再收旧引用
            foreach (var c in _cards) c.Dispose();
            _cards.Clear();
        }

        // BindItems 重建完：定位当前页（给定 desiredIndex 用它、否则保旧页夹位），重建指示点，重排，重启自动播放计时。
        public void OnItemsRebuilt(int? desiredIndex = null)
        {
            int prev = _current;
            if (_cards.Count == 0) { _current = -1; _scroll = 0f; }
            else if (desiredIndex.HasValue)
                _current = Mathf.Clamp(desiredIndex.Value, 0, _cards.Count - 1);
            else
                _current = Mathf.Clamp(_current < 0 ? 0 : _current, 0, _cards.Count - 1);
            RebuildIndicator();
            RelayoutNow();
            StartAutoplayIfNeeded();
            // 仅当提交页真正变化时 fire（空→-1 / 夹位 / 身份跟随），与 GoTo 的 change-guarded 一致 → 一次 emit ≤ 一次。
            if (_current != prev) OnCurrent?.Invoke(_current);
        }

        // —— 指示点 ——
        public void ConfigureDots(string anchor, Vector2 size, float spacing, string margin,
                                  Sprite sprite, Sprite selectedSprite, string tint,
                                  Color baseColor, string hover, string pressed, Color? selected,
                                  bool triSlice)
        {
            _dotsAnchor = anchor;
            _dotSize = size;
            _dotSpacing = spacing;
            _dotMargin = margin;
            _dotSprite = sprite;
            _dotSelectedSprite = selectedSprite;
            _dotTint = tint;
            _dotBaseColor = baseColor;
            _dotHoverColor = hover;
            _dotPressedColor = pressed;
            _dotSelectedColor = selected;
            _dotTriSlice = triSlice;
            RebuildSlices();
            if (triSlice && selectedSprite != null)
                UILog.Warn(this, "<Carousel>: dotSelectedSprite is ignored when dotTriSlice is on " +
                    "(tri-slice selection is colour-only via dotSelectedColor).");
        }

        // Cut dotSprite into 3 equal horizontal sub-sprites [left cap | tileable middle | right cap].
        // Built once and reused; only re-cut when triSlice toggles or the source sprite changes, so a
        // ReSolve doesn't churn Sprite objects. Sub-sprites are owned here and destroyed on teardown.
        private void RebuildSlices()
        {
            if (!_dotTriSlice || _dotSprite == null || _dotSprite != _sliceSource) DestroySlices();
            if (!_dotTriSlice || _dotSprite == null || _slices != null) return;

            _slices = new Sprite[3];
            var tr = _dotSprite.textureRect;
            var b = _dotSprite.border;          // (left, bottom, right, top) px — the source 9-slice border
            float third = tr.width / 3f;
            var pivot = new Vector2(0.5f, 0.5f);
            for (int s = 0; s < 3; s++)
            {
                var rect = new Rect(tr.x + third * s, tr.y, third, tr.height);
                // Carry the source 9-slice border so segments don't stretch: the left cap keeps the
                // left border, the right cap keeps the right border, internal cut edges get 0 (the
                // tileable part stretches), and top/bottom carry to every segment.
                // Note: these are fresh Sprite.Create instances with new EntityIds, so they do NOT
                // inherit the source sprite's tiled hint — tri-slice segments render Sliced (middle
                // stretches) by design; the whole-sprite dot path (else branch) honors the tiled hint.
                float left = s == 0 ? Mathf.Min(b.x, third) : 0f;
                float right = s == 2 ? Mathf.Min(b.z, third) : 0f;
                var border = new Vector4(left, b.y, right, b.w);
                _slices[s] = Sprite.Create(_dotSprite.texture, rect, pivot,
                    _dotSprite.pixelsPerUnit, 0, SpriteMeshType.FullRect, border);
                _slices[s].name = _dotSprite.name + "_tri" + s;
            }
            _sliceSource = _dotSprite;
        }

        private void DestroySlices()
        {
            if (_slices != null)
                foreach (var s in _slices)
                    if (s != null) { if (UnityEngine.Application.isPlaying) Destroy(s); else DestroyImmediate(s); }
            _slices = null;
            _sliceSource = null;
        }

        // Which slice a dot shows: first = left cap (0), last = right cap (2), the rest = middle (1).
        private static int SegmentIndex(int dotIndex, int dotCount)
            => dotIndex == 0 ? 0 : (dotIndex == dotCount - 1 ? 2 : 1);

        // 按卡数建/拆指示点。dots= 空 或 卡数<=1 → 隐藏整排。每个 dot = Image + PuiButton
        // (点击跳转 + 提供 hover/pressed 的 IStateSource) + StateTintReactor (状态着色)。
        public void RebuildIndicator()
        {
            // 清旧
            for (int i = _indicator.childCount - 1; i >= 0; i--)
            {
                var go = _indicator.GetChild(i).gameObject;
                if (UnityEngine.Application.isPlaying) Destroy(go); else DestroyImmediate(go);
            }
            _dotImages.Clear();
            _dotReactors.Clear();
            _lastDotCurrent = -2;

            bool show = !string.IsNullOrEmpty(_dotsAnchor) && _dotsAnchor != "none" && _cards.Count > 1;
            _indicator.gameObject.SetActive(show);
            if (!show) return;

            // 整排锚点 / 尺寸 / 边距。非法锚点回退 bottom-center（与 lint PUI-CAROUSEL-DOTS-ANCHOR 的承诺一致）。
            AnchorPreset preset;
            try { preset = AnchorPreset.Parse(_dotsAnchor); }
            catch { preset = AnchorPreset.Parse("bottom-center"); }
            AnchorResolver.Resolve(preset, out var aMin, out var aMax, out var pivot);
            _indicator.anchorMin = aMin; _indicator.anchorMax = aMax; _indicator.pivot = pivot;
            float rowW = _cards.Count * _dotSize.x + (_cards.Count - 1) * _dotSpacing;
            _indicator.sizeDelta = new Vector2(rowW, _dotSize.y);
            _indicator.anchoredPosition = MarginOffset(_dotMargin, pivot);

            var layout = _indicator.gameObject.GetComponent<HorizontalLayoutGroup>()
                         ?? _indicator.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = _dotSpacing;
            layout.childAlignment = TextAnchor.MiddleCenter;
            layout.childControlWidth = false;
            layout.childControlHeight = false;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;

            var abs = StateColorSet.ResolveAbsolutes(_dotHoverColor, _dotPressedColor, null, null);
            var emptyChildren = System.Array.Empty<IControl>();
            for (int i = 0; i < _cards.Count; i++)
            {
                int captured = i;
                var dotRt = ProceduralBuilders.AddChild(_indicator, "Dot");
                dotRt.sizeDelta = _dotSize;
                var le = dotRt.gameObject.AddComponent<LayoutElement>();
                le.preferredWidth = _dotSize.x; le.preferredHeight = _dotSize.y;

                var img = dotRt.gameObject.AddComponent<UnityImage>();
                img.color = _dotBaseColor;
                img.raycastTarget = true;
                // Tri-slice: this dot shows its left/middle/right segment; else the whole sprite.
                var shown = (_dotTriSlice && _slices != null) ? _slices[SegmentIndex(i, _cards.Count)] : _dotSprite;
                if (shown != null)
                {
                    img.sprite = shown;
                    img.type = ProceduralBuilders.DeriveType(shown);
                }
                ImageTint.Apply(img, _dotTint);

                var btn = dotRt.gameObject.AddComponent<PuiButton>();
                btn.targetGraphic = img;
                btn.SfxSink = this;   // a dot is a page turn, never a Btn click
                btn.onClick.AddListener(() => GoTo(captured, animated: true));

                // Dots are solid-only per spec §5; wrap the already-solid selected base as a
                // ColorSpec just to satisfy the shared installer's ColorSpec? signature.
                ColorSpec? dotSelBase = _dotSelectedColor.HasValue
                    ? ColorSpec.Solid(_dotSelectedColor.Value)
                    : (ColorSpec?)null;
                var reactor = StateTintInstaller.Install(dotRt.gameObject, btn, emptyChildren,
                    abs, default, dotSelBase, selected: captured == _current);

                _dotImages.Add(img);
                _dotReactors.Add(reactor);
            }
            RefreshDotSelection();
        }

        // 把 dots= 的 margin（T,R,B,L，支持 '_'）转成相对锚点的偏移。只取与 pivot 同侧的两个分量。
        private static Vector2 MarginOffset(string margin, Vector2 pivot)
        {
            if (string.IsNullOrEmpty(margin)) return Vector2.zero;
            var p = margin.Split(',');
            float T = ParseSlot(p, 0), R = ParseSlot(p, 1), B = ParseSlot(p, 2), L = ParseSlot(p, 3);
            // pivot.y: 0=底(用 B 上推), 1=顶(用 T 下推); pivot.x: 0=左(用 L 右推), 1=右(用 R 左推)
            float x = pivot.x <= 0f ? L : (pivot.x >= 1f ? -R : 0f);
            float y = pivot.y <= 0f ? B : (pivot.y >= 1f ? -T : 0f);
            return new Vector2(x, y);
        }

        private static float ParseSlot(string[] parts, int i)
        {
            if (i >= parts.Length) return 0f;
            var s = parts[i].Trim();
            if (s == "_" || s.Length == 0) return 0f;
            return float.TryParse(s, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0f;
        }

        // 当前页变化时刷新各 dot 的选中态：reactor 选中基色 + 可选 overrideSprite 换图。
        private void RefreshDotSelection()
        {
            if (_dotImages.Count == 0 || _current == _lastDotCurrent) return;
            _lastDotCurrent = _current;
            for (int i = 0; i < _dotImages.Count; i++)
            {
                _dotReactors[i]?.SetSelected(i == _current);
                if (_dotImages[i] != null)
                    // selectedSprite swap is suppressed under tri-slice (it would replace the dot's
                    // 1/3 slice with a full-width sprite and break the connected bar) — selection is colour-only.
                    _dotImages[i].overrideSprite =
                        (!_dotTriSlice && i == _current && _dotSelectedSprite != null) ? _dotSelectedSprite : null;
            }
        }

        // —— 翻页 ——
        // 翻到 index：loop 取最短环向，非 loop 钳位。animated=true 用 LitMotion 把 _scroll
        // 平滑滑到目标整数；false 立即定位。仅当提交页真正变化时 fire OnCurrent。
        public void GoTo(int index, bool animated)
        {
            int n = _cards.Count;
            if (n == 0) { _current = Mathf.Max(0, index); _scroll = _current; return; }

            int target = _loop ? ((index % n) + n) % n : Mathf.Clamp(index, 0, n - 1);
            bool changed = target != _current;
            _elapsed = 0f;

            if (_handle.IsActive()) _handle.TryCancel();

            if (!animated || _transition <= 0f || !UnityEngine.Application.isPlaying)
            {
                // Clear any flag leaked from the tween just cancelled above (TryCancel
                // suppresses OnComplete, which is where _animating would otherwise reset).
                _animating = false;
                _current = target;
                _scroll = target;
                Reposition();
            }
            else
            {
                // 选最短环向目标 scroll（可能为负或 >n，补间结束再归一化）。
                float delta = target - _scroll;
                if (_loop)
                {
                    delta = Mathf.Repeat(delta + n * 0.5f, n) - n * 0.5f;
                }
                float targetScroll = _scroll + delta;
                _current = target;
                _animating = true;
                _handle = LMotion.Create(_scroll, targetScroll, _transition)
                    .WithEase(Ease.OutCubic)
                    .WithOnComplete(() => { _scroll = target; _animating = false; Reposition(); })
                    .Bind(this, static (v, self) => { self._scroll = v; self.Reposition(); });
            }

            if (changed) OnCurrent?.Invoke(_current);
        }

        public void Next(bool animated) => GoTo(_current + 1, animated);
        public void Previous(bool animated) => GoTo(_current - 1, animated);
        // 按连续位置 _scroll 把每张卡放到正确 x。无限循环用 Mathf.Repeat 把偏移
        // 折进 [-N/2, N/2)，越界的卡瞬移到另一侧（N>=3 时通常在屏外；斜卡布局下交界处淡出，TILT-D12）。
        private void Reposition()
        {
            int n = _cards.Count;
            if (n == 0) return;
            bool peek = !_fill;
            bool tiltLayout = peek && UsesTiltLayout();
            if (peek) EnsureTiltCaches(n);
            while (_tiltStates.Count < n) _tiltStates.Add(CardTiltState.Identity);
            if (_tiltStates.Count > n) _tiltStates.RemoveRange(n, _tiltStates.Count - n);
            while (_distances.Count < n) _distances.Add(0f);
            for (int i = 0; i < n; i++)
            {
                _tiltStates[i] = CardTiltState.Identity;
                _distances[i] = 0f;
                var card = _cards[i] as Control;
                if (card?.GameObject == null) continue;
                float off = i - _scroll;
                if (_loop) off = Mathf.Repeat(off + n * 0.5f, n) - n * 0.5f;
                var rt = card.RectTransform;
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.sizeDelta = new Vector2(_cardW, _cardH);
                // CAR-D32 / TILT-D3：按 |off| 求值（单值曲线 = Clamp01 线性插值，与 v1 逐字一样）。
                float t = Mathf.Abs(off);
                float side = off < 0f ? -1f : 1f;
                _distances[i] = t;
                float x = peek && _hasGap ? side * CarouselTiltMath.GapPosition(t, _gapPrefix) : off * _stride;
                rt.anchoredPosition = new Vector2(x, 0f);
                // 总是写 localScale/alpha（每帧自复位）；值按 _fill 门控：fill=true → 强制 1
                // （edge* 仅 fill=false 生效，CAR-D27/D29），既保 v1 逐字等价、又复位上一轮 peek 残留。
                float s = peek ? EdgeCurveSyntax.Evaluate(_edgeScale, EdgeChannel.Scale, t) : 1f;
                rt.localScale = new Vector3(s, s, 1f);
                float a = peek ? EdgeCurveSyntax.Evaluate(_edgeAlpha, EdgeChannel.Alpha, t) : 1f;
                if (tiltLayout && _loop) a *= CarouselTiltMath.WrapFade(t, n);
                ApplyAlpha(card, a);
                if (peek)
                {
                    var state = CardTiltState.Identity;
                    state.Angle = side * EdgeCurveSyntax.Evaluate(_edgeAngle, EdgeChannel.Angle, t);
                    state.Dim = EdgeCurveSyntax.Evaluate(_edgeDim, EdgeChannel.Dim, t);
                    state.Distance = _perspective * _cardW;
                    state.Cols = _gridCols;
                    state.Rows = _gridRows;
                    _tiltStates[i] = state;
                }
                // §7.1: the card's graphics follow — added the first time the card is not flat, flat again otherwise.
                CardTilt.Apply(card.GameObject, _tiltStates[i]);
            }
            UpdatePaintOrder(peek, n);
            RefreshDotSelection();
        }

        // TILT-D12 / D10: the features that came with tilted cards. A looping carousel using any of them fades the
        // card that jumps sides; a classic peek carousel keeps v1's behaviour to the letter.
        private bool UsesTiltLayout()
            => _hasGap || AnyNot(_edgeAngle, 0f) || AnyNot(_edgeDim, 1f)
               || _edgeAngle.Length > 1 || _edgeDim.Length > 1 || _edgeScale.Length > 1 || _edgeAlpha.Length > 1;

        private static bool AnyNot(float[] curve, float identity)
        {
            foreach (var v in curve)
                if (Mathf.Abs(v - identity) > 1e-5f) return true;
            return false;
        }

        private static bool AnyAbove(float[] curve, float limit)
        {
            foreach (var v in curve)
                if (v > limit) return true;
            return false;
        }

        // The neighbour step without gap: card width + spacing, never below a tenth of a card (TILT-D9).
        private float PeekStride() => Mathf.Max(_cardW + _spacing, 0.1f * _cardW);

        // The gap layout's table and the subdivision grid — rebuilt only when a setting, the card size or the
        // canvas scale changed (InvalidateTilt), never per frame.
        private void EnsureTiltCaches(int n)
        {
            if (_hasGap && (!_gapPrefixValid || _gapPrefix.Count < n + 1))
            {
                CarouselTiltMath.BuildGapPrefix(_edgeAngle, _edgeScale, _cardW * 0.5f, _perspective * _cardW, _gap,
                                                Mathf.Max(1, n), _gapPrefix);
                _gapPrefixValid = true;
            }
            if (_gridValid) return;
            _gridValid = true;
            // The steepest turn a card that can be on screen reaches (§7.2): the curve is a polyline, so its whole
            // steps and the far end are enough; cards more than three steps out are too small to matter.
            var tMax = Mathf.Min(_loop ? n * 0.5f : n - 1f, 3f);
            var theta = 0f;
            for (var t = 1f; t < tMax + 1f; t += 1f)
                theta = Mathf.Max(theta, Mathf.Abs(EdgeCurveSyntax.Evaluate(_edgeAngle, EdgeChannel.Angle, Mathf.Min(t, tMax))));
            var maxScale = 1f;
            foreach (var v in _edgeScale) maxScale = Mathf.Max(maxScale, v);
            CarouselTiltMath.GridSize(_cardW, _cardH, _pxPerUnit * maxScale, theta, _perspective * _cardW,
                                      out _gridCols, out _gridRows);
        }

        // TILT-D10: only when cards may overlap does the paint order follow the distance from the focus (nearest
        // last, so it paints on top); otherwise the siblings keep the card order, and a carousel that can no longer
        // overlap gets it back. Siblings move only when the order actually changes.
        private void UpdatePaintOrder(bool peek, int n)
        {
            bool sort = peek && (UsesTiltLayout() || (_hasGap ? _gap < 0f : _spacing < 0f) || AnyAbove(_edgeScale, 1f));
            if (!sort && !_sortedPaint) return;
            _sortedPaint = sort;

            _paintOrder.Clear();
            for (var i = 0; i < n; i++)
            {
                if (!(_cards[i] is Control c) || c.GameObject == null) continue;
                // Insertion sort (n is small, no allocation): farther first; equal distance in card order.
                var at = _paintOrder.Count;
                if (sort)
                    while (at > 0 && _distances[_paintOrder[at - 1]] < _distances[i] - 1e-5f) at--;
                _paintOrder.Insert(at, i);
            }

            var inOrder = true;
            for (var k = 1; k < _paintOrder.Count && inOrder; k++)
                inOrder = Host(_paintOrder[k]).GetSiblingIndex() > Host(_paintOrder[k - 1]).GetSiblingIndex();
            if (inOrder) return;
            foreach (var i in _paintOrder) Host(i).SetAsLastSibling();
        }

        private Transform Host(int index) => ((Control)_cards[index]).LayoutHost;

        // a<1 才设 alpha；a==1 时复位回不透明（focus / peek→fill 切换 / fill 模式）。
        // 卡片只有被禁用过才带 CanvasGroup（Control.Interactable 只在写 false 时挂），所以淡出的邻卡通常在这里
        // 第一次挂上；之后禁用这张卡也共用这一个。只写 alpha，不碰 interactable/blocksRaycasts。
        private static void ApplyAlpha(Control card, float a)
        {
            var go = card.GameObject;
            var cg = go.GetComponent<CanvasGroup>();
            if (a < 1f)
            {
                if (cg == null) cg = go.AddComponent<CanvasGroup>();
                cg.alpha = a;
            }
            else if (cg != null)
            {
                cg.alpha = 1f;
            }
        }

        // peek 假定卡等尺寸：取第 0 张卡的 resolved 尺寸作槽位（在 Reposition 之前调，
        // 此时卡的 size= 已由 apply 落到 sizeDelta）。落空（裸 Frame）兜视口，永不为 0。
        // 注：读 rect —— 仅对 point-anchored 卡 == 作者声明尺寸；stretch-anchored 卡会量到
        // Strip 尺寸而非卡自身尺寸（spec 假定卡等尺寸、不写 anchor，可接受）。
        private void MeasureCard(out float w, out float h)
        {
            w = _pageWidth; h = _pageHeight;
            if (_cards.Count > 0 && _cards[0] is Control c0 && c0.GameObject != null)
            {
                var rect = c0.RectTransform.rect;
                if (rect.width > 0f) w = rect.width;
                if (rect.height > 0f) h = rect.height;
            }
        }

        // 重算页宽高 + 重排卡片。OnAfterApply（初始 / ReSolve）与 resize 都调它。
        public void RelayoutNow()
        {
            if (_handle.IsActive()) _handle.TryCancel();
            _animating = false;
            // Viewport stretch-fills root with zero offsets (see OnAttached), so root.rect == viewport.rect.
            // If the Viewport is ever inset from root, switch this to the viewport's rect.
            var r = _root.rect;
            _pageWidth = r.width > 0f ? r.width : 1f;
            _pageHeight = r.height > 0f ? r.height : 1f;
            if (_fill) { _cardW = _pageWidth; _cardH = _pageHeight; _stride = _pageWidth; }
            else { MeasureCard(out _cardW, out _cardH); _stride = PeekStride(); }
            _pxPerUnit = PixelsPerStripUnit();
            InvalidateTilt();
            if (_cards.Count > 0)
                _current = _loop ? ((_current % _cards.Count) + _cards.Count) % _cards.Count
                                 : Mathf.Clamp(_current, 0, _cards.Count - 1);
            _scroll = _current;
            Reposition();
        }
        public void StartAutoplayIfNeeded() => _elapsed = 0f;

        // Device pixels per Strip unit: the root canvas's scale factor times the Strip's scale under it.
        private float PixelsPerStripUnit()
        {
            var canvas = _strip != null ? _strip.GetComponentInParent<Canvas>() : null;
            if (canvas == null) return 1f;
            canvas = canvas.rootCanvas;
            var canvasScale = canvas.transform.lossyScale.x;
            if (Mathf.Abs(canvasScale) < 1e-6f) return 1f;
            return Mathf.Max(1e-3f, canvas.scaleFactor * Mathf.Abs(_strip.lossyScale.x / canvasScale));
        }

        // The local distance that turns one page (TILT-D11): the gap layout's first step L(0) — the focus card and
        // its neighbour are exactly that far apart, so the card under the finger follows it — else the stride.
        private float DragStride()
        {
            if (_fill || !_hasGap) return _stride;
            EnsureTiltCaches(_cards.Count);
            return _gapPrefix.Count > 1 ? Mathf.Max(1e-3f, _gapPrefix[1]) : _stride;
        }

        // —— Unity 生命周期 ——
        private void Update()
        {
            if (!_playing || _interval <= 0f || _cards.Count <= 1 || _dragging || _animating || HeldByDrag) return;
            _elapsed += UnityEngine.Time.unscaledDeltaTime;
            if (_elapsed >= _interval)
            {
                _elapsed = 0f;
                GoTo(_current + 1, animated: true);
            }
        }
        // RectTransform 几何变更（窗口 resize / 锚点重算）→ 重算页宽高并以保住的 _current 瞬移重排。
        // UIBehaviour 可靠收到该回调（plain MonoBehaviour 不一定），所以 CarouselView : UIBehaviour。
        protected override void OnRectTransformDimensionsChange()
        {
            base.OnRectTransformDimensionsChange();
            if (_root == null || !isActiveAndEnabled) return;
            // Don't reflow mid-drag: RelayoutNow snaps _scroll to _current, which would jump the strip
            // out from under the finger. Stale page width self-corrects on the next layout / ReSolve.
            if (_dragging) return;
            if (_root.rect.width <= 0f) return;
            RelayoutNow();
        }

        // EditMode 测试 seam：Unity 的 OnRectTransformDimensionsChange 在脱离 Canvas 的
        // 孤立 GameObject 上不会自动触发，与 RectDimensionsRelay.InvokeRectChangedForTests 同构。
        internal void InvokeRectChangedForTests() => OnRectTransformDimensionsChange();

        void IInitializePotentialDragHandler.OnInitializePotentialDrag(PointerEventData e)
            => ForwardToParent(e, ExecuteEvents.initializePotentialDrag);

        // Disabled (interactable="false" here or on a panel above): the swipe is not ours — the whole gesture goes to the
        // scroller around it, the way the dots already ignore clicks (spec 2026-11-23-input-correctness §4). Autoplay is not
        // input and keeps turning.
        private bool _forwardOnly;

        void IBeginDragHandler.OnBeginDrag(PointerEventData e)
        {
            _forwardOnly = !Interaction.GroupsAllow(transform);
            if (_forwardOnly)
            {
                ForwardToParent(e, ExecuteEvents.beginDragHandler);
                return;
            }
            // No axis lock: the carousel always acts on the horizontal (X) component of ANY drag, so a
            // gesture that starts vertical and then goes horizontal still scrolls — no dead gestures from
            // a brittle first-frame direction guess. The whole drag is forwarded up too, so an outer
            // (e.g. vertical) ScrollList scrolls its own axis from the same gesture (it ignores our X;
            // we ignore its Y).
            if (_handle.IsActive()) _handle.TryCancel();
            _animating = false;
            _dragging = true;
            _dragStartScroll = _scroll;
            _dragLocalX = 0f;
            // 记录按下点在 viewport 本地坐标（同 ScrollRect）：之后用本地位移翻页，而不是把屏幕
            // 像素 delta 直接当本地单位——后者会随 CanvasScaler.scaleFactor 变快/变慢。
            RectTransformUtility.ScreenPointToLocalPointInRectangle(
                _viewport, e.position, e.pressEventCamera, out _dragStartLocal);
            _elapsed = 0f;
            ForwardToParent(e, ExecuteEvents.beginDragHandler);
        }

        void IDragHandler.OnDrag(PointerEventData e)
        {
            ForwardToParent(e, ExecuteEvents.dragHandler);   // outer ScrollRect scrolls its (orthogonal) axis
            if (_forwardOnly || _cards.Count == 0) return;
            // 把指针映射进 viewport 本地坐标，取与按下点的本地 X 位移：这是"手指实际走过多少本地单位"，
            // 已隐式除掉 CanvasScaler.scaleFactor / 相机 / 旋转 → 被抓住的像素 1:1 跟手，不变快/变慢。
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    _viewport, e.position, e.pressEventCamera, out var local))
                return;
            float dxLocal = local.x - _dragStartLocal.x;     // 只取 X（与滚动轴一致）
            // Clamp the drag to ±1 card stride: you can reveal at most the neighbour, never slide to a far
            // page and then snap back to the adjacent one. dxLocal 是相对按下点的绝对位移（非累加），
            // 反向拖会立即减小 |dxLocal| → 跟手不黏。
            var stride = DragStride();
            _dragLocalX = Mathf.Clamp(dxLocal, -stride, stride);
            _scroll = _dragStartScroll - _dragLocalX / stride;   // 右拖(dx>0)显示上一张 → _scroll 减小
            Reposition();
        }

        void IEndDragHandler.OnEndDrag(PointerEventData e)
        {
            ForwardToParent(e, ExecuteEvents.endDragHandler);
            if (_forwardOnly)
            {
                _forwardOnly = false;
                return;
            }
            _dragging = false;
            int target = _current;
            var stride = DragStride();
            if (_dragLocalX <= -stride * SnapThreshold) target = _current + 1;
            else if (_dragLocalX >= stride * SnapThreshold) target = _current - 1;
            _userGestures++;
            try { GoTo(target, animated: true); }
            finally { _userGestures--; }
        }

        // 整段拖动都转发给父级：carousel 只取 X 分量翻页，外层 ScrollRect/ScrollList 取自己的轴
        // （Unity 把整条拖动序列交给最深的 IBeginDragHandler，不转发会吞掉外层的滚动）。
        private void ForwardToParent<T>(PointerEventData e, ExecuteEvents.EventFunction<T> fn)
            where T : IEventSystemHandler
        {
            var parent = transform.parent;
            if (parent != null) ExecuteEvents.ExecuteHierarchy(parent.gameObject, e, fn);
        }

        protected override void OnDestroy()
        {
            if (_handle.IsActive()) _handle.TryCancel();
            DestroySlices();
            base.OnDestroy();
        }
    }
}
