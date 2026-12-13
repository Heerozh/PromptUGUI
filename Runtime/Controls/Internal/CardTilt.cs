using System.Collections.Generic;
using TMPro;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.UI;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// A carousel card that is turned or dimmed (spec 2026-12-13-carousel-tilt §7.1, §7.6–§7.9). Holds the state the
    /// carousel decides for the card each frame and hands it to every graphic under the card — an effect on each,
    /// added as graphics appear (a <c>&lt;Show&gt;</c>, a variant's Add block, a bound row, a picture that loads
    /// late). Also the card's hit test: a point is on the card only where the card is drawn.
    ///
    /// <para>Added the first time the card is not flat (TILT-D19); back to flat, it restores every graphic once and
    /// stops watching, and stays for the next turn.</para>
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [NoAutoStaticsCleanup]
    internal sealed class CardTilt : MonoBehaviour, ICanvasRaycastFilter
    {
        /// <summary>A procedural panel's edge needs this much room past its rect to anti-alias once slanted (TILT-D16).</summary>
        internal const float AntiAliasPadPx = 1.5f;

        private RectTransform _rt;
        private CardTiltState _state = CardTiltState.Identity;
        private bool _watching;
        private bool _restored = true;

        private readonly HashSet<Graphic> _known = new HashSet<Graphic>();
        private readonly List<TiltMeshEffect> _meshes = new List<TiltMeshEffect>();
        private readonly List<TiltTextEffect> _texts = new List<TiltTextEffect>();
        private readonly List<ProceduralPanel> _panels = new List<ProceduralPanel>();

        private static readonly List<Graphic> s_graphics = new List<Graphic>(32);

        /// <summary>The carousel's per-frame hand-over: adds the component the first time the card is not flat.</summary>
        internal static void Apply(GameObject card, in CardTiltState state)
        {
            if (card == null) return;
            var tilt = card.GetComponent<CardTilt>();
            if (tilt == null)
            {
                if (state.IsIdentity) return;
                tilt = card.AddComponent<CardTilt>();
            }
            tilt.SetState(state);
        }

        internal CardTiltState State => _state;

        internal bool IsWatchingForTests => _watching;

        internal void SetState(in CardTiltState state)
        {
            if (_rt == null) _rt = (RectTransform)transform;   // Awake waits for activation; a screen is built inactive
            _state = state;
            if (!state.IsIdentity) _restored = false;
            if (!_restored) Watch(true);
        }

        private void Awake() => _rt = (RectTransform)transform;

        private void OnEnable()
        {
            if (!_restored) Watch(true);
        }

        private void OnDisable() => Watch(false);

        private void OnDestroy() => Watch(false);

        private void Watch(bool on)
        {
            if (on && !isActiveAndEnabled) return;
            if (on == _watching) return;
            _watching = on;
            if (on) Canvas.preWillRenderCanvases += Refresh;
            else Canvas.preWillRenderCanvases -= Refresh;
        }

        // Before the canvases rebuild — after every Update and LateUpdate, so after the carousel moved the cards and
        // after anything moved inside them (TILT-D18).
        private void Refresh()
        {
            if (this == null || _rt == null)
            {
                Canvas.preWillRenderCanvases -= Refresh;
                return;
            }
            Scan();
            var state = _state;
            for (var i = _meshes.Count - 1; i >= 0; i--)
            {
                var fx = _meshes[i];
                if (fx == null) { _meshes.RemoveAt(i); continue; }
                fx.Push(state);
            }
            for (var i = _texts.Count - 1; i >= 0; i--)
            {
                var fx = _texts[i];
                if (fx == null) { _texts.RemoveAt(i); continue; }
                fx.Push(state);
            }
            UpdatePanelPads(state);
            if (state.IsIdentity)
            {
                // Every graphic has the flat state now: idle until the next turn.
                _restored = true;
                Watch(false);
            }
        }

        // Every graphic under the card — inactive ones too, so a graphic that shows up later is already dressed and
        // never draws one frame flat. A graphic under a nested carousel's card belongs to that card.
        private void Scan()
        {
            s_graphics.Clear();
            GetComponentsInChildren(true, s_graphics);
            foreach (var g in s_graphics)
            {
                if (g == null || _known.Contains(g)) continue;
                if (g is TMP_SubMeshUI) { _known.Add(g); continue; }   // its geometry is its text's
                if (g.GetComponentInParent<CardTilt>(true) != this) continue;
                _known.Add(g);
                if (g is TMP_Text)
                {
                    var text = g.GetComponent<TiltTextEffect>() ?? g.gameObject.AddComponent<TiltTextEffect>();
                    text.Bind(_rt);
                    _texts.Add(text);
                    continue;
                }
                var mesh = g.GetComponent<TiltMeshEffect>();
                if (mesh == null)
                {
                    // TILT-D14: uGUI runs mesh modifiers in component order, and this package adds the rotation and
                    // the gradient lazily — reserve their slots so they always run before the turn.
                    RotateFlipApplier.ReserveSlot(g);
                    if (g.GetComponent<GradientTint>() == null) g.gameObject.AddComponent<GradientTint>().enabled = false;
                    mesh = g.gameObject.AddComponent<TiltMeshEffect>();
                }
                mesh.Bind(_rt);
                _meshes.Add(mesh);
                if (g is ProceduralPanel panel) _panels.Add(panel);
            }
            s_graphics.Clear();
            if (_known.Count > 4 * (_meshes.Count + _texts.Count) + 16) _known.RemoveWhere(k => k == null);
        }

        // TILT-D16: a slanted panel edge anti-aliases over a band half outside the rect, so a tilted panel draws a
        // little past it. In the panel's own units, at the card's rest scale (stable while the card scales).
        private void UpdatePanelPads(in CardTiltState state)
        {
            var px = state.IsTilted ? PixelsPerCardUnit() : 0f;
            for (var i = _panels.Count - 1; i >= 0; i--)
            {
                var panel = _panels[i];
                if (panel == null) { _panels.RemoveAt(i); continue; }
                var pad = 0f;
                if (px > 0f && TiltSpace.TryToCard(panel.transform, _rt, out var m))
                {
                    var unit = Mathf.Abs(m.m00) * px;
                    if (unit > 1e-6f) pad = AntiAliasPadPx / unit;
                }
                panel.SetTiltPad(pad);
            }
        }

        // Device pixels per card unit at the card's rest scale: the root canvas's scale factor times the scale of
        // the strip the card sits in.
        private float PixelsPerCardUnit()
        {
            var canvas = GetComponentInParent<Canvas>();
            var parent = _rt.parent;
            if (canvas == null || parent == null) return 1f;
            canvas = canvas.rootCanvas;
            var canvasScale = canvas.transform.lossyScale.x;
            if (Mathf.Abs(canvasScale) < 1e-6f) return 1f;
            return Mathf.Max(1e-3f, canvas.scaleFactor * Mathf.Abs(parent.lossyScale.x / canvasScale));
        }

        /// <summary>
        /// TILT-D17: a point is on a turned card only where the card is drawn — brought back onto the flat card, it
        /// must land inside the card rect. A neighbour's flat rect overlapping this card's visible part no longer
        /// takes its clicks. Flat: everything passes.
        /// </summary>
        public bool IsRaycastLocationValid(Vector2 sp, Camera eventCamera)
        {
            var state = _state;
            if (!state.IsTilted || !isActiveAndEnabled || _rt == null) return true;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(_rt, sp, eventCamera, out var local)) return false;
            var rect = _rt.rect;
            var rad = state.Angle * Mathf.Deg2Rad;
            if (!CarouselTiltMath.TryUnproject(local - rect.center, Mathf.Sin(rad), Mathf.Cos(rad),
                                               Mathf.Max(1e-3f, state.Distance), out var flat))
                return false;
            flat += rect.center;
            const float slack = 0.5f;
            return flat.x >= rect.xMin - slack && flat.x <= rect.xMax + slack
                && flat.y >= rect.yMin - slack && flat.y <= rect.yMax + slack;
        }
    }
}
