using System.Linq;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using PromptUGUI.Lint;
using UnityEngine;
using UnityEngine.UI;
using UnityImage = UnityEngine.UI.Image;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// M2: the same contract <see cref="ProceduralSurfaceContractTests"/> pins down for
    /// <c>&lt;Btn&gt;</c>, held for every control wired up since. Driven off
    /// <see cref="ProceduralSurfaceRules.SurfaceTags"/> so a control cannot be added to that list —
    /// which is what makes the linter stop reporting its shape attributes as ignored — without
    /// arriving here at the same time.
    ///
    /// <para>Three of them differ on purpose and are called out where it matters:
    /// <c>&lt;Slider&gt;</c> keeps <c>targetGraphic</c> on its handle (spec §13.1),
    /// <c>&lt;Progress&gt;</c> builds its layers as faces of their own (below), and
    /// <c>&lt;TabMenu&gt;</c>'s surface is its popup panel rather than the face of its handle.
    /// A fourth, <c>&lt;Cooldown&gt;</c>, is a surface from the start whenever its fill is a colour.</para>
    ///
    /// <para><c>&lt;Progress&gt;</c>'s surfaces are in face mode (spec 2026-12-16 progress-slim): the SDF panel
    /// (<c>FillSurface</c>) is a sibling of the Image it alternates with, both built the first time they draw, so the
    /// contracts about a panel inside the layer whose Image it retires do not describe it. Its own contract is pinned
    /// at the end.</para>
    /// </summary>
    public class ProceduralSurfaceRolloutTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private static string[] Tags => ProceduralSurfaceRules.SurfaceTags.OrderBy(t => t).ToArray();

        /// <summary>The controls whose surfaces are faces of their own, not backing layers under a host Image.</summary>
        private static readonly string[] FaceTags = { "Progress" };

        private static string[] HostImageTags => Tags.Where(t => !FaceTags.Contains(t)).ToArray();

        // <Collapsible> owns its own height (header + body, PUI-COLLAPSIBLE-HEIGHT) — it is the one
        // surface control an author cannot give one to, so this fixture asks for the bar's height
        // instead and lets the panel work out the rest.
        // <Scrollbar> writes its own rect from thickness (PUI-SCROLLBAR-LAYOUT-ATTR rejects size attrs).
        private static string SizeAttrsFor(string tag)
            => tag == "Collapsible" ? "width='160' headerHeight='48'"
             : tag == "Scrollbar" ? "thickness='12'"
             // Its surface is the fill (spec 2026-09-18), and a 0 % fill draws nothing by design.
             : tag == "Progress" ? "width='160' height='48' value='0.5'"
             // Same for a ready (remaining 0) cooldown.
             : tag == "Cooldown" ? "width='64' height='64' value='0.5'"
             // The panel is placed by its field (layout attributes are ignored) and stays closed here.
             : tag == "Suggestions" ? ""
             : "width='160' height='48'";

        // <Cooldown>'s COLOUR fill is the SDF surface from the start (spec 2026-10-13 §5.4): Image
        // ignores Type.Filled without a sprite, and Unity's radial fill has an aliased polygon edge
        // where the SDF sweep is anti-aliased. Only a bitmap fill gives it an Image to fall back to,
        // so the contracts about leaving procedural mode run it with one.
        private const string CooldownBitmapFill = "fill='PromptUGUI/Defaults/pugui#pugui_9slice_round'";
        private static string WithAnImageToFallBackTo(string tag) => tag == "Cooldown" ? CooldownBitmapFill : "";

        private static Control Load(string tag, string attrs)
        {
            UI.UnloadAll();
            UI.LoadDocument("t", $@"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='S'>
  <{tag} id='x' anchor='center' {SizeAttrsFor(tag)} {attrs}/>
</Screen></PromptUGUI>");
            return (Control)(object)UI.Open("S").Get<Control>("x");
        }

        private static ProceduralPanel PanelIn(Control c)
        {
            foreach (var p in c.GameObject.GetComponentsInChildren<ProceduralPanel>(true))
                if (p.gameObject.name == ProceduralSurface.NodeName || p.gameObject.name == Progress.FillSurfaceName)
                    return p;
            return null;
        }

        [Test]
        public void EveryWiredControl_IsAProceduralControl()
        {
            foreach (var tag in Tags)
                Assert.IsTrue(
                    typeof(ProceduralControl).IsAssignableFrom(UI.Registry.Resolve(tag).ControlType),
                    $"<{tag}> is listed in SurfaceTags but does not derive from ProceduralControl");
        }

        [Test]
        public void EveryWiredControl_WithoutProceduralAttrs_HasNoSurface()
        {
            foreach (var tag in Tags)
                Assert.IsNull(PanelIn(Load(tag, WithAnImageToFallBackTo(tag))),
                    $"<{tag}> must stay byte-for-byte what it was when nothing asks for a shape");
        }

        /// <summary>The exception above, pinned: a Cooldown with a colour fill is a surface with no shape attribute at all.</summary>
        [Test]
        public void Cooldown_AColourFill_IsTheSurfaceFromTheStart()
        {
            var c = Load("Cooldown", "");
            var panel = PanelIn(c);
            Assert.IsNotNull(panel, "only the SDF can sweep a colour");
            Assert.IsFalse(panel.transform.parent.GetComponent<UnityImage>().enabled);
            Assert.IsTrue(panel.IsPanelVisible);
        }

        [Test]
        public void EveryWiredControl_AttachesAndDrawsASurface()
        {
            foreach (var tag in Tags)
            {
                var panel = PanelIn(Load(tag, "radius='8' color='#3366ff'"));
                Assert.IsNotNull(panel, $"<{tag} radius='8'> should attach a surface");
                Assert.AreEqual(0, panel.transform.GetSiblingIndex(),
                    $"<{tag}>'s surface must draw under the control's own content");
                Assert.IsTrue(panel.IsPanelVisible,
                    $"<{tag}>'s surface is attached but draws nothing — the shape would be invisible");
            }
        }

        /// <summary>
        /// The surface stands in for the host Image in both roles (spec 2026-09-15 §4.2): the Image
        /// is disabled outright, and the panel takes whatever <c>raycastTarget</c> the Image had —
        /// true for a Btn's face, false for a Progress bg (PB-D16) — so no control needs a rule of
        /// its own.
        /// </summary>
        [Test]
        public void EveryWiredControl_SurfaceInheritsTheHostImagesHitRole()
        {
            foreach (var tag in HostImageTags)
            {
                var panel = PanelIn(Load(tag, "radius='8' color='#3366ff'"));
                var host = panel.transform.parent.GetComponent<UnityImage>();
                Assert.IsNotNull(host, $"<{tag}>'s surface host carries no Image");
                Assert.IsFalse(host.enabled,
                    $"<{tag}>'s retired Image still draws — an invisible quad under the SDF");
                Assert.AreEqual(host.raycastTarget, panel.raycastTarget,
                    $"<{tag}>'s surface must be hit exactly when its Image was");
            }
        }

        [Test]
        public void EveryWiredControl_LeavingProceduralMode_ReenablesTheImage()
        {
            foreach (var tag in HostImageTags)
            {
                var c = Load(tag, $"radius.mobile='8' {WithAnImageToFallBackTo(tag)}");
                UI.Variants.Set("mobile", true);
                var panel = PanelIn(c);
                var host = panel.transform.parent.GetComponent<UnityImage>();
                Assume.That(host.enabled, Is.False, $"guard: <{tag}> retired its Image");

                UI.Variants.Set("mobile", false);

                Assert.IsTrue(host.enabled, $"<{tag}>'s Image must come back when the surface stands down");
                Assert.IsFalse(panel.raycastTarget, $"<{tag}>'s hidden surface must leave the raycast list");
            }
        }

        /// <summary>
        /// An inner layer inherits the same way: a Slider's fill / handle Images are built
        /// raycast-off, so their surfaces stay off — the track is what the Slider is hit on.
        /// </summary>
        [Test]
        public void Slider_InnerSurfaces_StayClickThrough()
        {
            var s = Load("Slider", "fillRadius='4' handleRadius='pill' fillColor='#fff' handleColor='#fff'");
            var inner = s.GameObject.GetComponentsInChildren<ProceduralPanel>(true)
                .Where(p => p.gameObject.name == ProceduralSurface.NodeName
                            && p.transform.parent.name != "Background")
                .ToList();
            Assert.That(inner.Count, Is.GreaterThanOrEqualTo(1), "guard: inner surfaces attached");
            foreach (var p in inner)
                Assert.IsFalse(p.raycastTarget, $"{p.transform.parent.name}'s surface must not catch");
        }

        /// <summary>
        /// The surface goes INSIDE the layer the Image was on, so it inherits that layer's rect —
        /// a Toggle's shape covers its checkbox, not its label, and a Slider's covers its track.
        /// </summary>
        [Test]
        public void EveryWiredControl_SurfaceCoversItsHostLayerExactly()
        {
            foreach (var tag in HostImageTags)
            {
                var rt = (RectTransform)PanelIn(Load(tag, "radius='8'")).transform;
                Assert.AreEqual(Vector2.zero, rt.anchorMin, tag);
                Assert.AreEqual(Vector2.one, rt.anchorMax, tag);
                Assert.AreEqual(Vector2.zero, rt.offsetMin, tag);
                Assert.AreEqual(Vector2.zero, rt.offsetMax, tag);
                Assert.IsNotNull(rt.parent.GetComponent<UnityImage>(),
                    $"<{tag}>'s surface must sit inside the layer whose Image it replaces");
            }
        }

        /// <summary>
        /// …and still does once a layout pass has run. The anchors above are only what the surface is
        /// born with: a LayoutGroup on the host takes every child it can see for a row and rewrites
        /// its rect. <c>&lt;Collapsible&gt;</c>'s root column is one — it laid the surface out as a
        /// zero-height first row, so the panel drew nothing and its empty area stopped catching the
        /// pointer.
        /// </summary>
        [Test]
        public void EveryWiredControl_SurfaceStillCoversItsHostAfterALayoutPass()
        {
            var surface = new Vector3[4];
            var host = new Vector3[4];
            foreach (var tag in Tags)
            {
                var rt = (RectTransform)PanelIn(Load(tag, "radius='8'")).transform;
                Canvas.ForceUpdateCanvases();

                rt.GetWorldCorners(surface);
                ((RectTransform)rt.parent).GetWorldCorners(host);
                for (var i = 0; i < 4; i++)
                    Assert.That(Vector3.Distance(surface[i], host[i]), Is.LessThan(0.01f),
                        $"<{tag}>'s surface corner {i} is at {surface[i]}, its host's at {host[i]}");
            }
        }

        [Test]
        public void EveryWiredControl_RetiresTheHostImage_WithoutDestroyingIt()
        {
            foreach (var tag in HostImageTags)
            {
                var host = PanelIn(Load(tag, "radius='8'")).transform.parent.GetComponent<UnityImage>();

                Assert.IsNotNull(host, $"<{tag}>: the Image component stays — a Variant may bring it back");
                Assert.IsNull(host.sprite, $"<{tag}>: a bitmap under the SDF face is what §7 forbids");
                Assert.IsFalse(host.enabled, $"<{tag}>: the Image must stand down entirely");
            }
        }

        [Test]
        public void EveryWiredControl_RoundTripsAVariantWithoutRebuildingOrStacking()
        {
            foreach (var tag in Tags)
            {
                var c = Load(tag, $"radius.mobile='8' {WithAnImageToFallBackTo(tag)}");
                var go = c.GameObject;

                UI.Variants.Set("mobile", true);
                var panel = PanelIn(c);
                Assert.IsNotNull(panel, $"<{tag}>: the variant turns the mode on");

                UI.Variants.Set("mobile", false);
                Assert.IsFalse(panel.gameObject.activeSelf, $"<{tag}>: …and off again");

                UI.Variants.Set("mobile", true);
                Assert.AreSame(go, c.GameObject, $"<{tag}>: a variant flip must never rebuild");
                Assert.AreSame(panel, PanelIn(c), $"<{tag}>: nor re-create the surface");
                Assert.AreEqual(1, go.GetComponentsInChildren<ProceduralPanel>(true)
                        .Count(p => p.gameObject.name == panel.gameObject.name),
                    $"<{tag}>: surfaces must not stack");

                UI.Variants.Set("mobile", false);
            }
        }

        [Test]
        public void ControlsWithASelectable_MoveTargetGraphicToTheSurface()
        {
            // …except Slider, Scrollbar and TabMenu, below.
            foreach (var tag in Tags)
            {
                if (tag == "Slider" || tag == "Scrollbar" || tag == "TabMenu") continue;
                var c = Load(tag, "radius='8'");
                var selectable = c.GameObject.GetComponent<Selectable>();
                if (selectable == null) continue;   // ScrollList / Progress have none of their own

                Assert.AreSame(PanelIn(c), selectable.targetGraphic,
                    $"<{tag}>: state colours drive targetGraphic, so it has to follow the surface");
            }
        }

        /// <summary>
        /// Spec §13.1. The Slider's primary surface is the track, but the part that reacts to hover
        /// and press is the handle — moving targetGraphic to the track would make the whole groove
        /// flash, which no slider does.
        /// </summary>
        [Test]
        public void Slider_KeepsTargetGraphicOnItsHandle()
        {
            var c = Load("Slider", "radius='8'");
            var slider = c.GameObject.GetComponent<UnityEngine.UI.Slider>();

            Assert.IsNotNull(PanelIn(c), "guard: the track did go procedural");
            Assert.AreEqual("Handle", slider.targetGraphic.gameObject.name);
        }

        /// <summary>Same reasoning as the Slider: the groove is the surface, the handle is what reacts.</summary>
        [Test]
        public void Scrollbar_KeepsTargetGraphicOnItsHandle()
        {
            var c = Load("Scrollbar", "radius='8'");
            var bar = c.GameObject.GetComponent<UnityEngine.UI.Scrollbar>();

            Assert.IsNotNull(PanelIn(c), "guard: the track did go procedural");
            Assert.AreEqual("Handle", bar.targetGraphic.gameObject.name);
        }

        /// <summary>
        /// The other controls here draw one face, and the surface replaces it — so the Selectable's
        /// targetGraphic has to follow. A TabMenu draws two things in two places: a handle that
        /// hovers and presses, and a menu panel that is what <c>radius</c> / <c>glass</c> describe
        /// (spec TM-D3). Pointing targetGraphic at the panel would tint the dropped menu on hovering
        /// the handle; the handle is deliberately transparent, so its caption carries the state.
        /// </summary>
        [Test]
        public void TabMenu_KeepsTargetGraphicOnItsCaption()
        {
            var c = Load("TabMenu", "radius='8'");
            var button = c.GameObject.GetComponent<UnityEngine.UI.Button>();

            Assert.IsNotNull(PanelIn(c), "guard: the panel did go procedural");
            Assert.AreEqual("Popup", PanelIn(c).transform.parent.name, "…on the popup, not the handle");
            Assert.AreEqual("Label", button.targetGraphic.gameObject.name);
        }

        /// <summary>
        /// Progress builds no bg layer until <c>bg=</c> or <c>bgColor=</c> is authored. Since spec 2026-09-18 the
        /// primary surface is the FILL; the colour bg only borrows <c>radius</c> through an inner surface of its own.
        /// </summary>
        [Test]
        public void Progress_BgLayerFollowsBgColor_AndBorrowsTheRadius()
        {
            var plain = Load("Progress", "");
            Assert.IsNull(plain.GameObject.transform.Find(Progress.BgName), "guard: no bg layer without a declaration");

            var c = Load("Progress", "radius='8' bgColor='#3366ff'");
            var bg = c.GameObject.transform.Find(Progress.BgSurfaceName);

            Assert.IsTrue(bg.gameObject.activeSelf);
            Assert.IsTrue(bg.GetComponent<ProceduralPanel>().IsPanelVisible);
            Assert.IsTrue(PanelIn(c).IsPanelVisible);
        }

        [Test]
        public void Progress_RadiusAlone_LeavesTheBgLayerOff()
        {
            var c = Load("Progress", "radius='8'");

            Assert.IsNull(c.GameObject.transform.Find(Progress.BgName),
                "radius= shapes the fill; it no longer conjures a white track (spec 2026-09-18 §5.4)");
            Assert.IsNull(c.GameObject.transform.Find(Progress.BgSurfaceName));
            Assert.AreEqual(Progress.FillSurfaceName, PanelIn(c).name, "the surface is the fill's");
        }

        /// <summary>
        /// Face mode (spec 2026-12-16 progress-slim): the SDF face is a sibling of the Image face it alternates with,
        /// stretched over the same parent; the Image face's node stands down while the SDF draws and comes back after;
        /// and, every layer of a bar being click-through (PB-D16), neither face catches the pointer.
        /// </summary>
        [Test]
        public void Progress_ItsFacesAlternate_AsSiblings()
        {
            var c = Load("Progress", "radius.mobile='8'");
            var root = c.GameObject.transform;
            var image = root.Find(Progress.FillName);
            Assume.That(image, Is.Not.Null, "guard: square, the fill starts as an Image");

            UI.Variants.Set("mobile", true);
            var panel = PanelIn(c);
            Assert.AreSame(root, panel.transform.parent, "a sibling of the Image face, not inside it");
            Assert.IsFalse(image.gameObject.activeSelf, "the Image face stands down while the SDF draws");
            Assert.IsTrue(panel.gameObject.activeSelf);
            Assert.IsTrue(panel.IsPanelVisible);
            Assert.IsFalse(panel.raycastTarget);
            var rt = panel.rectTransform;
            Assert.AreEqual(Vector2.zero, rt.anchorMin);
            Assert.AreEqual(Vector2.one, rt.anchorMax);
            Assert.AreEqual(Vector2.zero, rt.offsetMin);
            Assert.AreEqual(Vector2.zero, rt.offsetMax);

            UI.Variants.Set("mobile", false);
            Assert.IsTrue(image.gameObject.activeSelf, "…and comes back when the surface stands down");
            Assert.IsFalse(panel.gameObject.activeSelf);
            Assert.IsFalse(image.GetComponent<UnityImage>().raycastTarget);
        }
    }
}
