using System;

namespace PromptUGUI.Application
{
    /// <summary>screen-backed 节点的呈现方式。Tab/Prompt 由 MapTab/MapPrompt 表达,不在此枚举。</summary>
    public enum RoutePresent { Page, Modal }

    /// <summary>
    /// How a navigation sequences the outgoing page's exit animation against the incoming
    /// page (spec 2026-09-16-close-transition §5.5). Only matters for pages that declare an
    /// exit (<c>on="close"</c> / <c>reverse-on="close"</c>); the rest are destroyed at once.
    /// </summary>
    public enum RouteTransition
    {
        /// <summary>
        /// Build the next page immediately; the old one plays its exit one step below its slot —
        /// under a page of the same depth coming in, still above its own parent. Default.
        /// </summary>
        Overlap,
        /// <summary>Wait for the old page to be destroyed, then build the next. No two full screens drawn at once.</summary>
        Sequential,
    }

    /// <summary>
    /// How one navigation request ended — what <see cref="UI.Router.TryOpen"/> / <see cref="UI.Router.TryNavigate"/>
    /// return (spec 2026-12-12-router-leave-confirm §8). Errors are not outcomes: they still throw.
    /// </summary>
    public enum RouteOutcome
    {
        /// <summary>The chain reached the target (already on it: the target's onEnter ran again).</summary>
        Arrived,

        /// <summary>A page's leave confirmation answered "stay": nothing changed.</summary>
        Declined,

        /// <summary>It came while the router was asking a page whether it may leave: dropped.</summary>
        Dropped,

        /// <summary>
        /// Replaced before it landed: by a later request (latest wins), by a navigation that skips the leave
        /// confirmation and voided the question it waited on, or by <see cref="UI.Router.Reset"/>.
        /// </summary>
        Superseded,
    }

    /// <summary>
    /// Asked before a Page / Modal route is taken off the chain (spec 2026-12-12-router-leave-confirm): answer true to
    /// leave, false to stay — a navigation told to stay ends silently. <paramref name="screen"/> is the page's live
    /// instance, <paramref name="to"/> the route the navigation goes to, and <paramref name="ct"/> is cancelled when the
    /// question is voided (a navigation that skips the confirmation, <c>Router.Reset</c>, teardown): pass it to the dialog.
    /// Only answer — do the discarding / saving in the screen's <c>OnClosing</c>.
    /// </summary>
    public delegate UnityEngine.Awaitable<bool> RouteLeaveConfirm(
        IScreen screen, string to, System.Threading.CancellationToken ct);

    /// <summary>Prompt 节点的支撑 handler:跑内置对话框 + 处理结果。ct 取消 = 被导航走。</summary>
    public delegate UnityEngine.Awaitable RoutePromptRun(
        RouteQuery query, System.Threading.CancellationToken ct);

    internal enum RouteKind { Page, Modal, Tab, Prompt }

    /// <summary>一个路由节点的注册记录(运行时,非 XML IR)。</summary>
    internal sealed class RouteNode
    {
        public string Name;                      // 稳定不透明 ID,全局唯一
        public string Parent;                    // null = 根
        public RouteKind Kind;
        public string Src;                       // Page/Modal:.ui.xml 的 src key
        public string Screen;                    // Page/Modal:screen 名;null → 激活时按"单 Screen"解析
        public string TabId;                     // Tab:宿主 screen 内 <Tab> 控件的 id 路径
        public RoutePromptRun Run;               // Prompt
        public Action<IScreen, RouteQuery> OnEnter;  // Page/Modal/Tab
        public RouteLeaveConfirm ConfirmLeave;       // Page/Modal:被拿掉之前问它
    }
}
