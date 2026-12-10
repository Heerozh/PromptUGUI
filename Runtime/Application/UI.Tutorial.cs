using System;
using PromptUGUI.Application.Modals;
using PromptUGUI.Application.Tutorial;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace PromptUGUI.Application
{
    public static partial class UI
    {
        [NoAutoStaticsCleanup]
        public static class Tutorial
        {
            public static string XmlSrc { get; set; } = "PromptUGUI/Tutorial/TutorialOverlay.ui";
            public static int SortingOrder { get; set; } = 3000;   // > Toast(2000) > Modal(1000)
            public static string MaskColor { get; set; } = "#000000B0";

            private static Func<string, int> _load;
            private static Action<string, int> _save;
            public static void UseProgressStore(Func<string, int> load, Action<string, int> save)
            { _load = load; _save = save; }

            internal static TutorialFlow Active;
            private static TutorialOverlayView _view;
            private static string _overlayKey;
            private static readonly Func<string, bool> _rejectAll = _ => false;

            public static bool IsActive => Active != null;
            internal static bool IsBlockingInput => _view != null && _view.IsBlockingStep;

            internal static async Awaitable<TutorialOverlayView> EnsureOverlay()
            {
                if (_view != null) return _view;
                await ModalDocCache.EnsureLoaded(XmlSrc);
                var (screen, key) = UI.OpenModalScreen(XmlSrc);
                _overlayKey = key;
                var canvas = screen.RootGameObject.GetComponent<UnityEngine.Canvas>();
                canvas.overrideSorting = true;
                canvas.sortingOrder = SortingOrder;
                _view = screen.RootGameObject.AddComponent<TutorialOverlayView>();
                _view.Init(screen);
                return _view;
            }

            internal static void DestroyOverlay()
            {
                if (_overlayKey != null) UI.CloseModalScreen(_overlayKey);
                _overlayKey = null; _view = null;
            }

            /// <summary>
            /// 跑一段引导:body 内一步一 await。id 用于断点续(load/save 委托)。
            /// 整段独占(重入抛 InvalidOperationException);try/finally 保证 guard 注销 + overlay 销毁 + Active 复位。
            /// </summary>
            public static async Awaitable Run(string id, Func<TutorialFlow, Awaitable> body)
            {
                if (id == null) throw new ArgumentNullException(nameof(id));
                if (body == null) throw new ArgumentNullException(nameof(body));
                if (Active != null)
                    throw new InvalidOperationException("UI.Tutorial.Run: a tutorial is already running");

                int resume = _load?.Invoke(id) ?? 0;
                var flow = new TutorialFlow(id, resume, _save);
                Active = flow;
                Router.AddGuard(_rejectAll);
                try
                {
                    await body(flow);
                    _save?.Invoke(id, int.MaxValue);   // 整段完成哨兵
                }
                finally
                {
                    Router.RemoveGuard(_rejectAll);
                    DestroyOverlay();
                    Active = null;
                }
            }

            // UI.UnloadAll 调用:抹掉进行中的 Run —— 注销内部 guard + 清状态(镜像 Run 的 finally)。
            // overlay Screen 在 _open 里,由 UnloadAll/ResetForTests 的 _open 循环统一关。
            internal static void CancelAllForTeardown()
            {
                Router.RemoveGuard(_rejectAll);   // 幂等:不在表里则 no-op
                Active = null; _view = null; _overlayKey = null;
            }

            internal static void ResetForTestsInternal()
            {
                CancelAllForTeardown();
                _load = null; _save = null;
                // 复位作者可改的换肤静态,避免跨测试泄漏(同 MessageBox.XmlSrc 那类陷阱)。
                XmlSrc = "PromptUGUI/Tutorial/TutorialOverlay.ui";
                SortingOrder = 3000;
                MaskColor = "#000000B0";
            }

            // —— 测试钩子 —— //
            internal static TutorialFlow BeginSessionForTests()
            { var f = new TutorialFlow("test", 0, null); Active = f; return f; }
            internal static void TickForTests(float dt) => _view?.Tick(dt);
            internal static TutorialOverlayView ViewForTests => _view;
        }
    }
}
