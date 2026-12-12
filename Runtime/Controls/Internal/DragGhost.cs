using System;
using System.Collections.Generic;
using LitMotion;
using PromptUGUI.Application;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.UI;
using UnityImage = UnityEngine.UI.Image;
using UnityRawImage = UnityEngine.UI.RawImage;

namespace PromptUGUI.Controls.Internal
{
    /// <summary>
    /// The picture that follows the pointer while a drag source stays where it is (spec 2026-12-12-drag-ghost): a new image
    /// showing what one <c>&lt;Image&gt;</c> / <c>&lt;Icon&gt;</c> / <c>&lt;RawImage&gt;</c> of the source showed when it was
    /// lifted. Not a clone — the library's graphics keep their look in non-serialized fields (2026-11-16 P1) — but the
    /// picture's displayed state copied field by field onto fresh components; nothing with logic comes along.
    ///
    /// <para>It lives under the source Screen's root canvas (its scale factor, camera and shader channels), lifted over every
    /// Screen by a canvas of its own with no raycaster: the pointer goes through it. Its size is a uniform scale over the
    /// node's own rect, so nine-slice borders and glow radii scale with it — it is a picture.</para>
    ///
    /// <para>It outlives its session: a landing or a fade plays after the drag has ended, and a new drag may start meanwhile.
    /// Each picture owns its tweens and destroys itself; <see cref="DestroyAll"/> is the reset.</para>
    /// </summary>
    [NoAutoStaticsCleanup]
    internal sealed class DragGhost
    {
        /// <summary>How far above a finger the picture's lower edge sits (spec §5.3).</summary>
        internal const float GapMm = 5f;

        /// <summary><c>Screen.dpi</c> when the platform cannot tell.</summary>
        internal const float FallbackDpi = 160f;

        /// <summary>The appearance: from the node to the pointer (spec §5.3, GH-D6).</summary>
        internal const float AppearSeconds = 0.12f;

        /// <summary>Tests: stands in for <c>Screen.dpi</c> when positive.</summary>
        internal static float DpiForTests;

        /// <summary>Tests: every motion asked of a picture and the rect, in screen pixels, the picture ends it at — <c>park</c>,
        /// <c>fly</c> (then gone), <c>fade</c> (where it is, then gone). EditMode lands them all at once.</summary>
        internal static Action<string, Rect> MotionForTests;

        private static readonly List<DragGhost> s_live = new();

        /// <summary>Pictures not gone yet: following, parked, flying or fading.</summary>
        internal static int LiveCount => s_live.Count;

        internal readonly RectTransform Rt;
        internal readonly Graphic Graphic;

        private readonly RectTransform _space;   // the source Screen's root canvas
        private readonly Camera _cam;
        private readonly CanvasGroup _group;
        private readonly Vector2 _size;          // the node's rect, which the picture keeps
        private readonly bool _touch;
        private readonly float _pixelsPerUnit;   // screen pixels per unit of _space
        private readonly float _startScale;
        private readonly Vector2 _startAt;
        private readonly float _scale;           // the size it follows at
        private float _appear;                   // 0 → 1
        private MotionHandle _move;
        private MotionHandle _resize;
        private MotionHandle _fade;

        /// <summary>Where the drop is judged, in screen pixels: the picture's centre once it has caught up (spec §5.3).</summary>
        internal Vector2 HitPoint { get; private set; }

        /// <summary>Landed or faded: destroyed, nothing more to do with it.</summary>
        internal bool Gone { get; private set; }

        /// <summary>
        /// The picture <paramref name="source"/>'s <c>dragGhost</c> names, if it can be one (spec §5.1): an <c>&lt;Image&gt;</c>,
        /// <c>&lt;Icon&gt;</c> or <c>&lt;RawImage&gt;</c> inside the source — or the source itself — that is showing. Otherwise
        /// null and <paramref name="why"/>; null with no reason when the source has no <c>dragGhost</c>.
        /// </summary>
        internal static Graphic Resolve(Control source, out string why)
        {
            why = null;
            var id = source?.DragGhost;
            if (id == null) return null;
            var node = source.Id == id ? source : ReorderDriver.FindHandle(source, id);
            if (node == null)
            {
                why = "no node with that id inside the drag source";
                return null;
            }
            if (node is not (PromptUGUI.Controls.Image or Icon or PromptUGUI.Controls.RawImage))
            {
                why = $"'{id}' is not an <Image>, an <Icon> or a <RawImage>";
                return null;
            }
            var go = node.GameObject;
            var picture = go != null ? go.GetComponent<Graphic>() : null;
            if (picture == null || !picture.isActiveAndEnabled || LiftLayer.RootOf(picture.transform) == null)
            {
                why = $"'{id}' is not showing";
                return null;
            }
            return picture;
        }

        /// <summary>
        /// A picture of <paramref name="picture"/> where it is now, at its size on screen; <see cref="Follow"/> takes it to the
        /// pointer. <paramref name="touch"/>: it goes above the finger.
        /// </summary>
        internal static DragGhost Create(Control source, Graphic picture, bool touch)
        {
            if (source == null || picture == null) return null;
            var root = LiftLayer.RootOf(picture.transform);
            return root != null ? new DragGhost(source, picture, root, touch) : null;
        }

        private DragGhost(Control source, Graphic picture, Canvas root, bool touch)
        {
            _space = (RectTransform)root.transform;
            _cam = root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera;
            _touch = touch;
            var node = picture.rectTransform;
            _size = node.rect.size;

            var go = new GameObject("DragGhost", typeof(RectTransform)) { layer = picture.gameObject.layer };
            Rt = (RectTransform)go.transform;
            Rt.SetParent(_space, false);
            Rt.SetAsLastSibling();
            Rt.anchorMin = Rt.anchorMax = Rt.pivot = new Vector2(0.5f, 0.5f);
            Rt.sizeDelta = _size;
            go.AddComponent<LayoutElement>().ignoreLayout = true;   // a root with a layout group must not place it
            // Its own canvas before its graphic: over every Screen, out of every mask, no raycaster (spec §5.2).
            LiftLayer.Raise(Rt, UI.Drag.SortingOrder);
            _group = go.AddComponent<CanvasGroup>();
            _group.blocksRaycasts = false;
            _group.interactable = false;
            var own = picture.GetComponent<CanvasGroup>();
            _group.alpha = own != null ? own.alpha : 1f;
            Graphic = Copy(picture, go);

            _pixelsPerUnit = PixelsPerUnit(_space, _cam);
            var rootScale = Mathf.Abs(_space.lossyScale.x);
            _startScale = rootScale > 0f ? Mathf.Abs(node.lossyScale.x) / rootScale : 1f;
            var box = source.DragGhostSize;
            _scale = box.HasValue && _size.x > 0f && _size.y > 0f
                ? Mathf.Min(box.Value.x / _size.x, box.Value.y / _size.y)
                : _startScale;
            _startAt = (Vector2)_space.InverseTransformPoint(node.TransformPoint(node.rect.center)) - _space.rect.center;
            Rt.anchoredPosition = _startAt;
            Rt.localScale = new Vector3(_startScale, _startScale, 1f);
            _appear = UnityEngine.Application.isPlaying && source.DragDuration > 0f ? 0f : 1f;
            HitPoint = LiftLayer.ScreenRect(node, LiftLayer.CameraOf(node)).center;
            s_live.Add(this);
        }

        /// <summary>
        /// The picture's displayed state onto fresh components (spec §5.2): what an image shows and how, the fx look (its
        /// own material, from the cache), the rotation / flip before the gradient — mesh effects run in the order they were
        /// added. Not the <c>CanvasRenderer</c> colour: the <c>*Modulate</c> of a pressed button is no part of the picture.
        /// </summary>
        private static Graphic Copy(Graphic picture, GameObject go)
        {
            Graphic copy;
            if (picture is UnityImage img)
            {
                var dst = img is FxImage ? go.AddComponent<FxImage>() : go.AddComponent<UnityImage>();
                dst.sprite = img.overrideSprite;   // what it shows, a swapped-in sprite included
                dst.type = img.type;
                dst.preserveAspect = img.preserveAspect;
                dst.fillCenter = img.fillCenter;
                dst.fillMethod = img.fillMethod;
                dst.fillAmount = img.fillAmount;
                dst.fillClockwise = img.fillClockwise;
                dst.fillOrigin = img.fillOrigin;
                dst.pixelsPerUnitMultiplier = img.pixelsPerUnitMultiplier;
                dst.useSpriteMesh = img.useSpriteMesh;
                copy = dst;
            }
            else if (picture is UnityRawImage raw)
            {
                var dst = go.AddComponent<UnityRawImage>();
                dst.texture = raw.texture;
                dst.uvRect = raw.uvRect;
                copy = dst;
            }
            else
            {
                return null;
            }
            copy.color = picture.color;
            copy.raycastTarget = false;
            if (picture is FxImage fx) ((FxImage)copy).CopyLookFrom(fx);
            else if (picture.material != picture.defaultMaterial) copy.material = picture.material;   // a shared tint material

            var turn = picture.GetComponent<RotateFlipEffect>();
            if (turn != null && turn.enabled)
            {
                var t = go.AddComponent<RotateFlipEffect>();
                t.Rotation = turn.Rotation;
                t.FlipX = turn.FlipX;
                t.FlipY = turn.FlipY;
            }
            var ramp = picture.GetComponent<GradientTint>();
            if (ramp != null && ramp.enabled) go.AddComponent<GradientTint>().Set(ramp.Spec);
            return copy;
        }

        /// <summary>
        /// Follows <paramref name="pointer"/> (screen pixels): centred on a mouse, above a finger (spec §5.3). The hit point is
        /// where it is going, from the first frame; <paramref name="dt"/> moves the appearance on (0 between frames).
        /// </summary>
        internal void Follow(Vector2 pointer, float dt)
        {
            if (Gone) return;
            HitPoint = _touch ? pointer + new Vector2(0f, Lift(pointer.y)) : pointer;
            if (Rt == null || !TryLocal(HitPoint, out var target)) return;
            if (_appear < 1f) _appear = Mathf.Min(1f, _appear + Mathf.Max(0f, dt) / AppearSeconds);
            var t = 1f - Mathf.Pow(1f - _appear, 3f);   // OutCubic
            Rt.anchoredPosition = Vector2.LerpUnclamped(_startAt, target, t);
            var s = Mathf.LerpUnclamped(_startScale, _scale, t);
            Rt.localScale = new Vector3(s, s, 1f);
        }

        /// <summary>
        /// How far above a finger the centre goes: half the picture and 5mm — never more than the finger is above the
        /// screen's bottom edge, so a target down there can still be reached (spec §5.3, G3).
        /// </summary>
        private float Lift(float fingerY)
        {
            var dpi = DpiForTests > 0f ? DpiForTests : UnityEngine.Screen.dpi > 0f ? UnityEngine.Screen.dpi : FallbackDpi;
            var half = _size.y * _scale * 0.5f * _pixelsPerUnit;
            return Mathf.Min(half + GapMm / 25.4f * dpi, Mathf.Max(0f, fingerY));
        }

        /// <summary>Its bounds now, in screen pixels.</summary>
        internal Rect ScreenRect() => Rt != null ? LiftLayer.ScreenRect(Rt, _cam) : default;

        /// <summary>Waits over <paramref name="target"/>'s centre (spec §5.5); it keeps its size.</summary>
        internal void Park(Rect target, float duration)
        {
            if (Gone) return;
            EndAppear();
            if (MotionForTests != null)
            {
                var size = ScreenRect().size;
                MotionForTests("park", new Rect(target.center - size / 2f, size));
            }
            if (Rt == null || !TryLocal(target.center, out var to)) return;
            Stop();
            if (duration <= 0f || !UnityEngine.Application.isPlaying)
            {
                Rt.anchoredPosition = to;
                return;
            }
            _move = LMotion.Create(Rt.anchoredPosition, to, duration)
                .WithEase(Ease.OutCubic)
                .WithScheduler(MotionScheduler.UpdateIgnoreTimeScale)
                .Bind(Rt, static (v, r) => { if (r != null) r.anchoredPosition = v; });
        }

        /// <summary>
        /// Lands in <paramref name="destination"/> (screen pixels) and is gone (spec §5.4), fitted into it: grown as well when
        /// <paramref name="mayGrow"/> (the control that shows what was dropped), never past its size on screen now otherwise
        /// (a whole panel as the target).
        /// </summary>
        internal void FlyInto(Rect destination, bool mayGrow, float duration)
        {
            if (Gone) return;
            EndAppear();
            if (Rt == null || !TryLocal(destination.center, out var to) || _size.x <= 0f || _size.y <= 0f)
            {
                MotionForTests?.Invoke("fly", destination);
                Vanish();
                return;
            }
            var fit = Mathf.Min(destination.width / _pixelsPerUnit / _size.x, destination.height / _pixelsPerUnit / _size.y);
            var now = Rt.localScale.x;
            var scaleTo = mayGrow ? fit : Mathf.Min(fit, now);
            if (MotionForTests != null)
            {
                var size = _size * (scaleTo * _pixelsPerUnit);
                MotionForTests("fly", new Rect(destination.center - size / 2f, size));
            }
            Stop();
            if (duration <= 0f || !UnityEngine.Application.isPlaying)
            {
                Rt.anchoredPosition = to;
                Rt.localScale = new Vector3(scaleTo, scaleTo, 1f);
                Vanish();
                return;
            }
            _move = LMotion.Create(Rt.anchoredPosition, to, duration)
                .WithEase(Ease.OutCubic)
                .WithScheduler(MotionScheduler.UpdateIgnoreTimeScale)
                .WithOnComplete(Vanish)
                .Bind(Rt, static (v, r) => { if (r != null) r.anchoredPosition = v; });
            _resize = LMotion.Create(now, scaleTo, duration)
                .WithEase(Ease.OutCubic)
                .WithScheduler(MotionScheduler.UpdateIgnoreTimeScale)
                .Bind(Rt, static (v, r) => { if (r != null) r.localScale = new Vector3(v, v, 1f); });
        }

        /// <summary>Fades where it is and is gone (spec §5.4: not taken, rejected, cancelled) — it never flies back.</summary>
        internal void FadeOut(float duration)
        {
            if (Gone) return;
            MotionForTests?.Invoke("fade", ScreenRect());
            Stop();
            if (Rt == null || _group == null || duration <= 0f || !UnityEngine.Application.isPlaying)
            {
                Vanish();
                return;
            }
            _fade = LMotion.Create(_group.alpha, 0f, duration)
                .WithScheduler(MotionScheduler.UpdateIgnoreTimeScale)
                .WithOnComplete(Vanish)
                .Bind(_group, static (v, g) => { if (g != null) g.alpha = v; });
        }

        /// <summary>Every picture not gone yet goes now — a test's reset.</summary>
        internal static void DestroyAll()
        {
            for (var i = s_live.Count - 1; i >= 0; i--)
                if (i < s_live.Count) s_live[i].Vanish();
            s_live.Clear();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            s_live.Clear();
            DpiForTests = 0f;
            MotionForTests = null;
        }

        private void EndAppear()
        {
            if (_appear >= 1f || Rt == null) return;
            _appear = 1f;
            Rt.localScale = new Vector3(_scale, _scale, 1f);
        }

        private void Vanish()
        {
            if (Gone) return;
            Gone = true;
            Stop();
            s_live.Remove(this);
            if (Rt == null) return;
            if (UnityEngine.Application.isPlaying) UnityEngine.Object.Destroy(Rt.gameObject);
            else UnityEngine.Object.DestroyImmediate(Rt.gameObject);
        }

        private void Stop()
        {
            if (_move.IsActive()) _move.TryCancel();
            if (_resize.IsActive()) _resize.TryCancel();
            if (_fade.IsActive()) _fade.TryCancel();
        }

        private bool TryLocal(Vector2 screen, out Vector2 anchored)
        {
            anchored = default;
            if (_space == null || !RectTransformUtility.ScreenPointToLocalPointInRectangle(_space, screen, _cam, out var local))
                return false;
            anchored = local - _space.rect.center;
            return true;
        }

        private static float PixelsPerUnit(RectTransform space, Camera cam)
        {
            var a = RectTransformUtility.WorldToScreenPoint(cam, space.TransformPoint(Vector3.zero));
            var b = RectTransformUtility.WorldToScreenPoint(cam, space.TransformPoint(Vector3.up));
            var d = (b - a).magnitude;
            return d > 0f ? d : 1f;
        }
    }
}
