using System.Diagnostics;
using System.Text;
using NUnit.Framework;
using PromptUGUI.Application;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace PromptUGUI.Tests.Perf
{
    /// <summary>
    /// What one <c>&lt;Progress&gt;</c> costs to build, by shape (2026-12-16 progress-slim §2). A list row or a card
    /// with a handful of stat bars pays this per bar on every instantiation, so a screen of such rows multiplies it.
    /// Each shape is a template whose root is the bar, instantiated N times into an open Screen; the table gives the
    /// GameObjects and components one bar leaves behind and the median per-bar cost of the build and of the canvas
    /// update after it.
    /// <para>Its own assembly, like the other benchmarks: run it by its full name.</para>
    /// </summary>
    [Explicit, Category("Perf")]
    [NoAutoStaticsCleanup]   // Shapes is a constant table: nothing to reset
    public class ProgressBuildBenchmark
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private const string Sprite = "PromptUGUI/Defaults/pugui#pugui_9slice_round";

        private static readonly (string Name, string Attrs)[] Shapes =
        {
            ("colour", "bgColor='#22345a' fillColor='#ffcc33'"),
            ("rounded colour", "radius='3' bgColor='#22345a' fillColor='#ffcc33'"),
            ("glowing pill", "radius='pill' bgColor='#0b1a33' fillColor='to right, #2bd, #3cf' glow='4' glowColor='#3cf/0.6'"),
            ("fill only", "fillColor='#ffcc33'"),
            ("bitmap", $"bg='{Sprite}' fill='{Sprite}' fillColor='#3cf'"),
            ("rounded bitmap", $"radius='3' bgColor='#22345a' fill='{Sprite}'"),
            ("framed", $"frame='{Sprite}' frameColor='#ffd56b' bgColor='#22345a' fillColor='#ffcc33'"),
        };

        [Test, Timeout(600000)]
        public void Instantiate_progress_bars_by_shape()
        {
            const int instances = 200;
            const int rounds = 7;
            var report = new StringBuilder("Progress build — one bar per template instance, Screen.Instantiate x")
                .Append(instances).Append(", median of ").Append(rounds).Append(" rounds\n")
                .Append("shape | GameObjects | components | build ms/bar | canvas ms/bar | total\n");

            foreach (var (name, attrs) in Shapes)
            {
                var build = new double[rounds];
                var canvas = new double[rounds];
                var gameObjects = 0;
                var components = 0;
                for (var r = 0; r < rounds; r++)
                {
                    UI.ResetForTests();
                    UI.LoadDocument("bench", "<?xml version='1.0' encoding='utf-8'?>\n<PromptUGUI version='1'>"
                                             + $"<Template name='Bar'><Progress size='160x8' value='0.6' {attrs}/></Template>"
                                             + "<Screen name='S'><Frame id='host' anchor='stretch'/></Screen></PromptUGUI>");
                    var screen = UI.Open("S");
                    var host = screen.Get("host");
                    var probe = screen.Instantiate("Bar", host); // warm-up: first-use caches (materials, sprites, setters)
                    Canvas.ForceUpdateCanvases();
                    gameObjects = probe.GameObject.GetComponentsInChildren<Transform>(true).Length;
                    components = probe.GameObject.GetComponentsInChildren<Component>(true).Length;
                    System.GC.Collect();

                    var watch = Stopwatch.StartNew();
                    for (var i = 0; i < instances; i++) screen.Instantiate("Bar", host);
                    build[r] = watch.Elapsed.TotalMilliseconds / instances;
                    watch.Restart();
                    Canvas.ForceUpdateCanvases();
                    canvas[r] = watch.Elapsed.TotalMilliseconds / instances;
                }
                report.Append($"{name} | {gameObjects} | {components} | {Median(build):F4} | {Median(canvas):F4}"
                              + $" | {Median(build) + Median(canvas):F4}\n");
            }
            Debug.Log(report.ToString());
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
