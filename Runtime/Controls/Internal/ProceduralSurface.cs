using PromptUGUI.Application;
using UnityEngine;
using UnityEngine.UI;
using UnityImage = UnityEngine.UI.Image;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// Gives a control a procedural backing layer: a stretched <see cref="ProceduralPanel"/> child
    /// under the control's own content, with the control's primary <c>Image</c> standing down while
    /// it draws.
    ///
    /// <para><b>Why a child and not the Image itself.</b> <c>Graphic</c> is
    /// <c>[DisallowMultipleComponent]</c>, so a panel cannot share a GameObject with the Image;
    /// swapping one for the other would mean <c>Destroy</c> + <c>AddComponent</c> at runtime, which
    /// is exactly what <c>PUI-MASK-VARIANT</c> refuses — it would take the control's
    /// <c>targetGraphic</c>, its state reactor's captured base colour and any stencil with it. The
    /// shape is not new either: <c>GlassGroupPanel.Attach</c> already ships this exact arrangement
    /// (own GameObject, stretched, sibling index 0) for weld. One difference: the weld pane is never
    /// hit, whereas this panel inherits the retired Image's <c>raycastTarget</c> (see
    /// <see cref="Retire"/>).</para>
    ///
    /// <para><b>Nothing is ever destroyed.</b> The node is created on first demand and afterwards only
    /// toggled — the Add-block Strategy C rule — so a Variant flipping procedural mode on and off
    /// round-trips exactly, and the retired Image comes back with the sprite it had.</para>
    ///
    /// <para><b>Mode is recomputed every pass, never latched.</b> A variant-only attribute
    /// (<c>radius.mobile="8"</c> with no base) means the mode genuinely turns off again, and
    /// <c>ControlAttributeApplier</c> signals that by <em>not</em> calling the setter. So
    /// <see cref="BeginPass"/> clears the flag, each setter re-declares, and
    /// <see cref="Reconcile"/> acts on what is true now. Same defect shape as
    /// <c>Btn.ReconcileTransition</c> and <c>StateTintReactor</c>'s base colour.</para>
    /// </summary>
    internal sealed class ProceduralSurface
    {
        /// <summary>Follows the shipped <c>__FocusCursor</c> convention for library-owned nodes.</summary>
        internal const string NodeName = "__Surface";

        private readonly GameObject _host;
        private readonly Selectable _selectable;

        // Face mode (spec 2026-12-16 progress-slim §3.5): the panel is a node of its own that the control places,
        // and the colour it rests on comes from the control rather than from an Image it replaces.
        private readonly System.Func<ProceduralPanel> _create;
        private readonly System.Func<ColorSpec> _restingFill;

        private GameObject _node;
        private ProceduralPanel _panel;
        private UnityImage _hostImage;
        private Graphic _originalTarget;

        private Sprite _retiredSprite;
        private UnityImage.Type _retiredType;
        private bool _retiredRaycast;
        private bool _retired;

        private bool _declaredThisPass;
        private bool _active;

        /// <param name="host">
        /// The GameObject whose <c>Image</c> is the control's primary surface — <c>Btn</c>'s own
        /// node, <c>Toggle</c>'s <c>Background</c> child, and so on. The panel becomes a child of it,
        /// so it covers exactly what the Image covered.
        /// </param>
        /// <param name="selectable">
        /// The control's <c>Selectable</c>, if it has one: its <c>targetGraphic</c> has to follow
        /// whichever Graphic is currently visible, or the state colours drive a hidden layer.
        /// </param>
        internal ProceduralSurface(GameObject host, Selectable selectable)
        {
            _host = host;
            _selectable = selectable;
            _hostImage = host != null ? host.GetComponent<UnityImage>() : null;
            _originalTarget = selectable != null ? selectable.targetGraphic : null;
        }

        /// <summary>
        /// Face mode: the panel is not a backing layer under an Image but a face of its own — a sibling of the Image it
        /// alternates with, both built by the control the first time they draw (<c>&lt;Progress&gt;</c>, spec 2026-12-16
        /// progress-slim). The control puts the node where it wants it and shows or hides its own Image; this surface
        /// only switches the panel and tracks the pass's declarations, as in the other mode.
        /// </summary>
        /// <param name="create">Builds the panel's node, placed and click-through. Called once, the first time the surface draws.</param>
        /// <param name="restingFill">The fill when no <see cref="SetFill"/> came this pass — the control's current colour for the layer.</param>
        internal ProceduralSurface(System.Func<ProceduralPanel> create, System.Func<ColorSpec> restingFill)
        {
            _create = create;
            _restingFill = restingFill;
        }

        internal bool IsActive => _active;
        internal ProceduralPanel Panel => _panel;

        internal void BeginPass()
        {
            _declaredThisPass = false;
            _hasFill = false;
        }

        /// <summary>
        /// Routes one procedural attribute to the panel, creating it on first use. Calling this at
        /// all is what declares procedural mode for this pass.
        /// </summary>
        internal void Declare(System.Action<ProceduralPanel> write)
        {
            _declaredThisPass = true;
            write(EnsurePanel());
        }

        /// <summary>
        /// The fill, which is <c>color=</c> in both modes (spec §7) and therefore not a declaration
        /// of procedural mode by itself — on an Image-backed control <c>color</c> is an ordinary
        /// tint. Remembered either way so a later mode flip can hand it to the right layer.
        /// </summary>
        internal void SetFill(in ColorSpec fill)
        {
            _fill = fill;
            _hasFill = true;
            if (_panel != null) _panel.SetFill(fill);
        }

        private ColorSpec _fill;
        private bool _hasFill;

        /// <summary>Applies whatever the pass declared. Idempotent; safe to call every ReSolve.</summary>
        internal void Reconcile()
        {
            var on = _declaredThisPass;
            if (on) EnsurePanel();

            if (_node != null && _node.activeSelf != on) _node.SetActive(on);
            _active = on;

            // Re-asserted every pass, not just at creation: the control may grow a content holder
            // (StateOffsetInstaller) AFTER the surface exists, and a new sibling appended above the
            // surface would paint over it. Cheap — SetSiblingIndex on an already-correct index is a
            // no-op. A face is placed by its control instead.
            if (_create == null && _node != null && _node.transform.GetSiblingIndex() != 0)
                _node.transform.SetSiblingIndex(0);

            if (on)
            {
                // The panel is the only thing drawing, so it inherits the control's colour — with no
                // explicit color= that is the control's built-in default, which is why
                // `<Btn radius="8">` is a rounded button rather than an invisible one. The Image's
                // colour is still live while retired (retirement disables the Image, it does not
                // touch the colour), so it can be read straight off.
                if (_hasFill) _panel.SetFill(_fill);
                else if (_hostImage != null) _panel.SetFill(ColorSpec.Solid(_hostImage.color));
                else if (_restingFill != null) _panel.SetFill(_restingFill());
                Retire();
            }
            else
            {
                Restore();
            }

            if (_selectable != null)
            {
                var target = on && _panel != null ? (Graphic)_panel : _originalTarget;
                if (_selectable.targetGraphic != target) _selectable.targetGraphic = target;
            }
        }

        /// <summary>
        /// Stands the Image down without destroying it: sprite cleared (spec §7 — a bitmap under an
        /// SDF face is a mess, and the one cleared here is the control's own default, not an author
        /// declaration) and the component disabled.
        ///
        /// <para>Disabled, and the panel takes over the hit role along with the visual one (spec
        /// 2026-09-15 §4.2): the panel's <c>raycastTarget</c> becomes whatever the Image's was — a
        /// Btn's face is hit, a Progress bg (PB-D16) is not. It used to stay enabled at alpha 0
        /// purely to remain raycastable, which drew an invisible quad under every procedural
        /// control. The colour is left alone: nothing needs it faded once the Image is off, and
        /// <see cref="Reconcile"/> still reads the control's default fill off it.</para>
        ///
        /// <para>Re-applied every pass, not just once: the control's own <c>sprite=</c> setter runs
        /// before <see cref="Reconcile"/>, and clearing it again is also what lets
        /// <see cref="Restore"/> tell a declaration from the retired default.</para>
        /// </summary>
        private void Retire()
        {
            if (_hostImage == null) return;
            if (!_retired)
            {
                _retiredSprite = _hostImage.sprite;
                _retiredType = _hostImage.type;
                _retiredRaycast = _hostImage.raycastTarget;
                _retired = true;
            }
            _hostImage.sprite = null;
            _hostImage.enabled = false;
            _panel.SetRaycastTarget(_retiredRaycast);
        }

        /// <summary>
        /// Hands the Image back — but only what THIS pass did not already write.
        ///
        /// <para>The snapshot <see cref="Retire"/> takes is not "the control's built-in default": it
        /// runs from <see cref="Reconcile"/>, which is <c>OnAfterApply</c>, so it captures whatever
        /// the author declared on the pass that first turned the surface on. Restoring it blindly
        /// clobbers the incoming skin — open under a glass theme, switch to the pixel one, and the
        /// pass has already written the wood sprite and an opaque colour before this runs.</para>
        ///
        /// <para>The sprite therefore asks "did this pass declare one?" rather than tracking a new
        /// flag: <c>Retire()</c> nulls it every pass it is on, so a non-null sprite here can only
        /// have come from a setter that ran this pass. The colour needs no restoring — retirement
        /// never touched it.</para>
        ///
        /// <para>What stays out of reach is the ASYMMETRIC declaration — one skin sets
        /// <c>sprite</c> / <c>color</c> and the other leaves it to the control's own default. The
        /// snapshot then holds the first skin's value, and no amount of looking at the Image can tell
        /// it apart from a default. Both spellings are reported statically before they can ever run:
        /// <c>PUI-THEME-STYLE-SHAPE</c> on the theme side (neither <c>sprite</c> nor <c>color</c> is
        /// in its procedural exemption, precisely so this stays covered) and
        /// <c>PUI-VARIANT-NO-BASE</c> on the variant side.</para>
        /// </summary>
        private void Restore()
        {
            if (!_retired || _hostImage == null) return;
            _retired = false;

            if (_hostImage.sprite == null)
            {
                _hostImage.sprite = _retiredSprite;
                _hostImage.type = _retiredType;
            }

            // The Image is the visible and the hit layer again; the hidden panel leaves the raycast
            // list (a disabled Graphic is skipped anyway, but a stale true would come back with it).
            _hostImage.enabled = true;
            if (_panel != null) _panel.SetRaycastTarget(false);
        }

        private ProceduralPanel EnsurePanel()
        {
            if (_panel != null) return _panel;

            if (_create != null)
            {
                _panel = _create();
                _node = _panel.gameObject;
                return _panel;
            }

            _node = new GameObject(NodeName, typeof(RectTransform)) { layer = _host.layer };
            var rt = (RectTransform)_node.transform;
            rt.SetParent(_host.transform, false);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.localScale = Vector3.one;
            // Under the control's own content (label, checkmark, arrow) and under author children.
            rt.SetSiblingIndex(0);
            // Out of the host's flow: a host with a LayoutGroup (<Collapsible>'s root column) would
            // otherwise take the surface for a row and rewrite its rect — a zero-height strip above
            // the first real row, drawing nothing and catching nothing. Same opt-out as __FocusCursor.
            _node.AddComponent<LayoutElement>().ignoreLayout = true;

            _panel = _node.AddComponent<ProceduralPanel>();
            return _panel;
        }
    }
}
