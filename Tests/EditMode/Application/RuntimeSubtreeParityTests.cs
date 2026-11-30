using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using PromptUGUI.Application;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PromptUGUI.Tests.EditMode.Application
{
    /// <summary>
    /// A runtime subtree ends up exactly like the same markup opened with its Screen (spec 2026-11-30
    /// template-instance-build-cost §5). The two paths build differently — a Screen applies its attributes after the
    /// whole tree is activated, a runtime subtree (an itemTemplate row, <c>Screen.Instantiate</c>) applies them while it
    /// is being built — so this compares what they leave behind, node by node, for a spread of controls: rects,
    /// activation, components, colours, materials, text and its measured size, layout elements, selectable state.
    /// <para>Twice: as built, where a node that is not in the active hierarchy shows nothing yet and only its activation
    /// and rect count; then with every hidden node shown, which is when a component that has been waiting for its
    /// Awake gets it — what the player sees once the code shows it.</para>
    /// </summary>
    public class RuntimeSubtreeParityTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private static readonly (string Name, string Body)[] Samples =
        {
            ("skinned card", "<Btn size='60x80' radius='2' color='#203040' hoverColor='#304050' pressedColor='#101820'"
                             + " pressedOffset='0,-0.5' disabledModulate='#8d95a3'>"
                             + "<Frame anchor='bottom-stretch' height='34' radius='0,0,2,2' color='#3366ff/0.3'/>"
                             + "<Frame anchor='stretch' radius='2' borderWidth='0.6' borderColor='to right, #ffffff, #4488cc 55%'"
                             + " innerGlow='3' innerGlowColor='#4488cc/0.15'/>"
                             + "<Image anchor='stretch' margin='2,2,13,2' color='#3366ff'/>"
                             + "<Text anchor='top-left' margin='1,_,_,3' height='13' fontSize='10'>S</Text>"
                             + "<Text anchor='bottom-stretch' margin='_,2,0,2' height='10' fontSize='6' align='center'"
                             + " wrap='false' overflow='ellipsis'>a card name</Text>"
                             + "<Frame anchor='stretch' radius='2' color='#000/0.65' hidden='true'/></Btn>"),
            ("auto-sized button", "<Btn>Play the game</Btn>"),
            ("hugging row", "<HStack width='hug' height='hug' spacing='4' padding='4'>"
                            + "<Text>Name</Text><Text fontSize='10'>Value 12345</Text><Image size='16x16' color='#f00'/></HStack>"),
            ("wrapping column", "<VStack width='160' height='hug' spacing='2'>"
                                + "<Text wrap='true'>A sentence long enough to wrap onto a second line in this column</Text>"
                                + "<Btn height='24'>OK</Btn></VStack>"),
            ("form controls", "<VStack width='200' height='hug' spacing='4'>"
                              + "<Toggle isOn='true'>Option</Toggle><Slider min='0' max='10' value='3' height='20'/>"
                              + "<Progress value='0.3' height='8'/><InputField height='24'>abc</InputField>"
                              + "<Dropdown height='24'/></VStack>"),
            ("tabs", "<TabBar width='200' height='30'><Tab isOn='true' selectedColor='#336699'>A</Tab><Tab>B</Tab></TabBar>"),
            ("collapsible", "<Collapsible width='200' text='Head' transition='0'><Text>Body text</Text></Collapsible>"),
            ("state visuals", "<Btn size='80x30' hoverModulate='#ddd' pressedModulate='#aaa'>"
                              + "<Show on='state-hover'><Text>hover</Text></Show><Text>base</Text></Btn>"),
            ("animation", "<Animation fade='0.25:1' duration='0.3s' on='manual'><Frame size='20x20' color='#0f0'/></Animation>"),
            ("carousel", "<Carousel size='200x80' fill='false' edgeAlpha='0.4' loop='true'>"
                         + "<Frame size='60x60' color='#f00'/><Frame size='60x60' color='#0f0'/><Frame size='60x60' color='#00f'/></Carousel>"),
            ("hidden root", "<Frame size='20x20' hidden='true'><Text>hidden</Text></Frame>"),
            // Not here: a <Popover> or <Show> root. Both show and hide themselves and are left out of the inactive
            // build (spec §3.1); RuntimeSubtreeBuiltInactiveTests checks them against their screen-built twins.
        };

        private static IEnumerable<TestCaseData> Cases()
            => Samples.Select(s => new TestCaseData(s.Body).SetName("Runtime_instance_matches_the_screen_built_one: " + s.Name));

        [TestCaseSource(nameof(Cases))]
        public void Runtime_instance_matches_the_screen_built_one(string body)
        {
            UI.LoadDocument("t", "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>"
                                 + "<Template name='T'>" + body + "</Template>"
                                 + "<Screen name='S'>"
                                 + "<Frame id='ref' anchor='top-left' size='420x320'><T/></Frame>"
                                 + "<Frame id='host' anchor='top-left' size='420x320'/>"
                                 + "</Screen></PromptUGUI>");
            var s = UI.Open("S");
            s.Instantiate("T", s.Get("host"));
            var screenBuilt = s.Get("ref").GameObject.transform.GetChild(0);
            var runtimeBuilt = s.Get("host").GameObject.transform.GetChild(0);
            Canvas.ForceUpdateCanvases();
            Canvas.ForceUpdateCanvases();
            var diffs = Compare("as built", Describe(screenBuilt), Describe(runtimeBuilt));

            ShowEverything(screenBuilt);
            ShowEverything(runtimeBuilt);
            Canvas.ForceUpdateCanvases();
            Canvas.ForceUpdateCanvases();
            diffs.AddRange(Compare("all shown", Describe(screenBuilt), Describe(runtimeBuilt)));

            Assert.IsEmpty(diffs, string.Join("\n", diffs.Take(12)));
        }

        private static List<string> Compare(string phase, List<string> screenBuilt, List<string> runtime)
        {
            var diffs = new List<string>();
            if (screenBuilt.Count != runtime.Count)
                diffs.Add($"{phase}: line count: screen-built {screenBuilt.Count}, runtime {runtime.Count}");
            for (var i = 0; i < Mathf.Min(screenBuilt.Count, runtime.Count); i++)
                if (screenBuilt[i] != runtime[i])
                    diffs.Add($"{phase}:\n  screen-built: {screenBuilt[i]}\n       runtime: {runtime[i]}");
            return diffs;
        }

        // The same on both sides, as a bind callback would: every node switched on.
        private static void ShowEverything(Transform root)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (!t.gameObject.activeSelf) t.gameObject.SetActive(true);
        }

        // ── snapshot ────────────────────────────────────────────────────────────────────

        private static List<string> Describe(Transform root)
        {
            var lines = new List<string>();
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                Describe(t, root, lines);
            return lines;
        }

        private static void Describe(Transform t, Transform root, List<string> lines)
        {
            var path = PathOf(t, root);
            lines.Add($"{path} active={t.gameObject.activeSelf}");
            if (t is RectTransform r)
                lines.Add($"{path} rect amin={V(r.anchorMin)} amax={V(r.anchorMax)} pivot={V(r.pivot)} pos={V(r.anchoredPosition)}"
                          + $" delta={V(r.sizeDelta)} size={F(r.rect.width)}x{F(r.rect.height)} scale={V(r.localScale)}"
                          + $" rot={F(r.localEulerAngles.z)}");
            var comps = t.GetComponents<Component>();
            lines.Add($"{path} components={string.Join(",", comps.Select(c => c == null ? "null" : c.GetType().Name))}");
            // Not in the active hierarchy: nothing on it is drawn, hit or laid out yet.
            if (!t.gameObject.activeInHierarchy) return;
            foreach (var c in comps)
            {
                if (c == null) continue;
                if (c is Behaviour b) lines.Add($"{path} {c.GetType().Name}.enabled={b.enabled}");
                switch (c)
                {
                    case TMP_Text tmp:
                        lines.Add($"{path} text='{tmp.text}' size={F(tmp.fontSize)} font={tmp.font?.name}"
                                  + $" align={tmp.alignment} wrap={tmp.textWrappingMode} overflow={tmp.overflowMode}"
                                  + $" pref={F(tmp.preferredWidth)}x{F(tmp.preferredHeight)} margin={tmp.margin}");
                        break;
                    case Image img:
                        lines.Add($"{path} image sprite={(img.sprite ? img.sprite.name : "-")} type={img.type}"
                                  + $" fill={F(img.fillAmount)} preserve={img.preserveAspect}");
                        break;
                    case LayoutElement le:
                        lines.Add($"{path} layout ignore={le.ignoreLayout} min={F(le.minWidth)},{F(le.minHeight)}"
                                  + $" pref={F(le.preferredWidth)},{F(le.preferredHeight)} flex={F(le.flexibleWidth)},{F(le.flexibleHeight)}");
                        break;
                    case Selectable sel:
                        lines.Add($"{path} selectable interactable={sel.interactable} transition={sel.transition}"
                                  + $" target={(sel.targetGraphic ? PathOf(sel.targetGraphic.transform, root) : "-")}");
                        break;
                    case CanvasGroup cg:
                        lines.Add($"{path} group alpha={F(cg.alpha)} interactable={cg.interactable} blocks={cg.blocksRaycasts}");
                        break;
                }
                if (c is Graphic g)
                    lines.Add($"{path} {g.GetType().Name} color={g.color} tint={g.canvasRenderer.GetColor()}"
                              + $" alpha={F(g.canvasRenderer.GetAlpha())} material={(g.material ? g.material.name : "-")}"
                              + $" raycast={g.raycastTarget}");
                if (c is UnityEngine.UI.Toggle toggle) lines.Add($"{path} isOn={toggle.isOn}");
                if (c is Slider slider) lines.Add($"{path} value={F(slider.value)}");
                if (c is HorizontalOrVerticalLayoutGroup stack)
                    lines.Add($"{path} stack spacing={F(stack.spacing)} padding={stack.padding} align={stack.childAlignment}");
                if (c is ContentSizeFitter fitter)
                    lines.Add($"{path} fitter h={fitter.horizontalFit} v={fitter.verticalFit}");
            }
        }

        private static string PathOf(Transform t, Transform root)
        {
            var parts = new List<string>();
            for (var cur = t; cur != null && cur != root.parent; cur = cur.parent)
                parts.Add(cur.name + "#" + cur.GetSiblingIndex());
            parts.Reverse();
            return string.Join("/", parts);
        }

        private static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        private static string V(Vector2 v) => F(v.x) + "," + F(v.y);
        private static string V(Vector3 v) => F(v.x) + "," + F(v.y) + "," + F(v.z);
    }
}
