using System;
using System.Collections.Generic;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.IR;
using UnityEngine;

namespace PromptUGUI.Tests.Application
{
    /// <summary>
    /// <c>UI.Theme.ResolveSpec</c> parses a value once and answers it from a cache until the theme changes — the
    /// current theme, or anything the theme store holds (spec 2026-11-30 screen-open-cost §3.2).
    /// </summary>
    public class ThemeResolveSpecCacheTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private static Dictionary<string, ColorSpec> Colors(params (string k, string v)[] entries)
        {
            var d = new Dictionary<string, ColorSpec>();
            foreach (var (k, v) in entries)
            {
                ColorUtility.TryParseHtmlString(v, out var c);
                d[k] = ColorSpec.Solid(c);
            }
            return d;
        }

        private static void Seed(string name, string baseName, string src, params (string k, string v)[] entries)
        {
            ThemeStore.Instance.Register(name, baseName, Colors(entries), src);
            ThemeStore.Instance.ResolveBases();
        }

        [Test]
        public void The_same_value_is_parsed_once()
        {
            var before = UI.Theme.ParsesForTests;

            var a = UI.Theme.ResolveSpec("to right, #ff0000/0.5, #0000ff");
            var b = UI.Theme.ResolveSpec("to right, #ff0000/0.5, #0000ff");

            Assert.AreEqual(a, b);
            Assert.AreEqual(before + 1, UI.Theme.ParsesForTests);
        }

        [Test]
        public void A_theme_switch_resolves_tokens_again()
        {
            Seed("a", null, "test", ("accent", "#ff0000"));
            Seed("b", null, "test", ("accent", "#00ff00"));
            UI.Theme.Set("a");
            Assert.AreEqual(Color.red, UI.Theme.Resolve("accent"));

            UI.Theme.Set("b");

            Assert.AreEqual(Color.green, UI.Theme.Resolve("accent"));
        }

        [Test]
        public void A_reloaded_theme_resolves_its_tokens_again()
        {
            Seed("a", null, "doc", ("accent", "#ff0000"));
            UI.Theme.Set("a");
            Assert.AreEqual(new Color(1f, 0f, 0f, 0.5f), UI.Theme.Resolve("accent/0.5"));

            ThemeStore.Instance.ReplaceFromSrc("doc", new List<(string, string, IReadOnlyDictionary<string, ColorSpec>,
                IReadOnlyDictionary<string, StyleDef>)> { ("a", null, Colors(("accent", "#0000ff")), null) });

            Assert.AreEqual(new Color(0f, 0f, 1f, 0.5f), UI.Theme.Resolve("accent/0.5"));
        }

        [Test]
        public void A_base_theme_change_reaches_the_themes_built_on_it()
        {
            Seed("base", null, "base-doc", ("accent", "#ff0000"));
            Seed("child", "base", "child-doc");
            UI.Theme.Set("child");
            Assert.AreEqual(Color.red, UI.Theme.Resolve("accent"));

            ThemeStore.Instance.ReplaceFromSrc("base-doc", new List<(string, string, IReadOnlyDictionary<string, ColorSpec>,
                IReadOnlyDictionary<string, StyleDef>)> { ("base", null, Colors(("accent", "#00ff00")), null) });

            Assert.AreEqual(Color.green, UI.Theme.Resolve("accent"));
        }

        [Test]
        public void A_theme_selected_before_it_is_registered_stops_resolving_to_the_placeholder()
        {
            UI.Theme.Set("late");
            Assert.AreEqual(Color.white, UI.Theme.Resolve("accent"), "placeholder while the theme is not loaded");

            Seed("late", null, "test", ("accent", "#ff0000"));

            Assert.AreEqual(Color.red, UI.Theme.Resolve("accent"));
        }

        [Test]
        public void An_invalid_value_throws_every_time()
        {
            Assert.Throws<Exception>(() => UI.Theme.ResolveSpec("not-a-colour"));
            Assert.Throws<Exception>(() => UI.Theme.ResolveSpec("not-a-colour"));
        }
    }
}
