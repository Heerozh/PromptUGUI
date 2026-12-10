using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PromptUGUI.Application;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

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
    [NoAutoStaticsCleanup]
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
            ("reveals", "<VStack width='200' height='hug' spacing='0'>"
                         + "<Toggle id='t' isOn='true' height='20'>T</Toggle>"
                         + "<Animation on='checked@t' reverse-on='unchecked@t' reveal='y'>" + Rows + "</Animation>"
                         + "<Animation on='manual' reveal='y' reveal-from='hug' reveal-to='0'>" + Rows + "</Animation>"
                         + "<Animation on='manual' reveal='y'>" + Rows + "</Animation></VStack>"),
        };

        // Three 44-high rows: a revealed content 140 high.
        private const string Rows = "<VStack width='200' spacing='4'><Btn height='44'/><Btn height='44'/><Btn height='44'/></VStack>";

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
            var diffs = ParitySnapshot.Compare("as built", "screen-built", ParitySnapshot.Describe(screenBuilt),
                "runtime", ParitySnapshot.Describe(runtimeBuilt));

            ParitySnapshot.ShowEverything(screenBuilt);
            ParitySnapshot.ShowEverything(runtimeBuilt);
            Canvas.ForceUpdateCanvases();
            Canvas.ForceUpdateCanvases();
            diffs.AddRange(ParitySnapshot.Compare("all shown", "screen-built", ParitySnapshot.Describe(screenBuilt),
                "runtime", ParitySnapshot.Describe(runtimeBuilt)));

            Assert.IsEmpty(diffs, string.Join("\n", diffs.Take(12)));
        }
    }
}
