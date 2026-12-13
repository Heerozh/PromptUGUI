using PromptUGUI.Application;
using PromptUGUI.Parser;
using UnityEngine;
using UnityEngine.UI;
using UnityImage = UnityEngine.UI.Image;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// The default fill of a <c>&lt;Btn hold&gt;</c> (spec 2026-12-13-btn-hold §8.1, HOLD-D18): a layer right above the
    /// button's background and under its content, filling from left to right with the hold's progress.
    ///
    /// <para>One shape for both kinds of button, so a theme switch only flips switches: <c>__HoldFill</c> carries an
    /// <c>Image</c> + <c>Mask</c>, and its child a <see cref="ProceduralPanel"/> that draws the colour with the flat cut of
    /// <c>&lt;Progress mode="fill"&gt;</c> (vertex data: a hold never walks the material cache). A procedural button gives
    /// the panel its own shape and leaves the mask off; a sprite button masks the panel — a rectangle then — with the
    /// sprite its background shows, its pressed sprite included. The layer covers the whole shape, border included.</para>
    ///
    /// <para>Never destroyed while the button lives — switched off while idle (the Add-block rule).</para>
    /// </summary>
    internal sealed class HoldFillLayer
    {
        internal const string NodeName = "__HoldFill";
        private const string PanelNodeName = "Fill";

        /// <summary><c>white/0.3</c>: shows on any background colour.</summary>
        internal static readonly ColorSpec DefaultColor = ColorSpec.Solid(new Color(1f, 1f, 1f, 0.3f));

        private readonly GameObject _node;
        private readonly UnityImage _maskImage;
        private readonly Mask _mask;
        private readonly ProceduralPanel _panel;

        private HoldFillLayer(GameObject node, UnityImage maskImage, Mask mask, ProceduralPanel panel)
        {
            _node = node;
            _maskImage = maskImage;
            _mask = mask;
            _panel = panel;
        }

        internal GameObject Node => _node;

        internal ProceduralPanel Panel => _panel;

        internal UnityImage MaskImage => _maskImage;

        /// <summary>Whether <paramref name="g"/> is a fill's stencil graphic: invisible, so neither tinted nor greyed.</summary>
        internal static bool IsMaskGraphic(Graphic g) => g is UnityImage && g.gameObject.name == NodeName;

        internal static HoldFillLayer Create(Transform button)
        {
            var node = new GameObject(NodeName, typeof(RectTransform)) { layer = button.gameObject.layer };
            node.SetActive(false);
            var rt = (RectTransform)node.transform;
            rt.SetParent(button, false);
            Stretch(rt);
            // Out of the button's flow, like __Surface.
            node.AddComponent<LayoutElement>().ignoreLayout = true;

            var maskImage = node.AddComponent<UnityImage>();
            maskImage.raycastTarget = false;
            maskImage.color = Color.white;
            maskImage.enabled = false;
            var mask = node.AddComponent<Mask>();
            mask.showMaskGraphic = false;
            mask.enabled = false;

            var fill = new GameObject(PanelNodeName, typeof(RectTransform)) { layer = button.gameObject.layer };
            var frt = (RectTransform)fill.transform;
            frt.SetParent(rt, false);
            Stretch(frt);
            var panel = fill.AddComponent<ProceduralPanel>();
            panel.SetRaycastTarget(false);
            panel.SetFill(DefaultColor);
            panel.SetCut(Vector2.right, 0f);
            return new HoldFillLayer(node, maskImage, mask, panel);
        }

        internal void SetColor(in ColorSpec color) => _panel.SetFill(color);

        /// <summary>
        /// Follows the button's background: its shape when a procedural surface draws it, else the sprite it shows now —
        /// none means a plain rectangle, which needs no stencil.
        /// </summary>
        internal void SyncShape(ProceduralPanel surface, UnityImage bg)
        {
            if (surface != null)
            {
                SetMasked(false);
                // Rare (an apply pass, the start of a round): a shape is a material key, so it is only written there.
                _panel.SetRadius(surface.Radius);
                _shapedLikeSurface = true;
                return;
            }
            // Called on every state change of a sprite button: write only what changed, so a hover dirties nothing.
            if (_shapedLikeSurface)
            {
                _panel.SetRadius(RadiusSpec.Zero);
                _shapedLikeSurface = false;
            }
            var sprite = bg != null && bg.enabled ? bg.overrideSprite : null;
            if (sprite == null)
            {
                SetMasked(false);
                return;
            }
            if (_maskImage.sprite != sprite) _maskImage.sprite = sprite;
            _maskImage.type = bg.type;   // the Image setters below only dirty on a change…
            _maskImage.fillCenter = bg.fillCenter;
            _maskImage.preserveAspect = bg.preserveAspect;
            // …this one always does.
            if (!Mathf.Approximately(_maskImage.pixelsPerUnitMultiplier, bg.pixelsPerUnitMultiplier))
                _maskImage.pixelsPerUnitMultiplier = bg.pixelsPerUnitMultiplier;
            SetMasked(true);
        }

        private bool _shapedLikeSurface;

        /// <summary>Right above the procedural surface when there is one, else first: under all the content.</summary>
        internal void Place()
        {
            var t = _node.transform;
            var parent = t.parent;
            var surface = parent.Find(ProceduralSurface.NodeName);
            var want = surface != null && surface != t ? surface.GetSiblingIndex() + 1 : 0;
            if (want > t.GetSiblingIndex() && surface != null) want--;   // moving down: the slot shifts by one
            if (t.GetSiblingIndex() != want) t.SetSiblingIndex(want);
        }

        /// <summary>The progress, 0..1: nothing drawn (and the node off) at 0.</summary>
        internal void Show(float progress)
        {
            _panel.SetCut(Vector2.right, progress);
            var on = progress > 0f;
            if (_node.activeSelf != on) _node.SetActive(on);
        }

        private void SetMasked(bool on)
        {
            // Both or neither: a Mask whose graphic does not draw writes no stencil, and its children vanish.
            if (_maskImage.enabled != on) _maskImage.enabled = on;
            if (_mask.enabled != on) _mask.enabled = on;
        }

        private static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.localScale = Vector3.one;
        }
    }
}
