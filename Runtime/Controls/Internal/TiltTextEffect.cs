using System;
using TMPro;
using UnityEngine;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// The TMP side of a tilted carousel card (spec 2026-12-13-carousel-tilt §7.4). TMP ignores mesh modifiers and
    /// regenerates only when its text or layout changes, so this rewrites the text's vertex data in place and
    /// uploads it with <c>UpdateVertexData</c>: positions moved where the turned card puts them, colours multiplied
    /// by the card's brightness.
    ///
    /// <para>The base — the vertex data as TMP generated it — is taken when TMP announces a new mesh
    /// (<c>TEXT_CHANGED</c>, after the upload and after every <c>OnPreRenderText</c> handler, a disabled grey
    /// included), and only the <c>vertexCount</c> vertices of each mesh: TMP clears a sub-mesh's unused tail after
    /// its own callbacks, so a whole-array copy would bring a shortened text's old glyphs back (TILT-D15).</para>
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    internal sealed class TiltTextEffect : MonoBehaviour
    {
        private TMP_Text _text;
        private RectTransform _card;
        private CardTiltState _state = CardTiltState.Identity;

        // What the text's vertex data shows now.
        private bool _tiltShown;
        private float _shownAngle;
        private float _shownDistance;
        private Matrix4x4 _shownMatrix = Matrix4x4.identity;
        private float _dimShown = 1f;

        // The vertex data as TMP generated it: `vertexCount` entries per mesh.
        private Vector3[][] _basePos = Array.Empty<Vector3[]>();
        private Color32[][] _baseCol = Array.Empty<Color32[]>();
        private int[] _counts = Array.Empty<int>();
        private bool _hasBase;

        private Action<UnityEngine.Object> _onTextChanged;
        private bool _hooked;

        internal void Bind(RectTransform card)
        {
            _card = card;
            if (_text == null) _text = GetComponent<TMP_Text>();
        }

        internal RectTransform Card => _card;

        /// <summary>This frame's state for the card; rewrites and uploads only what changed.</summary>
        internal void Push(in CardTiltState state)
        {
            _state = state;
            if (_text == null || !isActiveAndEnabled) return;
            Sync(allowUnhook: true);
        }

        private void OnEnable()
        {
            if (!_state.IsIdentity) Hook(true);
        }

        private void OnDisable() => Hook(false);

        private void OnDestroy() => Hook(false);

        private void Hook(bool on)
        {
            if (on == _hooked) return;
            _hooked = on;
            _onTextChanged ??= OnTextChanged;
            if (on) TMPro_EventManager.TEXT_CHANGED_EVENT.Add(_onTextChanged);
            else TMPro_EventManager.TEXT_CHANGED_EVENT.Remove(_onTextChanged);
        }

        // A new mesh, already uploaded flat: it is the new base; project and dim it, and upload again (same frame).
        private void OnTextChanged(UnityEngine.Object obj)
        {
            if (!ReferenceEquals(obj, _text) || _card == null) return;
            _hasBase = Capture();
            _tiltShown = false;
            _dimShown = 1f;
            Sync(allowUnhook: false);
        }

        private void Sync(bool allowUnhook)
        {
            if (_text == null || _card == null) return;
            var state = _state;
            var flags = TMP_VertexDataUpdateFlags.None;

            if (state.IsIdentity)
            {
                if (_hasBase && _tiltShown)
                {
                    WriteBasePositions();
                    flags |= TMP_VertexDataUpdateFlags.Vertices;
                }
                if (_hasBase && _dimShown < 0.9999f)
                {
                    WriteColors(1f);
                    flags |= TMP_VertexDataUpdateFlags.Colors32;
                }
                _tiltShown = false;
                _dimShown = 1f;
                if (flags != TMP_VertexDataUpdateFlags.None) _text.UpdateVertexData(flags);
                if (allowUnhook)
                {
                    Hook(false);
                    _hasBase = false;   // what TMP generates from now on is not watched
                }
                return;
            }

            Hook(true);
            // Nothing has touched the vertex data since TMP generated it: flat texts are restored before letting go.
            if (!_hasBase) _hasBase = Capture();
            if (!_hasBase) return;   // never generated yet: TEXT_CHANGED brings the first mesh

            if (state.IsTilted)
            {
                if (TiltSpace.TryToCard(transform, _card, out var m)
                    && (!_tiltShown || Mathf.Abs(state.Angle - _shownAngle) > 1e-4f
                        || Mathf.Abs(state.Distance - _shownDistance) > 1e-3f || !TiltSpace.Same(m, _shownMatrix))
                    && WritePositions(state, m))
                {
                    _tiltShown = true;
                    _shownAngle = state.Angle;
                    _shownDistance = state.Distance;
                    _shownMatrix = m;
                    flags |= TMP_VertexDataUpdateFlags.Vertices;
                }
            }
            else if (_tiltShown)
            {
                WriteBasePositions();
                _tiltShown = false;
                flags |= TMP_VertexDataUpdateFlags.Vertices;
            }

            if (Mathf.Abs(state.Dim - _dimShown) > 1e-4f)
            {
                WriteColors(state.Dim);
                _dimShown = state.Dim;
                flags |= TMP_VertexDataUpdateFlags.Colors32;
            }
            if (flags != TMP_VertexDataUpdateFlags.None) _text.UpdateVertexData(flags);
        }

        private bool Capture()
        {
            var info = _text != null ? _text.textInfo : null;
            if (info?.meshInfo == null) return false;
            var n = Mathf.Min(info.materialCount, info.meshInfo.Length);
            if (_counts.Length < n)
            {
                Array.Resize(ref _basePos, n);
                Array.Resize(ref _baseCol, n);
                Array.Resize(ref _counts, n);
            }
            for (var m = 0; m < _counts.Length; m++) _counts[m] = 0;
            for (var m = 0; m < n; m++)
            {
                var mesh = info.meshInfo[m];
                if (mesh.vertices == null || mesh.colors32 == null) continue;
                var count = Mathf.Min(mesh.vertexCount, Mathf.Min(mesh.vertices.Length, mesh.colors32.Length));
                if (count <= 0) continue;
                if (_basePos[m] == null || _basePos[m].Length < count)
                {
                    var size = Mathf.NextPowerOfTwo(count);
                    _basePos[m] = new Vector3[size];
                    _baseCol[m] = new Color32[size];
                }
                Array.Copy(mesh.vertices, _basePos[m], count);
                Array.Copy(mesh.colors32, _baseCol[m], count);
                _counts[m] = count;
            }
            return true;
        }

        private bool WritePositions(in CardTiltState state, in Matrix4x4 toCard)
        {
            if (!TiltSpace.TryInvert(toCard, out var toLocal)) return false;
            var rad = state.Angle * Mathf.Deg2Rad;
            var sin = Mathf.Sin(rad);
            var cos = Mathf.Cos(rad);
            var d = Mathf.Max(1e-3f, state.Distance);
            var centre = _card.rect.center;
            var info = _text.textInfo;
            var n = Mathf.Min(_counts.Length, Mathf.Min(info.materialCount, info.meshInfo.Length));
            for (var m = 0; m < n; m++)
            {
                var dst = info.meshInfo[m].vertices;
                var src = _basePos[m];
                if (dst == null || src == null) continue;
                var count = Mathf.Min(_counts[m], dst.Length);
                for (var i = 0; i < count; i++)
                {
                    var q = TiltSpace.Project(TiltSpace.Apply(toCard, src[i]), centre, sin, cos, d);
                    var local = TiltSpace.Apply(toLocal, q);
                    dst[i] = new Vector3(local.x, local.y, src[i].z);
                }
            }
            return true;
        }

        private void WriteBasePositions()
        {
            var info = _text.textInfo;
            var n = Mathf.Min(_counts.Length, Mathf.Min(info.materialCount, info.meshInfo.Length));
            for (var m = 0; m < n; m++)
            {
                var dst = info.meshInfo[m].vertices;
                if (dst == null || _basePos[m] == null) continue;
                Array.Copy(_basePos[m], dst, Mathf.Min(_counts[m], dst.Length));
            }
        }

        private void WriteColors(float dim)
        {
            var info = _text.textInfo;
            var n = Mathf.Min(_counts.Length, Mathf.Min(info.materialCount, info.meshInfo.Length));
            for (var m = 0; m < n; m++)
            {
                var dst = info.meshInfo[m].colors32;
                var src = _baseCol[m];
                if (dst == null || src == null) continue;
                var count = Mathf.Min(_counts[m], dst.Length);
                if (dim >= 0.9999f)
                {
                    Array.Copy(src, dst, count);
                    continue;
                }
                for (var i = 0; i < count; i++) dst[i] = TiltSpace.Dim(src[i], dim);
            }
        }
    }
}
