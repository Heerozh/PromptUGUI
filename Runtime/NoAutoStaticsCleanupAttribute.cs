#if !UNITY_6000_5_OR_NEWER
using System;

namespace Unity.Scripting.LifecycleManagement
{
    /// <summary>
    /// Polyfill of <c>[NoAutoStaticsCleanup]</c>, which Unity made public in 6000.5: the
    /// package's static-state annotations must still compile on 2022.3 / 6000.0. A marker
    /// only — no code is generated. The Editor and test assemblies use this copy through
    /// InternalsVisibleTo; PromptUGUI.Markdown has its own (no InternalsVisibleTo there),
    /// and UIXmlLint compiles this file explicitly.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct
                    | AttributeTargets.Field | AttributeTargets.Property
                    | AttributeTargets.Event)]
    internal sealed class NoAutoStaticsCleanupAttribute : Attribute
    {
    }
}
#endif
