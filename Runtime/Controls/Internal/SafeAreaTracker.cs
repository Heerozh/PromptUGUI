using System;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace PromptUGUI.Controls.Internal
{
    [DisallowMultipleComponent]
    [NoAutoStaticsCleanup]
    internal sealed class SafeAreaTracker : MonoBehaviour
    {
        // 仅测试注入。生产代码不应触碰这些字段。
        internal static Func<Rect> SafeAreaOverride;
        internal static Func<Vector2> ScreenSizeOverride;
        // v2: design-px 单位的换算系数；不注入则走真 canvas.scaleFactor。
        internal static Func<float> ScaleFactorOverride;

        private RectTransform _rt;
        // _canvas 在 OnEnable 抓一次后只在 null 时重查;假设 SafeArea 实例化后不会跨
        // Canvas reparent。若有人在 active 状态下 SetParent 到另一个 scaleFactor 不同
        // 的 Canvas 树,inset 换算到 design px 会用错值(直到下次 OnDisable→OnEnable)。
        // Modal 走 instantiate/destroy 不触发此路径,正常用法都安全。
        // 查找带上没激活的物体(includeInactive):Screen 在没激活的树上写属性、最后才激活
        // (spec 2026-11-30 screen-open-cost §3.1),SafeArea.OnAfterApply 的第一次 Apply 就跑在
        // 那时;默认的 GetComponentInParent 跳过没激活的物体,会找不到 Canvas、白报一次警告。
        // 那一刻 CanvasScaler 还没跑过,scaleFactor 未必是最终值——激活时 OnEnable 重查重算,
        // 之后 Update 也按 scaleFactor 变了重算。
        private Canvas _canvas;
        private bool _warnedNoCanvas;

        // v2: 由 SafeArea.OnAfterApply (即 ApplyCommon 刚写完纯 design margin 之后) 调用
        // CaptureDesignMargin 抓拍 offsetMin/Max,作为 design margin 的真值来源。
        // Update poll 重新 max-blend 时复用这个抓拍,避免被前一次自己的 blended 输出污染。
        private Vector2 _designOffsetMin;
        private Vector2 _designOffsetMax;
        private bool _hasDesignMargin;

        private Rect _lastSafe;
        private Vector2 _lastScreenSize;
        private float _lastScaleFactor;
        private bool _hasApplied;

        private void OnEnable()
        {
            _rt = transform as RectTransform;
            _canvas = GetComponentInParent<Canvas>(true);
            Apply();
        }

        private void Update()
        {
            // 跟 Unity 官方 SafeArea 示例对齐:每帧 poll,只在 safeArea / 分辨率 / scaleFactor
            // 真的变了时写。不订阅 OnRectTransformDimensionsChange —— 那条路径会跟
            // ApplyCommon / RectTransform setter 内部反向求解形成写入循环（已观测,
            // 见 SafeAreaTests.Tracker_does_not_subscribe_to_rect_transform_dimensions_change）。
            var safe = ResolveSafeArea();
            var screenSize = ResolveScreenSize();
            var sf = ResolveScaleFactor();

            if (!_hasApplied
                || safe != _lastSafe
                || screenSize != _lastScreenSize
                || !Mathf.Approximately(sf, _lastScaleFactor))
            {
                Apply();
            }
        }

        // v2 入口:SafeArea.OnAfterApply 调用。snapshot 当前 RectTransform 的 offsetMin/Max
        // 作为"纯 design margin"——它们刚由 ApplyCommon 根据 <SafeArea margin="..."> 写入。
        // 之后 Apply 用这个抓拍 + device inset 取 max 写回最终 offsets。
        internal void CaptureDesignMargin(RectTransform rt)
        {
            _designOffsetMin = rt.offsetMin;
            _designOffsetMax = rt.offsetMax;
            _hasDesignMargin = true;
        }

        internal void Apply()
        {
            if (_rt == null) _rt = transform as RectTransform;
            if (_rt == null) return;

            var safe = ResolveSafeArea();
            var screenSize = ResolveScreenSize();
            if (screenSize.x <= 0f || screenSize.y <= 0f) return;
            var sf = ResolveScaleFactor();

            _lastSafe = safe;
            _lastScreenSize = screenSize;
            _lastScaleFactor = sf;
            _hasApplied = true;

            // device-px safe-area → 4 个 inset 距屏幕各边的距离,再除 scaleFactor 拿到 design px(共用算法)
            var (insetL, insetR, insetB, insetT) = ComputeInsetsDesignPx(safe, screenSize, sf);

            // 设计 margin: ApplyCommon 写出来的 offsetMin/Max 等价于 (l, b) / (-r, -t)。
            // _hasDesignMargin=false 时（OnEnable 先于第一次 OnAfterApply 调 Apply 的同帧）按 0 取,
            // 此时跟 v0"<SafeArea/> 无 margin"行为完全等价:SafeArea 正好 fit safe area。
            var desL = _hasDesignMargin ? _designOffsetMin.x : 0f;
            var desB = _hasDesignMargin ? _designOffsetMin.y : 0f;
            var desR = _hasDesignMargin ? -_designOffsetMax.x : 0f;
            var desT = _hasDesignMargin ? -_designOffsetMax.y : 0f;

            var finL = Mathf.Max(desL, insetL);
            var finR = Mathf.Max(desR, insetR);
            var finB = Mathf.Max(desB, insetB);
            var finT = Mathf.Max(desT, insetT);

            _rt.anchorMin = new Vector2(0f, 0f);
            _rt.anchorMax = new Vector2(1f, 1f);
            _rt.offsetMin = new Vector2(finL, finB);
            _rt.offsetMax = new Vector2(-finR, -finT);
        }

        // device-px safeArea + 屏幕尺寸 + scaleFactor → 4 边 design-px inset(left/right/bottom/top)。
        // SafeArea 控件(Apply)与 Tutorial 气泡安全区(TutorialOverlayView.ApplySafeInset)共用此算法。
        internal static (float left, float right, float bottom, float top) ComputeInsetsDesignPx(
            Rect safe, Vector2 screenSize, float scaleFactor)
        {
            if (screenSize.x <= 0f || screenSize.y <= 0f || scaleFactor <= 0f)
                return (0f, 0f, 0f, 0f);
            return (
                safe.xMin / scaleFactor,
                (screenSize.x - safe.xMax) / scaleFactor,
                safe.yMin / scaleFactor,
                (screenSize.y - safe.yMax) / scaleFactor);
        }

        // override-aware 静态解析,供 Tutorial 气泡复用同一份设备状态(及测试注入钩子)。
        /// <summary>
        /// Shrinks a full-screen rect (design px, a root canvas's own space) by the device safe area —
        /// notch, punch-hole, home bar. Shared by the tutorial bubble and the suggestion list's bounds;
        /// honours the test injections above. On a PC (no inset) it returns <paramref name="full"/>.
        /// </summary>
        internal static Rect ApplySafeInset(Rect full, float scaleFactor)
        {
            var sf = ScaleFactorOverride != null ? ScaleFactorOverride() : scaleFactor;
            var (l, r, b, t) = ComputeInsetsDesignPx(ResolveSafeAreaStatic(), ResolveScreenSizeStatic(), sf);
            return Rect.MinMaxRect(full.xMin + l, full.yMin + b, full.xMax - r, full.yMax - t);
        }

        internal static Rect ResolveSafeAreaStatic() =>
            SafeAreaOverride != null ? SafeAreaOverride() : Screen.safeArea;

        internal static Vector2 ResolveScreenSizeStatic() =>
            ScreenSizeOverride != null
                ? ScreenSizeOverride()
                : new Vector2(Screen.width, Screen.height);

        private Rect ResolveSafeArea() => ResolveSafeAreaStatic();

        private Vector2 ResolveScreenSize() => ResolveScreenSizeStatic();

        private float ResolveScaleFactor()
        {
            if (ScaleFactorOverride != null) return ScaleFactorOverride();
            if (_canvas == null) _canvas = GetComponentInParent<Canvas>(true);
            if (_canvas == null)
            {
                if (!_warnedNoCanvas)
                {
                    Debug.LogWarning(
                        "[SafeAreaTracker] no Canvas in parent chain; using 1:1 device→design scale " +
                        "(this should only happen in headless tests or detached GameObjects).");
                    _warnedNoCanvas = true;
                }
                return 1f;
            }
            return _canvas.scaleFactor;
        }
    }
}
