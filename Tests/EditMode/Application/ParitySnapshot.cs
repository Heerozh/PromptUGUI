using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PromptUGUI.Tests.EditMode.Application
{
    /// <summary>
    /// What a built subtree leaves behind, one line per fact, for comparing two ways of building the same markup
    /// (RuntimeSubtreeParityTests, ScreenOpenParityTests): rects, activation, components, colours and canvas tints,
    /// materials, text and its measured size, layout elements, selectable state. A node outside the active hierarchy
    /// shows nothing yet, so only its activation, rect and components count.
    /// </summary>
    internal static class ParitySnapshot
    {
        internal static List<string> Describe(Transform root)
        {
            var lines = new List<string>();
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                Describe(t, root, lines);
            return lines;
        }

        // The same on both sides, as a bind callback would: every node switched on.
        internal static void ShowEverything(Transform root)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (!t.gameObject.activeSelf) t.gameObject.SetActive(true);
        }

        internal static List<string> Compare(string phase, string leftName, List<string> left,
                                             string rightName, List<string> right)
        {
            var diffs = new List<string>();
            if (left.Count != right.Count)
                diffs.Add($"{phase}: line count: {leftName} {left.Count}, {rightName} {right.Count}");
            for (var i = 0; i < Mathf.Min(left.Count, right.Count); i++)
                if (left[i] != right[i])
                    diffs.Add($"{phase}:\n  {leftName}: {left[i]}\n  {rightName}: {right[i]}");
            return diffs;
        }

        private static void Describe(Transform t, Transform root, List<string> lines)
        {
            var path = PathOf(t, root);
            lines.Add($"{path} active={t.gameObject.activeSelf}");
            if (t is RectTransform r)
                lines.Add($"{path} rect amin={V(r.anchorMin)} amax={V(r.anchorMax)} pivot={V(r.pivot)} pos={V(r.anchoredPosition)}"
                          + $" delta={V(r.sizeDelta)} size={F(r.rect.width)}x{F(r.rect.height)} scale={V(r.localScale)}"
                          + $" rot={F(r.localEulerAngles.z)}");
            var comps = t.GetComponents<Component>();
            lines.Add($"{path} components={string.Join(",", comps.Select(c => c == null ? "null" : c.GetType().Name))}");
            // Not in the active hierarchy: nothing on it is drawn, hit or laid out yet.
            if (!t.gameObject.activeInHierarchy) return;
            foreach (var c in comps)
            {
                if (c == null) continue;
                if (c is Behaviour b) lines.Add($"{path} {c.GetType().Name}.enabled={b.enabled}");
                switch (c)
                {
                    case TMP_Text tmp:
                        lines.Add($"{path} text='{tmp.text}' size={F(tmp.fontSize)} font={tmp.font?.name}"
                                  + $" align={tmp.alignment} wrap={tmp.textWrappingMode} overflow={tmp.overflowMode}"
                                  + $" pref={F(tmp.preferredWidth)}x{F(tmp.preferredHeight)} margin={tmp.margin}");
                        break;
                    case Image img:
                        lines.Add($"{path} image sprite={(img.sprite ? img.sprite.name : "-")} type={img.type}"
                                  + $" fill={F(img.fillAmount)} preserve={img.preserveAspect}");
                        break;
                    case LayoutElement le:
                        lines.Add($"{path} layout ignore={le.ignoreLayout} min={F(le.minWidth)},{F(le.minHeight)}"
                                  + $" pref={F(le.preferredWidth)},{F(le.preferredHeight)} flex={F(le.flexibleWidth)},{F(le.flexibleHeight)}");
                        break;
                    case Selectable sel:
                        lines.Add($"{path} selectable interactable={sel.interactable} transition={sel.transition}"
                                  + $" target={(sel.targetGraphic ? PathOf(sel.targetGraphic.transform, root) : "-")}");
                        break;
                    case CanvasGroup cg:
                        lines.Add($"{path} group alpha={F(cg.alpha)} interactable={cg.interactable} blocks={cg.blocksRaycasts}");
                        break;
                }
                // A disabled Graphic draws nothing, so its CanvasRenderer colour is not compared (its enabled state
                // is, above). A Selectable's ColorTint can leave one there that no longer means anything: a
                // procedural Btn's retired host Image, tinted while it was still the target.
                if (c is Graphic g)
                    lines.Add($"{path} {g.GetType().Name} color={g.color}"
                              + (g.enabled ? $" tint={g.canvasRenderer.GetColor()} alpha={F(g.canvasRenderer.GetAlpha())}" : "")
                              + $" material={(g.material ? g.material.name : "-")} raycast={g.raycastTarget}");
                if (c is UnityEngine.UI.Toggle toggle) lines.Add($"{path} isOn={toggle.isOn}");
                if (c is Slider slider) lines.Add($"{path} value={F(slider.value)}");
                if (c is HorizontalOrVerticalLayoutGroup stack)
                    lines.Add($"{path} stack spacing={F(stack.spacing)} padding={stack.padding} align={stack.childAlignment}");
                if (c is ContentSizeFitter fitter)
                    lines.Add($"{path} fitter h={fitter.horizontalFit} v={fitter.verticalFit}");
            }
        }

        private static string PathOf(Transform t, Transform root)
        {
            var parts = new List<string>();
            for (var cur = t; cur != null && cur != root.parent; cur = cur.parent)
                parts.Add(cur.name + "#" + cur.GetSiblingIndex());
            parts.Reverse();
            return string.Join("/", parts);
        }

        private static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        private static string V(Vector2 v) => F(v.x) + "," + F(v.y);
        private static string V(Vector3 v) => F(v.x) + "," + F(v.y) + "," + F(v.z);
    }
}
