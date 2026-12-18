using UnityEngine;

namespace PromptUGUI.Tests.PlayMode
{
    /// <summary>
    /// The active objects of a type in the loaded scenes, in no particular order.
    /// </summary>
    /// <remarks>
    /// Unity 6.7 and 7 deprecate the <c>FindObjectsByType</c> overloads that take a
    /// <see cref="FindObjectsSortMode"/>. The overloads without one are not in every Unity
    /// version this package supports, so the version check is made here, once.
    /// The EditMode assembly has the same helper.
    /// </remarks>
    internal static class SceneObjects
    {
        public static T[] Active<T>() where T : Object
        {
#if UNITY_6000_7_OR_NEWER
            return Object.FindObjectsByType<T>();
#else
            return Object.FindObjectsByType<T>(FindObjectsSortMode.None);
#endif
        }
    }
}
