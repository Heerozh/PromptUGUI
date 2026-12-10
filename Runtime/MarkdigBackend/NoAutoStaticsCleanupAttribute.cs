// PROMPTUGUI_HAS_MARKDIG: the .lint Runtime project compiles Runtime/** (this folder
// included) into one assembly together with Runtime/NoAutoStaticsCleanupAttribute.cs
// and does not define it — without the guard the two polyfills would collide there.
#if PROMPTUGUI_HAS_MARKDIG && !UNITY_6000_5_OR_NEWER
using System;

namespace Unity.Scripting.LifecycleManagement
{
    /// <summary>
    /// Polyfill of <c>[NoAutoStaticsCleanup]</c> (public since Unity 6000.5) for this
    /// assembly: PromptUGUI.Runtime's copy is internal and there is no InternalsVisibleTo
    /// to PromptUGUI.Markdown. A marker only — no code is generated.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct
                    | AttributeTargets.Field | AttributeTargets.Property
                    | AttributeTargets.Event)]
    internal sealed class NoAutoStaticsCleanupAttribute : Attribute
    {
    }
}
#endif
