using System.Text.RegularExpressions;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Image = PromptUGUI.Controls.Image;
using RawImage = PromptUGUI.Controls.RawImage;
using UnityImage = UnityEngine.UI.Image;
using UnityRawImage = UnityEngine.UI.RawImage;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// The picture itself (spec 2026-12-12-drag-ghost §5.2): which node it is copied from, what is copied, where it lives,
    /// how big it is. Built straight through <see cref="DragGhost.Resolve"/> / <see cref="DragGhost.Create"/>.
    /// </summary>
    public class DragGhostPictureTests : DragDropTestBase
    {
        private Texture2D _tex;
        private Sprite _sprite;

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            _tex = new Texture2D(8, 8);
            _sprite = Sprite.Create(_tex, new Rect(0, 0, 8, 8), new Vector2(0.5f, 0.5f));
            UI.SpriteResolver = _ => _sprite;   // every <Icon name> resolves
        }

        [TearDown]
        public override void TearDown()
        {
            DragGhost.DestroyAll();
            base.TearDown();
            Object.DestroyImmediate(_sprite);
            Object.DestroyImmediate(_tex);
        }

        private static string Card(string iconAttrs = "", string cardAttrs = "") =>
            $"<Frame id='card' anchor='top-left' size='100x100' margin='10,_,_,10' drag='item' dragGhost='icon' {cardAttrs}>" +
            $"  <Image id='icon' anchor='top-left' size='40x40' margin='5,_,_,5' {iconAttrs}>" +
            "    <Frame id='badge' anchor='top-left' size='10x10' color='#ffffff'/>" +
            "  </Image>" +
            "</Frame>";

        private static Graphic GraphicOf(IControl c) => c.GameObject.GetComponent<Graphic>();

        private DragGhost Make(PromptUGUI.Application.Screen s, string sourceId = "card")
        {
            var source = s.Get<Control>(sourceId);
            var picture = DragGhost.Resolve(source, out var why);
            Assert.IsNotNull(picture, why);
            return DragGhost.Create(source, picture, touch: false);
        }

        // ───── where it lives ─────

        [Test]
        public void The_picture_is_a_new_image_under_the_screen_root_with_its_own_lift_layer()
        {
            var s = Open(Card());
            ((UnityImage)GraphicOf(s.Get<Image>("icon"))).sprite = _sprite;

            var ghost = Make(s);

            var root = LiftLayer.RootOf(Host(s.Get<Frame>("card")));
            Assert.AreSame(root.transform, ghost.Rt.parent, "under the source Screen's root canvas");
            var canvas = ghost.Rt.GetComponent<Canvas>();
            Assert.IsNotNull(canvas);
            Assert.IsTrue(canvas.overrideSorting);
            Assert.AreEqual(UI.Drag.SortingOrder, canvas.sortingOrder);
            Assert.IsNull(ghost.Rt.GetComponent<GraphicRaycaster>(), "the pointer goes through it");
            Assert.IsInstanceOf<FxImage>(ghost.Graphic);
            Assert.AreSame(_sprite, ((UnityImage)ghost.Graphic).sprite);
            Assert.IsFalse(ghost.Graphic.raycastTarget);
            Assert.AreEqual(0, ghost.Rt.childCount, "the node's children are not copied");
            Assert.IsNull(ghost.Rt.GetComponent<DragSource>());
        }

        [Test]
        public void The_original_is_left_alone()
        {
            var s = Open(Card());
            var icon = s.Get<Image>("icon");
            var before = Host(icon).anchoredPosition;

            Make(s);

            Assert.AreEqual(before, Host(icon).anchoredPosition);
            Assert.IsTrue(icon.GameObject.activeInHierarchy);
            Assert.IsNotNull(s.Get<Frame>("badge"));
        }

        // ───── what is copied ─────

        [Test]
        public void An_images_own_state_is_copied()
        {
            var s = Open(Card("color='#ff0000'"));
            var img = (UnityImage)GraphicOf(s.Get<Image>("icon"));
            img.sprite = _sprite;
            img.type = UnityImage.Type.Filled;
            img.fillMethod = UnityImage.FillMethod.Radial360;
            img.fillAmount = 0.3f;
            img.fillClockwise = false;
            img.fillOrigin = 2;
            img.preserveAspect = true;
            img.pixelsPerUnitMultiplier = 2f;

            var copy = (UnityImage)Make(s).Graphic;

            Assert.AreEqual(img.color, copy.color);
            Assert.AreEqual(UnityImage.Type.Filled, copy.type);
            Assert.AreEqual(UnityImage.FillMethod.Radial360, copy.fillMethod);
            Assert.AreEqual(0.3f, copy.fillAmount, 1e-5f);
            Assert.IsFalse(copy.fillClockwise);
            Assert.AreEqual(2, copy.fillOrigin);
            Assert.IsTrue(copy.preserveAspect);
            Assert.AreEqual(2f, copy.pixelsPerUnitMultiplier);
        }

        [Test]
        public void Fx_rotation_flip_and_gradient_are_copied()
        {
            var s = Open(Card("blur='2' glow='3' glowColor='#00ff00' intensity='1.5' grayscale='true' tint='linear' " +
                              "rotation='90' flip='x' color='#ff0000, #0000ff'"));
            var fx = (FxImage)GraphicOf(s.Get<Image>("icon"));
            fx.sprite = _sprite;
            ImageFxApplier.Flush(fx);   // what a sprite arriving does (RefreshDerived)

            var copy = (FxImage)Make(s).Graphic;

            Assert.AreEqual(fx.Blur, copy.Blur);
            Assert.AreEqual(fx.Glow, copy.Glow);
            Assert.AreEqual(fx.Intensity, copy.Intensity);
            Assert.IsTrue(copy.Grayscale);
            Assert.IsTrue(copy.TintLinear);
            Assert.IsTrue(copy.HasKeyForTests, "its own material, from the cache");
            Assert.AreEqual(fx.KeyForTests, copy.KeyForTests, "the same look, glow colour included");
            var turn = copy.GetComponent<RotateFlipEffect>();
            Assert.IsNotNull(turn);
            Assert.IsTrue(turn.enabled);
            Assert.AreEqual(90f, turn.Rotation);
            Assert.IsTrue(turn.FlipX);
            Assert.IsFalse(turn.FlipY);
            var ramp = copy.GetComponent<GradientTint>();
            Assert.IsNotNull(ramp);
            Assert.IsTrue(ramp.enabled);
            Assert.AreEqual(fx.GetComponent<GradientTint>().StartColor, ramp.StartColor);
            Assert.AreEqual(fx.GetComponent<GradientTint>().EndColor, ramp.EndColor);
            var effects = copy.GetComponents<BaseMeshEffect>();
            Assert.IsInstanceOf<RotateFlipEffect>(effects[0], "turned before it is tinted, as on the original");
        }

        [Test]
        public void A_state_modulate_is_not_copied()
        {
            var s = Open(Card());
            var img = GraphicOf(s.Get<Image>("icon"));
            CanvasTint.Set(img, new Color(0.5f, 0.5f, 0.5f, 1f));   // a pressed Btn darkening what is inside it

            var copy = Make(s).Graphic;

            Assert.AreEqual(Color.white, copy.canvasRenderer.GetColor());
        }

        [Test]
        public void The_nodes_own_alpha_is_copied_not_its_ancestors()
        {
            var s = Open(Card());
            s.Get<Image>("icon").GameObject.AddComponent<CanvasGroup>().alpha = 0.5f;
            s.Get<Frame>("card").GameObject.AddComponent<CanvasGroup>().alpha = 0.25f;

            var ghost = Make(s);

            Assert.AreEqual(0.5f, ghost.Rt.GetComponent<CanvasGroup>().alpha, 1e-5f);
        }

        [Test]
        public void A_raw_image_copies_its_texture_uv_rect_and_colour()
        {
            var s = Open("<Frame id='card' anchor='top-left' size='100x100' drag='item' dragGhost='face'>" +
                         "  <RawImage id='face' anchor='top-left' size='40x40' color='#00ff00'/>" +
                         "</Frame>");
            var raw = (UnityRawImage)GraphicOf(s.Get<RawImage>("face"));
            raw.texture = _tex;
            raw.uvRect = new Rect(0.25f, 0.25f, 0.5f, 0.5f);

            var copy = Make(s).Graphic;

            Assert.IsInstanceOf<UnityRawImage>(copy);
            Assert.AreSame(_tex, ((UnityRawImage)copy).texture);
            Assert.AreEqual(new Rect(0.25f, 0.25f, 0.5f, 0.5f), ((UnityRawImage)copy).uvRect);
            Assert.AreEqual(raw.color, copy.color);
        }

        [Test]
        public void An_icon_copies_too()
        {
            var s = Open("<Frame id='card' anchor='top-left' size='100x100' drag='item' dragGhost='star'>" +
                         "  <Icon id='star' name='ui:star' anchor='top-left' size='40x40'/>" +
                         "</Frame>");
            ((UnityImage)GraphicOf(s.Get<Icon>("star"))).sprite = _sprite;

            var copy = (UnityImage)Make(s).Graphic;

            Assert.IsInstanceOf<FxImage>(copy);
            Assert.AreSame(_sprite, copy.sprite);
            Assert.IsTrue(copy.preserveAspect);
        }

        // ───── how big ─────

        [Test]
        public void Its_size_on_screen_is_the_nodes_ancestor_scale_included()
        {
            var s = Open("<Frame anchor='top-left' size='300x300' scale='0.5'>" + Card() + "</Frame>");
            var icon = s.Get<Image>("icon");

            var ghost = Make(s);

            var want = LiftLayer.ScreenRect(Host(icon), null).size;
            var got = LiftLayer.ScreenRect(ghost.Rt, null).size;
            Assert.AreEqual(want.x, got.x, 0.01f);
            Assert.AreEqual(want.y, got.y, 0.01f);
            Assert.AreEqual(new Vector2(40f, 40f), ghost.Rt.sizeDelta, "the rect stays the node's; the scale does the rest");
        }

        [Test]
        public void A_ghost_size_fits_the_picture_into_the_box_uniformly()
        {
            var s = Open(Card(cardAttrs: "dragGhostSize='80x60'"));
            var ghost = Make(s);

            ghost.Follow(new Vector2(300f, 300f), 0f);

            Assert.AreEqual(1.5f, ghost.Rt.localScale.x, 1e-4f, "min(80 / 40, 60 / 40)");
            Assert.AreEqual(1.5f, ghost.Rt.localScale.y, 1e-4f);
        }

        // ───── which node ─────

        [Test]
        public void The_node_is_found_inside_the_source_the_source_itself_and_a_template_instance_included()
        {
            var s = Open("<Icon id='gem' name='ui:gem' anchor='top-left' size='40x40' drag='item' dragGhost='gem'/>" +
                         "<Cell id='cell' anchor='top-left' size='60x60' margin='_,_,_,100' drag='item' dragGhost='icon'/>",
                "<Template name='Cell'><Frame><Frame><Image id='icon' anchor='stretch'/></Frame></Frame></Template>");

            Assert.AreSame(GraphicOf(s.Get<Icon>("gem")), DragGhost.Resolve(s.Get<Control>("gem"), out _));
            Assert.IsNotNull(DragGhost.Resolve(s.Get<Control>("cell"), out var why), why);
        }

        [Test]
        public void A_node_that_cannot_be_the_picture_says_why()
        {
            var s = Open("<Frame id='a' anchor='top-left' size='50x50' drag='item' dragGhost='nope'/>" +
                         "<Frame id='b' anchor='top-left' size='50x50' drag='item' dragGhost='bg'>" +
                         "  <Frame id='bg' anchor='stretch' color='#333333'/></Frame>" +
                         "<Frame id='c' anchor='top-left' size='50x50' drag='item' dragGhost='pic'>" +
                         "  <Image id='pic' anchor='stretch' hidden='true'/></Frame>" +
                         "<Frame id='d' anchor='top-left' size='50x50' drag='item'/>");

            Assert.IsNull(DragGhost.Resolve(s.Get<Control>("a"), out var a));
            StringAssert.Contains("no node", a);
            Assert.IsNull(DragGhost.Resolve(s.Get<Control>("b"), out var b));
            StringAssert.Contains("<Image>", b);
            Assert.IsNull(DragGhost.Resolve(s.Get<Control>("c"), out var c));
            StringAssert.Contains("not showing", c);
            Assert.IsNull(DragGhost.Resolve(s.Get<Control>("d"), out var d), "no dragGhost at all");
            Assert.IsNull(d);
        }
    }

    /// <summary>
    /// The session with a picture (spec 2026-12-12-drag-ghost §5.1, §5.3): the source stays where it is and still shows it
    /// is lifted; the picture follows — centred on a mouse, above a finger — and the drop is judged where the picture is.
    /// </summary>
    public class DragGhostSessionTests : DragDropTestBase
    {
        private Texture2D _tex;
        private Sprite _sprite;
        private Vector2? _hitAt;

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            _tex = new Texture2D(8, 8);
            _sprite = Sprite.Create(_tex, new Rect(0, 0, 8, 8), new Vector2(0.5f, 0.5f));
            UI.SpriteResolver = _ => _sprite;
            DragGhost.DpiForTests = 254f;   // 5mm = 50 px
            _hitAt = null;
        }

        [TearDown]
        public override void TearDown()
        {
            DragGhost.DestroyAll();
            DragGhost.DpiForTests = 0f;
            DragGhost.MotionForTests = null;
            base.TearDown();
            Object.DestroyImmediate(_sprite);
            Object.DestroyImmediate(_tex);
        }

        // A card whose icon is the picture, and a slot that takes it.
        private const string Board =
            "<Frame id='card' anchor='top-left' size='100x100' margin='20,_,_,20' drag='item' dragGhost='icon'>" +
            "  <Show on='lift'><Frame id='ring' anchor='stretch' color='#ffffff'/></Show>" +
            "  <Image id='icon' anchor='top-left' size='40x40' margin='10,_,_,10'/>" +
            "</Frame>" +
            "<Frame id='slot' anchor='top-left' size='100x100' margin='20,_,_,300' drop='item'/>";

        /// <summary>Geometric hits, remembering the point each one was asked about.</summary>
        private void UseRecordedHits()
        {
            UseGeometricHits();
            var pick = DragSession.HitTestForTests;
            DragSession.HitTestForTests = p =>
            {
                _hitAt = p;
                return pick(p);
            };
        }

        private static PointerEventData Touch(IControl c)
        {
            var src = SourceOf(c);
            var e = Press(src, ScreenOf(c), pointerId: 0);
            Begin(src, e);
            return e;
        }

        [Test]
        public void Lifting_leaves_the_source_where_it_is_and_a_picture_follows()
        {
            var s = Open(Board);
            var card = s.Get<Frame>("card");
            var at = Host(card).anchoredPosition;

            Lift(card);

            Assert.IsTrue(UI.Drag.IsDragging);
            Assert.IsNotNull(DragSession.Ghost);
            Assert.AreEqual(1, DragGhost.LiveCount);
            Assert.AreEqual(at, Host(card).anchoredPosition, "it stays");
            Assert.AreEqual(Vector3.one, Host(card).localScale, "no default 1.03 look");
            Assert.IsNull(LiftCanvasOf(card), "not lifted out of its Screen");
        }

        [Test]
        public void In_a_layout_group_it_keeps_its_place()
        {
            var s = Open("<VStack anchor='top-left' size='120x300'>" +
                         "  <Frame id='card' height='100' drag='item' dragGhost='icon'>" +
                         "    <Image id='icon' anchor='top-left' size='40x40'/></Frame>" +
                         "  <Frame id='next' height='50'/>" +
                         "</VStack>");
            var card = s.Get<Frame>("card");
            var next = Host(s.Get<Frame>("next")).anchoredPosition;

            Lift(card);

            Assert.IsNull(Placeholder(card));
            var le = Host(card).GetComponent<LayoutElement>();
            Assert.IsTrue(le == null || !le.ignoreLayout, "still in the flow");
            Assert.AreEqual(next, Host(s.Get<Frame>("next")).anchoredPosition);
        }

        [Test]
        public void The_lift_hooks_still_fire()
        {
            var s = Open(Board);
            var ring = s.Get<Frame>("ring");
            Assert.IsFalse(ring.GameObject.activeInHierarchy);

            Lift(s.Get<Frame>("card"));

            Assert.IsTrue(ring.GameObject.activeInHierarchy, "the source shows it is being dragged");
        }

        [Test]
        public void A_mouse_carries_the_picture_centred_on_the_pointer()
        {
            var s = Open(Board);
            UseRecordedHits();
            var card = s.Get<Frame>("card");
            var e = Lift(card);
            var to = ScreenOf(card) + new Vector2(150f, -40f);

            Move(SourceOf(card), e, to);
            Tick();

            var at = DragSession.Ghost.ScreenRect().center;
            Assert.AreEqual(to.x, at.x, 0.5f);
            Assert.AreEqual(to.y, at.y, 0.5f);
            Assert.AreEqual(to, _hitAt);
            Assert.AreEqual(to, UI.Drag.Current.ScreenPosition);
        }

        [Test]
        public void A_finger_carries_it_above_and_the_drop_is_judged_there()
        {
            var s = Open(Board);
            UseRecordedHits();
            var card = s.Get<Frame>("card");
            var e = Touch(card);
            Assert.IsTrue(UI.Drag.IsDragging, "not in a scroller: a finger lifts at once");
            var finger = new Vector2(ScreenOf(card).x + 100f, 300f);

            Move(SourceOf(card), e, finger);
            Tick();

            var rect = DragSession.Ghost.ScreenRect();
            var above = rect.height / 2f + 50f;   // half the picture, and 5mm at 254 dpi
            Assert.AreEqual(finger.x, rect.center.x, 0.5f);
            Assert.AreEqual(finger.y + above, rect.center.y, 0.5f);
            Assert.IsTrue(_hitAt.HasValue);
            Assert.AreEqual(finger.y + above, _hitAt.Value.y, 0.5f, "judged where the picture is");
            Assert.AreEqual(_hitAt.Value, UI.Drag.Current.ScreenPosition);
        }

        [Test]
        public void Near_the_bottom_edge_the_picture_comes_down_to_the_finger()
        {
            var s = Open(Board);
            UseRecordedHits();
            var card = s.Get<Frame>("card");
            var e = Touch(card);

            Move(SourceOf(card), e, new Vector2(200f, 30f));
            Tick();
            Assert.AreEqual(60f, _hitAt.Value.y, 0.5f, "never further above than the finger is above the edge");

            Move(SourceOf(card), e, new Vector2(200f, 0f));
            Tick();
            Assert.AreEqual(0f, _hitAt.Value.y, 0.5f, "a target on the very edge is under the finger");
        }

        [Test]
        public void The_target_under_the_picture_is_hovered_not_the_one_under_the_finger()
        {
            var s = Open(Board);
            UseRecordedHits();
            var card = s.Get<Frame>("card");
            var slot = s.Get<Frame>("slot");
            var e = Touch(card);
            var above = DragSession.Ghost.ScreenRect().height / 2f + 50f;

            Move(SourceOf(card), e, ScreenOf(slot) - new Vector2(0f, above));
            Tick();

            Assert.AreSame(slot, UI.Drag.Current.Target, "the picture is on the slot, the finger below it");
        }

        [Test]
        public void A_ghost_that_cannot_be_used_warns_once_and_the_source_is_carried()
        {
            LogAssert.Expect(LogType.Warning, new Regex(@"PUI-DRAG-GHOST-ID.*dragGhost='nope'"));
            var s = Open("<Frame id='card' anchor='top-left' size='100x100' drag='item' dragGhost='nope'/>");
            var card = s.Get<Frame>("card");

            var e = Lift(card);

            Assert.IsNotNull(LiftCanvasOf(card), "carried, as without dragGhost");
            Assert.IsNull(DragSession.Ghost);
            End(SourceOf(card), e);

            Lift(card);
            LogAssert.NoUnexpectedReceived();
        }
    }
}
