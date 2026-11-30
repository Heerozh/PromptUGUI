using System.Diagnostics;
using NUnit.Framework;
using PromptUGUI.Application;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace PromptUGUI.Tests.Perf
{
    /// <summary>
    /// What one runtime subtree costs — every <c>itemTemplate</c> row, <c>Screen.Instantiate</c>, carousel card and
    /// tab-bound page pays it (2026-11-30 template-instance-build-cost §1). A card shaped like an inventory's
    /// (procedural frames, a few texts, a <c>&lt;Btn&gt;</c> root with a procedural surface, state colours and a press
    /// offset) is instantiated N times into an open Screen. The table gives the median per-instance cost of the build
    /// itself and of the canvas update after it.
    /// <para>Its own assembly, like the other benchmarks: run it by its full name.</para>
    /// </summary>
    [Explicit, Category("Perf")]
    public class TemplateInstanceBuildBenchmark
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        // The inventory card of ScrollListVirtualGridBenchmark, with the root a skinned button.
        private const string CardTemplate =
            "<Template name='Card'><Btn size='60x80' radius='2' color='#203040' hoverColor='#304050'"
            + " pressedColor='#101820' pressedOffset='0,-0.5' disabledModulate='#8d95a3'>"
            + "<Frame id='foot' anchor='bottom-stretch' height='34' radius='0,0,2,2' color='#3366ff/0.3'/>"
            + "<Frame id='band' anchor='bottom-stretch' height='12' color='#000/0.85'/>"
            + "<Frame id='line' anchor='bottom-stretch' height='0.5' margin='_,1,12,1'"
            + " color='to right, #88ccff, #4488cc 25%, #4488cc 75%, #88ccff'/>"
            + "<Frame id='halo' anchor='stretch' radius='2' glow='2' glowColor='#ffd700/0.5' hidden='true'/>"
            + "<Frame id='rim' anchor='stretch' radius='2' borderWidth='0.6' borderColor='to right, #ffffff, #4488cc 55%'"
            + " innerGlow='3' innerGlowColor='#4488cc/0.15'/>"
            + "<Image id='icon' anchor='stretch' margin='2,2,13,2' color='#3366ff'/>"
            + "<Text id='size' anchor='top-left' margin='1,_,_,3' height='13' fontSize='10' hidden='true'>S</Text>"
            + "<Frame id='state' anchor='top-right' size='10x7' margin='2,2,_,_' radius='1.5' color='#3366ff/0.55' hidden='true'>"
            + "<Text id='stateText' anchor='center-stretch' align='center' fontSize='6'>x</Text></Frame>"
            + "<Text id='name' anchor='bottom-stretch' margin='_,2,0,2' height='10' fontSize='6' align='center'"
            + " wrap='false' overflow='ellipsis'>card</Text>"
            + "<Frame id='sel' anchor='stretch' radius='2' borderWidth='0.8' borderColor='#e6f8ff' glow='4'"
            + " glowColor='#006cff/0.75' hidden='true'/>"
            + "<Frame id='dim' anchor='stretch' radius='2' color='#000/0.65' hidden='true'/>"
            + "</Btn></Template>";

        [Test, Timeout(600000)]
        public void Instantiate_a_card_template()
        {
            const int instances = 48;
            const int rounds = 9;
            var build = new double[rounds];
            var canvas = new double[rounds];
            for (var r = 0; r < rounds; r++)
            {
                UI.ResetForTests();
                UI.LoadDocument("bench", "<?xml version='1.0' encoding='utf-8'?>\n<PromptUGUI version='1'>"
                                         + CardTemplate
                                         + "<Screen name='S'><Frame id='host' anchor='stretch'/></Screen></PromptUGUI>");
                var screen = UI.Open("S");
                var host = screen.Get("host");
                screen.Instantiate("Card", host); // warm-up: first-use caches (materials, fonts, setters)
                Canvas.ForceUpdateCanvases();
                System.GC.Collect();

                var watch = Stopwatch.StartNew();
                for (var i = 0; i < instances; i++) screen.Instantiate("Card", host);
                build[r] = watch.Elapsed.TotalMilliseconds / instances;
                watch.Restart();
                Canvas.ForceUpdateCanvases();
                canvas[r] = watch.Elapsed.TotalMilliseconds / instances;
            }
            Debug.Log("Template instance build — a 13-node card, Screen.Instantiate x" + instances
                      + ", median of " + rounds + " rounds, ms per instance\n"
                      + $"build {Median(build):F3} | canvas update {Median(canvas):F3} | total {Median(build) + Median(canvas):F3}\n"
                      + "builds: " + string.Join(" ", System.Array.ConvertAll(build, v => v.ToString("F3"))));
        }

        private static double Median(double[] values)
        {
            var copy = (double[])values.Clone();
            System.Array.Sort(copy);
            var mid = copy.Length / 2;
            return copy.Length % 2 == 1 ? copy[mid] : (copy[mid - 1] + copy[mid]) / 2;
        }
    }
}
