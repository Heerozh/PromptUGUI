using UnityEngine.EventSystems;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// What a <see cref="PuiButton"/> reports to the hold driver of its <c>&lt;Btn&gt;</c> (spec 2026-12-13-btn-hold §5): the raw
    /// pointer and Submit events, after uGUI has handled its own part of them. Set only on a button that has, or had, a
    /// hold; a plain button has none and takes the untouched uGUI path.
    /// </summary>
    internal interface IHoldSink
    {
        /// <summary>A left press reached the button (after uGUI's own handling).</summary>
        public void OnHoldPointerDown(PointerEventData e, bool interactable, bool active);

        /// <summary>A left release of a press on the button (after uGUI's own handling).</summary>
        public void OnHoldPointerUp(PointerEventData e);

        /// <summary>A pointer left the button.</summary>
        public void OnHoldPointerExit(PointerEventData e);

        /// <summary>
        /// A left click reached the button. True when the press it ends was a hold press: the click is swallowed (a hold
        /// button never clicks on release) and the refusal cue raised here when it is due (HOLD-D14).
        /// </summary>
        public bool TryHoldClick(PointerEventData e, bool interactable);

        /// <summary>A Submit past the focus-cursor wake gate. True when it was taken as a hold (started, refused or ignored).</summary>
        public bool TryHoldSubmit(bool interactable, bool active);

        /// <summary>The button lost the selection.</summary>
        public void OnHoldDeselect();

        /// <summary>True while a Submit hold keeps the button looking pressed (§7).</summary>
        public bool HoldsPressed { get; }

        /// <summary>The button component is being destroyed.</summary>
        public void OnHoldDestroyed();
    }
}
