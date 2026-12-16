using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// On a row root of a virtual column whose rows lay out on their own (spec 2026-12-16-virtual-list-rows §3.2). Content's
    /// layout group is off, so the row is its own layout root: whenever uGUI lays it out, this sets the row to its preferred
    /// height first — the height the column's group gave it (<c>childControlHeight</c>, no surplus) — and the row's own
    /// layout then fills that height. A new height, or the row shown or hidden on its own, is reported to the list, which
    /// places its rows again in the same canvas update.
    /// </summary>
    [AddComponentMenu("")]
    [DisallowMultipleComponent]
    [ExecuteAlways]   // like uGUI's own layout components: OnEnable / OnDisable outside Play too (a preview, EditMode)
    internal sealed class VirtualRowFitter : UIBehaviour, ILayoutSelfController
    {
        internal ScrollList Owner;

        public void SetLayoutHorizontal() { }

        public void SetLayoutVertical()
        {
            var rt = (RectTransform)transform;
            var height = LayoutUtility.GetPreferredHeight(rt);
            if (Mathf.Abs(rt.rect.height - height) <= 0.001f) return;
            rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            if (Owner != null) Owner.OnRowResized();
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            if (Owner != null) Owner.OnRowShownOrHidden(transform);
        }

        protected override void OnDisable()
        {
            if (Owner != null) Owner.OnRowShownOrHidden(transform);
            base.OnDisable();
        }
    }
}
