using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PromptUGUI.Application;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using PromptScreen = PromptUGUI.Application.Screen;

namespace PromptUGUI.Tests.EditMode.Application
{
    /// <summary>
    /// A Screen opened with its attributes applied before the activation ends up exactly like one opened the old way —
    /// activated first, applied on the active tree (spec 2026-11-30 screen-open-cost §3.1). Each sample is opened both
    /// ways and compared node by node with <see cref="ParitySnapshot"/>: as built, then with every hidden node shown.
    /// </summary>
    [NoAutoStaticsCleanup]
    public class ScreenOpenParityTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const string Styles =
            "<Style name='panel' radius='6' color='#101820/0.92' borderWidth='1' borderColor='#3a5070'/>"
            + "<Style name='label' fontSize='11' color='#9fb3c8'/>"
            + "<Style name='value' fontSize='11' color='#ffffff' align='right'/>"
            + "<Style name='chip' radius='3' color='#2a3a50' hoverColor='#34465f'/>"
            + "<Style name='tab' color='#1a2433' selectedColor='#2f4a6a'/>"
            + "<Style name='card' sprite='none' radius='2' color='#203040' hoverColor='#304050' pressedColor='#101820'"
            + " pressedOffset='0,-0.5' disabledModulate='#8d95a3'/>";

        private const string Templates =
            "<Template name='StatRow'><Param name='label' default='x'/><Param name='value' default='0'/>"
            + "<HStack height='18' spacing='4'><Image size='12x12' color='#77ffaa'/>"
            + "<Text class='label' width='stretch'>{{label}}</Text><Text class='value' width='60'>{{value}}</Text></HStack></Template>"
            + "<Template name='Socket'><Param name='label' default='S'/>"
            + "<Btn class='card' size='56x56'><Image anchor='stretch' margin='6,6,16,6' color='#556677'/>"
            + "<Text anchor='bottom-stretch' height='14' fontSize='9' align='center'>{{label}}</Text></Btn></Template>";

        private static readonly (string Name, string Body)[] Samples =
        {
            ("styled panel", "<Frame class='panel' anchor='stretch-left' width='300' margin='10,_,10,10'>"
                             + "<VStack anchor='stretch' margin='8,8,8,8' spacing='6'>"
                             + "<StatRow label='Health' value='120'/><StatRow label='Armor' value='40'/><StatRow label='Speed' value='3.5'/>"
                             + "<HStack height='20' spacing='4'><Btn class='chip' width='64' height='20'>One</Btn>"
                             + "<Btn class='chip' width='64' height='20'>Two</Btn></HStack>"
                             + "<Collapsible text='More' transition='0'><StatRow label='Reach' value='12'/></Collapsible>"
                             + "<Progress value='0.7' height='6' fillColor='#4caf50'/>"
                             + "</VStack></Frame>"
                             + "<Frame anchor='stretch' margin='10,330,10,330'><Socket label='A' anchor='top-left' margin='20,_,_,20'/>"
                             + "<Socket label='B' anchor='top-left' margin='20,_,_,90'/></Frame>"),
            ("auto-sized buttons", "<HStack width='hug' height='hug' spacing='8'><Btn>Play the game</Btn><Btn>Quit</Btn></HStack>"),
            ("hugging and wrapping text", "<VStack width='200' height='hug' spacing='2'>"
                                          + "<Text wrap='true'>A sentence long enough to wrap onto a second line in this column</Text>"
                                          + "<HStack width='hug' height='hug' spacing='4'><Text>Name</Text><Text fontSize='10'>Value 12345</Text></HStack>"
                                          + "</VStack>"),
            ("scaled text", "<VStack width='220' height='hug'><Text scale='0.5'>half</Text><Text scale='2x'>factor</Text></VStack>"),
            ("form controls", "<VStack width='200' height='hug' spacing='4'>"
                              + "<Toggle isOn='true'>Option</Toggle><Slider min='0' max='10' value='3' height='20'/>"
                              + "<Progress value='0.3' height='8' fillColor='#3366ff'/><InputField height='24'>abc</InputField>"
                              + "<Dropdown height='24'/></VStack>"),
            ("toggle group with two on", "<VStack width='120' height='hug'><Toggle group='g' isOn='true'>One</Toggle>"
                                         + "<Toggle group='g'>Two</Toggle><Toggle group='g' isOn='true'>Three</Toggle></VStack>"),
            ("tabs bound to pages", "<TabBar id='bar' width='200' height='30'><Tab class='tab' bind='fa' isOn='true'>A</Tab>"
                                    + "<Tab class='tab' bind='fb'>B</Tab></TabBar>"
                                    + "<Frame id='fa' anchor='stretch' margin='40,0,0,0'><Text>page a</Text></Frame>"
                                    + "<Frame id='fb' anchor='stretch' margin='40,0,0,0'><Btn>page b</Btn></Frame>"),
            ("pages", "<Pages id='p' anchor='stretch' selected='b'><Frame id='a'><Text>a</Text></Frame>"
                      + "<Frame id='b'><Text>b</Text></Frame></Pages>"),
            ("disabled buttons", "<HStack width='hug' height='hug' spacing='4'><Btn interactable='false'>Gray</Btn>"
                                 + "<Btn interactable='false' disabledColor='#555555'>Dim</Btn>"
                                 + "<Btn class='card' size='40x40' interactable='false'/></HStack>"),
            ("state visuals", "<Btn size='80x30' hoverModulate='#ddd' pressedModulate='#aaa'>"
                              + "<Show on='state-hover'><Text>hover</Text></Show><Text>base</Text></Btn>"),
            ("open animation", "<Animation on='open' fade='0:1' duration='0.3s'><Frame size='20x20' color='#0f0'/></Animation>"),
            ("collapsed and expanded", "<VStack width='200' height='hug'>"
                                       + "<Collapsible text='Open' transition='0'><Text>body</Text></Collapsible>"
                                       + "<Collapsible text='Shut' expanded='false' transition='0'><Text>body</Text></Collapsible></VStack>"),
            ("carousel", "<Carousel size='200x80' fill='false' edgeAlpha='0.4' loop='true'>"
                         + "<Frame size='60x60' color='#f00'/><Frame size='60x60' color='#0f0'/><Frame size='60x60' color='#00f'/></Carousel>"),
            ("closed popover", "<Btn id='anchor'>Open</Btn><Popover transition='0'><Text>pop</Text></Popover>"),
            ("hidden subtree", "<Frame size='40x40' hidden='true'><Text>hidden</Text><Btn>hidden too</Btn></Frame>"),
            ("reveals", "<VStack width='200' height='hug' spacing='0'>"
                         + "<Toggle id='t' isOn='true' height='20'>T</Toggle>"
                         + "<Animation on='checked@t' reverse-on='unchecked@t' reveal='y'>" + Rows + "</Animation>"
                         + "<Animation on='manual' reveal='y' reveal-from='hug' reveal-to='0'>" + Rows + "</Animation>"
                         + "<Animation on='manual' reveal='y'>" + Rows + "</Animation></VStack>"),
        };

        // Three 44-high rows: a revealed content 140 high.
        private const string Rows = "<VStack width='200' spacing='4'><Btn height='44'/><Btn height='44'/><Btn height='44'/></VStack>";

        private static IEnumerable<TestCaseData> Cases()
            => Samples.Select(s => new TestCaseData(s.Body).SetName("Applied_before_activation_matches_the_old_order: " + s.Name));

        private static (List<string> AsBuilt, List<string> AllShown) Open(string body, bool oldOrder)
        {
            UI.ResetForTests();
            PromptScreen.ApplyOnActiveTreeForTests = oldOrder;
            UI.LoadDocument("t", "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>" + Styles + Templates
                                 + "<Screen name='S'>" + body + "</Screen></PromptUGUI>");
            var screen = UI.Open("S");
            var root = screen.RootGameObject.transform;
            Canvas.ForceUpdateCanvases();
            Canvas.ForceUpdateCanvases();
            var asBuilt = ParitySnapshot.Describe(root);
            ParitySnapshot.ShowEverything(root);
            Canvas.ForceUpdateCanvases();
            Canvas.ForceUpdateCanvases();
            var allShown = ParitySnapshot.Describe(root);
            UI.Close("S");
            return (asBuilt, allShown);
        }

        [TestCaseSource(nameof(Cases))]
        public void Applied_before_activation_matches_the_old_order(string body)
        {
            var oldOrder = Open(body, oldOrder: true);
            var newOrder = Open(body, oldOrder: false);

            var diffs = ParitySnapshot.Compare("as built", "old order", oldOrder.AsBuilt, "new order", newOrder.AsBuilt);
            diffs.AddRange(ParitySnapshot.Compare("all shown", "old order", oldOrder.AllShown, "new order", newOrder.AllShown));
            Assert.IsEmpty(diffs, string.Join("\n", diffs.Take(12)));
        }
    }
}
