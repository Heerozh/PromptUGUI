using System.Collections.Generic;
using NUnit.Framework;
using PromptUGUI;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.IR;
using R3;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace PromptUGUI.Tests.EditMode.Controls
{
    public class MarkdownStyleTests
    {
        [Test]
        public void CreateDefault_has_six_heading_scales_descending()
        {
            var s = MarkdownStyle.CreateDefault();
            Assert.AreEqual(6, s.HeadingScales.Length);
            Assert.Greater(s.HeadingScales[0], s.HeadingScales[5]);
            Assert.AreEqual(1f, s.HeadingScales[5]);   // h6 = body size (scale 1)
            Assert.IsTrue(s.ParagraphWrap);
        }

        [Test]
        public void CreateDefault_padding_is_two()
        {
            Assert.AreEqual(2, MarkdownStyle.CreateDefault().Padding);
        }

        [Test]
        public void Clone_is_deep_for_heading_array()
        {
            var a = MarkdownStyle.CreateDefault();
            var b = a.Clone();
            b.HeadingScales[0] = 999f;
            Assert.AreNotEqual(999f, a.HeadingScales[0]);
        }

        [Test]
        public void CreateDefault_boldStyle_is_bold()
        {
            Assert.AreEqual("bold", MarkdownStyle.CreateDefault().BoldStyle);
        }
    }

    public class UIMarkdownFacadeTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        [Test]
        public void DefaultStyle_is_non_null_after_reset()
        {
            UI.Markdown.DefaultStyle = null;     // dirty it, then reset must restore a default
            UI.ResetForTests();
            Assert.IsNotNull(UI.Markdown.DefaultStyle);
        }

        [Test]
        public void Reset_clears_ImageResolver_and_reinjects_Renderer()
        {
            UI.Markdown.ImageResolver = _ => null;
            UI.Markdown.Renderer = null;      // clear it; bootstrap re-injects via OnReset
            UI.ResetForTests();
            Assert.IsNull(UI.Markdown.ImageResolver);
#if PROMPTUGUI_HAS_MARKDIG
            Assert.IsNotNull(UI.Markdown.Renderer);   // Markdig backend re-injects on UI.OnReset
#else
            Assert.IsNull(UI.Markdown.Renderer);       // no backend -> stays null (degrade)
#endif
        }
    }

    public class MarkdownControlScaffoldTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const string Xml = @"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='S'><Markdown id='md' anchor='stretch'/></Screen></PromptUGUI>";

        [Test]
        public void Markdown_tag_is_registered()
        {
            Assert.IsTrue(UI.Registry.Has("Markdown"));
        }

        [Test]
        public void Markdown_builds_scrollrect_with_viewport()
        {
            UI.LoadDocument("t", Xml);
            var screen = UI.Open("S");
            var md = screen.Get<Markdown>("md");
            var scroll = md.GameObject.GetComponent<ScrollRect>();
            Assert.IsNotNull(scroll);
            Assert.IsFalse(scroll.horizontal);
            Assert.IsTrue(scroll.vertical);
            Assert.IsNotNull(md.GameObject.transform.Find("Viewport"));
        }

        [Test]
        public void BoldStyle_attribute_flows_to_style()
        {
            const string xml = @"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='B'><Markdown id='md' anchor='stretch' boldStyle='underline #ffcc00'/></Screen></PromptUGUI>";
            UI.LoadDocument("b", xml);
            var screen = UI.Open("B");
            var md = screen.Get<Markdown>("md");
            Assert.AreEqual("underline #ffcc00", md.Style.BoldStyle);
        }
    }

    // Shared fake renderer + tree builders for Phase A control tests.
    internal sealed class FakeMarkdownRenderer : IMarkdownRenderer
    {
        public MarkdownRenderResult Result;
        public string LastMarkdown;
        public MarkdownStyle LastStyle;
        public int RenderCount;
        public MarkdownRenderResult Render(string md, MarkdownStyle style)
        {
            RenderCount++;
            LastMarkdown = md; LastStyle = style;
            return Result ?? new MarkdownRenderResult { Root = Vs(), Images = new List<ImageRequest>() };
        }
        public static ElementNode Vs()
        {
            var n = new ElementNode("VStack");
            n.Attributes["anchor"] = "top-stretch";
            return n;
        }
        public static ElementNode Text(string id, string text)
        {
            var n = new ElementNode("Text");
            n.Id = id;
            n.Attributes["wrap"] = "true";
            n.TextContent = text;
            return n;
        }
    }

    public class MarkdownRenderDispatchTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const string Xml = @"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='S'><Markdown id='md' anchor='stretch'/></Screen></PromptUGUI>";

        private Markdown Open()
        {
            UI.LoadDocument("t", Xml);
            return UI.Open("S").Get<Markdown>("md");
        }

        [Test]
        public void Setting_Text_with_renderer_instantiates_tree_as_scroll_content()
        {
            var fake = new FakeMarkdownRenderer();
            var root = FakeMarkdownRenderer.Vs();
            root.Children.Add(FakeMarkdownRenderer.Text("p", "hello"));
            fake.Result = new MarkdownRenderResult { Root = root, Images = new List<ImageRequest>() };
            UI.Markdown.Renderer = fake;

            var md = Open();
            md.Text = "# hello";

            Assert.AreEqual("# hello", fake.LastMarkdown);
            var scroll = md.GameObject.GetComponent<UnityEngine.UI.ScrollRect>();
            Assert.IsNotNull(scroll.content, "content should be the rendered root");
            Assert.IsNotNull(scroll.content.GetComponent<UnityEngine.UI.ContentSizeFitter>());
            // dynamic ids live on the rendered root's ScopedIds (not the control's); assert via the TMP tree
            var tmp = md.GameObject.GetComponentInChildren<TMPro.TMP_Text>();
            Assert.AreEqual("hello", tmp.text);
        }

        [Test]
        public void Degrade_to_raw_text_when_no_renderer()
        {
            UI.Markdown.Renderer = null;
            var md = Open();
            md.Text = "# raw <b>";
            // one Text child under Viewport holding the raw string
            var tmp = md.GameObject.GetComponentInChildren<TMPro.TMP_Text>();
            Assert.IsNotNull(tmp);
            StringAssert.Contains("raw", tmp.text);
        }

        [Test]
        public void PeekDefaultText_reflects_runtime_text_for_lock()
        {
            // ControlAttributeApplier compares PeekDefaultText() to the last applied value on ReSolve;
            // when it differs (runtime-set), the XML-declared text is NOT re-applied (same lock as <Text>).
            // PeekDefaultText is internal — visible because Runtime exposes internals to PromptUGUI.Tests.EditMode.
            UI.Markdown.Renderer = new FakeMarkdownRenderer();
            var md = Open();
            md.Text = "runtime value";
            Assert.AreEqual("runtime value", md.PeekDefaultText());
        }

        [Test]
        public void Re_render_replaces_and_disposes_old_content()
        {
            UI.Markdown.Renderer = new FakeMarkdownRenderer(); // returns a fresh root each Render()
            var md = Open();
            md.Text = "first";
            var first = md.GameObject.GetComponent<UnityEngine.UI.ScrollRect>().content;
            md.Text = "second";
            var second = md.GameObject.GetComponent<UnityEngine.UI.ScrollRect>().content;
            Assert.AreNotSame(first, second);          // new content instantiated
            Assert.IsTrue(first == null);              // old root GameObject destroyed (Unity null)
        }

        [Test]
        public void BodyColor_attr_forwards_to_render_style()
        {
            var fake = new FakeMarkdownRenderer();
            UI.Markdown.Renderer = fake;
            var md = Open();
            md.BodyColor = "#FF0000";
            md.Text = "hi";
            Assert.AreEqual("#FF0000", fake.LastStyle.BodyColor);
        }

        [Test]
        public void FontSize_attr_forwards_to_render_style()
        {
            var fake = new FakeMarkdownRenderer();
            UI.Markdown.Renderer = fake;
            var md = Open();
            md.FontSize = 20;
            md.Text = "hi";
            Assert.AreEqual(20f, fake.LastStyle.BodySize);
        }

        [Test]
        public void Padding_attr_forwards_to_render_style()
        {
            var fake = new FakeMarkdownRenderer();
            UI.Markdown.Renderer = fake;
            var md = Open();
            md.Padding = 5;
            md.Text = "hi";
            Assert.AreEqual(5, fake.LastStyle.Padding);
        }

        [Test]
        public void ReSolve_with_unchanged_attrs_does_not_re_render()
        {
            // Set up a screen with static-CDATA text and spacing attrs (like a real XML-declared Markdown).
            const string XmlWithAttrs = @"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='S'><Markdown id='md' anchor='stretch' text='x' spacing='4'/></Screen></PromptUGUI>";
            var fake = new FakeMarkdownRenderer();
            UI.Markdown.Renderer = fake;
            UI.LoadDocument("t", XmlWithAttrs);
            var iscreen = UI.Open("S");
            var md = iscreen.Get<Markdown>("md");

            // Record render count after Open (attributes applied once).
            var countAfterOpen = fake.RenderCount;

            // Trigger a ReSolve — same attribute values, nothing changed.
            ((PromptUGUI.Application.Screen)iscreen).ReSolve();

            Assert.AreEqual(countAfterOpen, fake.RenderCount,
                "ReSolve with unchanged attrs must not trigger a re-render");
        }
    }

    public class MarkdownBindAndLinkTests
    {
        [SetUp] public void SetUp() { UI.ResetForTests(); UI.Markdown.Renderer = new FakeMarkdownRenderer(); }
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const string Xml = @"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='S'><Markdown id='md' anchor='stretch'/></Screen></PromptUGUI>";

        private Markdown Open() { UI.LoadDocument("t", Xml); return UI.Open("S").Get<Markdown>("md"); }

        [Test]
        public void BindText_pushes_value_into_Text()
        {
            var md = Open();
            var subject = new Subject<string>();
            md.BindText(subject);
            subject.OnNext("from stream");
            Assert.AreEqual("from stream", md.Text);
        }

        [Test]
        public void BindText_disposes_previous_subscription_on_rebind()
        {
            var md = Open();
            var sub1 = new Subject<string>();
            var sub2 = new Subject<string>();
            md.BindText(sub1);
            md.BindText(sub2);   // replaces sub1
            sub1.OnNext("from old");
            // old subscription is disposed — Text must NOT have been updated
            Assert.AreNotEqual("from old", md.Text);
            sub2.OnNext("from new");
            Assert.AreEqual("from new", md.Text);
        }

        [Test]
        public void OnLinkClicked_fires_via_test_seam()
        {
            var md = Open();
            string got = null;
            md.OnLinkClicked.Subscribe(u => got = u);
            md.RaiseLinkClickedForTests("https://x.test");
            Assert.AreEqual("https://x.test", got);
        }

        private TMPro.TMP_Text RenderParagraph(Markdown md, string richText)
        {
            var fake = (FakeMarkdownRenderer)UI.Markdown.Renderer;
            var root = FakeMarkdownRenderer.Vs();
            root.Children.Add(FakeMarkdownRenderer.Text("p", richText));
            fake.Result = new MarkdownRenderResult { Root = root, Images = new List<ImageRequest>() };
            md.Text = "x";
            return md.GameObject.GetComponentInChildren<TMPro.TMP_Text>();
        }

        [Test]
        public void A_click_on_a_rendered_link_reports_its_url()
        {
            var md = Open();
            string got = null;
            md.OnLinkClicked.Subscribe(u => got = u);

            var tmp = RenderParagraph(md, "<link=\"https://u.test\">docs</link> and more");
            LinkPointer.Click(tmp, LinkPointer.OverLink(tmp));

            Assert.AreEqual("https://u.test", got);
        }

        // What a press at a screen point lands on: the last graphic in draw order (depth-first) that takes the
        // pointer there — what GraphicRaycaster picks, without a rendered frame.
        private static GameObject TopHitAt(Markdown md, Vector2 at)
        {
            Canvas.ForceUpdateCanvases();
            var root = md.RectTransform.GetComponentInParent<Canvas>().rootCanvas.transform;
            GameObject top = null;
            foreach (var g in root.GetComponentsInChildren<Graphic>())
                if (g.raycastTarget && g.isActiveAndEnabled
                    && RectTransformUtility.RectangleContainsScreenPoint(g.rectTransform, at, null, g.raycastPadding)
                    && g.Raycast(at, null))
                    top = g.gameObject;
            return top;
        }

        // What a press there starts a drag on: the drag handler up from the hit.
        private static GameObject DragTargetAt(Markdown md, Vector2 at)
        {
            var top = TopHitAt(md, at);
            return top == null ? null : ExecuteEvents.GetEventHandler<IDragHandler>(top);
        }

        [Test]
        public void A_drag_on_rendered_text_off_its_links_scrolls()
        {
            var md = Open();
            var tmp = RenderParagraph(md, "<link=\"u\">docs</link> and more");

            Assert.AreSame(md.GameObject, DragTargetAt(md, LinkPointer.OffLinks(tmp)));
            Assert.AreSame(md.GameObject, DragTargetAt(md, LinkPointer.OverLink(tmp)), "a link passes the drag on");
        }

        [Test]
        public void A_drag_that_starts_between_two_blocks_scrolls()
        {
            var md = Open();
            var fake = (FakeMarkdownRenderer)UI.Markdown.Renderer;
            var root = FakeMarkdownRenderer.Vs();
            root.Attributes["spacing"] = "40";
            root.Children.Add(FakeMarkdownRenderer.Text("a", "first"));
            root.Children.Add(FakeMarkdownRenderer.Text("b", "second"));
            fake.Result = new MarkdownRenderResult { Root = root, Images = new List<ImageRequest>() };
            md.Text = "x";

            var texts = md.GameObject.GetComponentsInChildren<TMPro.TMP_Text>();
            var first = texts[0].rectTransform;
            var second = texts[1].rectTransform;
            var gapTop = first.TransformPoint(new Vector3(first.rect.center.x, first.rect.yMin));
            var gapBottom = second.TransformPoint(new Vector3(second.rect.center.x, second.rect.yMax));
            Assume.That(gapTop.y - gapBottom.y, Is.GreaterThan(10f), "the blocks are apart");
            var at = RectTransformUtility.WorldToScreenPoint(null, (gapTop + gapBottom) * 0.5f);

            Assert.AreSame(md.GameObject, DragTargetAt(md, at), "the gap between blocks belongs to the scroll view");
        }

        [Test]
        public void A_drag_that_starts_under_a_list_bullet_scrolls()
        {
            // A list row: a one-line bullet beside a taller body — the room under the bullet has nothing drawn on it.
            var md = Open();
            var fake = (FakeMarkdownRenderer)UI.Markdown.Renderer;
            var root = FakeMarkdownRenderer.Vs();
            var row = new ElementNode("HStack");
            row.Attributes["width"] = "stretch";
            row.Attributes["spacing"] = "6";
            row.Attributes["childAlign"] = "upper-left";
            var bullet = FakeMarkdownRenderer.Text("bullet", "•");
            bullet.Attributes["width"] = "24";
            row.Children.Add(bullet);
            var body = FakeMarkdownRenderer.Text("body", "line one\nline two\nline three");
            body.Attributes["width"] = "stretch";
            row.Children.Add(body);
            root.Children.Add(row);
            fake.Result = new MarkdownRenderResult { Root = root, Images = new List<ImageRequest>() };
            md.Text = "x";

            var texts = md.GameObject.GetComponentsInChildren<TMPro.TMP_Text>();
            var bulletRt = texts[0].rectTransform;
            var bodyRt = texts[1].rectTransform;
            Assume.That(bodyRt.rect.height, Is.GreaterThan(bulletRt.rect.height * 2f), "the body is taller");
            var bodyBottom = bodyRt.TransformPoint(new Vector3(0f, bodyRt.rect.yMin + 4f));
            var bulletCenter = bulletRt.TransformPoint(bulletRt.rect.center);
            var at = RectTransformUtility.WorldToScreenPoint(null, new Vector3(bulletCenter.x, bodyBottom.y));

            Assert.AreSame(md.GameObject, DragTargetAt(md, at), "the room under a bullet belongs to the scroll view");
        }

        [Test]
        public void The_wheel_over_a_gap_scrolls_too()
        {
            var md = Open();
            RenderParagraph(md, "only");
            // Below the one short paragraph: inside the viewport, over nothing the document drew.
            var viewport = (RectTransform)md.GameObject.transform.Find("Viewport");
            var at = RectTransformUtility.WorldToScreenPoint(null,
                viewport.TransformPoint(new Vector3(viewport.rect.center.x, viewport.rect.yMin + 2f)));

            var top = TopHitAt(md, at);
            Assert.AreSame(md.GameObject, top == null ? null : ExecuteEvents.GetEventHandler<IScrollHandler>(top));
        }
    }

    public class MarkdownImageTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const string Xml = @"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'><Screen name='S'><Markdown id='md' anchor='stretch'/></Screen></PromptUGUI>";

        [Test]
        public void Image_request_resolves_texture_into_rawimage()
        {
            var fake = new FakeMarkdownRenderer();
            var root = FakeMarkdownRenderer.Vs();
            var img = new ElementNode("RawImage");
            img.Id = "img0";
            img.Attributes["type"] = "contain";
            img.Attributes["width"] = "stretch";
            img.Attributes["height"] = "100";
            root.Children.Add(img);
            fake.Result = new MarkdownRenderResult
            {
                Root = root,
                Images = new System.Collections.Generic.List<ImageRequest> { new ImageRequest("img0", "u", "alt") }
            };
            UI.Markdown.Renderer = fake;

            var tex = new Texture2D(2, 2);
            UI.Markdown.ImageResolver = _ => Completed(tex);

            UI.LoadDocument("t", Xml);
            var md = UI.Open("S").Get<Markdown>("md");
            md.Text = "![alt](u)";

            // resolver is synchronously completed -> texture applied (assert on the uGUI component)
            var raw = md.GameObject.GetComponentInChildren<UnityEngine.UI.RawImage>(true);
            Assert.AreEqual(tex, raw.texture);
        }

        private static Awaitable<Texture2D> Completed(Texture2D t)
        {
            var s = new AwaitableCompletionSource<Texture2D>();
            s.SetResult(t);
            return s.Awaitable;
        }
    }

    public class MarkdownWebResolverTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        [Test]
        public void UseWebImageResolver_sets_resolver()
        {
            Assert.IsNull(UI.Markdown.ImageResolver);
            UI.Markdown.UseWebImageResolver();
            Assert.IsNotNull(UI.Markdown.ImageResolver);
        }
    }
}
