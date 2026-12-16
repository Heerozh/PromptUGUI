using System.Reflection;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Controls.Internal;
using UnityEngine;
using PromptScreen = PromptUGUI.Application.Screen;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// The controls that draw text in the locale's font are kept in one set, and a locale switch walks it. They
    /// used to subscribe to <c>UI.Locale.Changed</c> one by one. A multicast delegate copies its whole
    /// invocation list on every <c>+=</c>, so opening a Screen paid for every text control alive, and for every
    /// one a destroyed subtree had left behind.
    /// </summary>
    public class LocaleFontsTests
    {
        /// <summary>Joins the set like a text control and counts the font applications it is asked for.</summary>
        public sealed class FontProbe : Control
        {
            public int Applied;

            public override void OnAttached() => LocaleFonts.Add(this);

            internal override void ApplyLocaleFont() => Applied++;

            public override void Dispose()
            {
                LocaleFonts.Remove(this);
                base.Dispose();
            }
        }

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            UI.Registry.Register<FontProbe>("FontProbe", null);
        }

        [TearDown] public void TearDown() => UI.ResetForTests();

        private const string Doc = @"<?xml version='1.0' encoding='utf-8'?>
<PromptUGUI version='1'>
  <Template name='Row'>
    <HStack height='20'><Text id='t'>x</Text><Btn id='b'>go</Btn></HStack>
  </Template>
  <Screen name='S'>
    <Frame id='layer' anchor='stretch'/>
    <VStack anchor='stretch'>
      <Text id='text'>a</Text>
      <Btn>b</Btn>
      <TabBar><Tab>t</Tab></TabBar>
      <Toggle>c</Toggle>
      <FontProbe id='probe'/>
    </VStack>
  </Screen>
</PromptUGUI>";

        private static PromptScreen Open()
        {
            UI.LoadDocument("test", Doc);
            return UI.Open("S");
        }

        private static int LocaleChangedSubscribers()
        {
            var field = typeof(UI.Locale).GetField("Changed", BindingFlags.NonPublic | BindingFlags.Static);
            var handlers = (System.Delegate)field.GetValue(null);
            return handlers?.GetInvocationList().Length ?? 0;
        }

        [Test]
        public void Opening_a_screen_adds_nothing_to_UI_Locale_Changed()
        {
            var before = LocaleChangedSubscribers();

            Open();

            Assert.AreEqual(before, LocaleChangedSubscribers(), "the event is left to the host's own handlers");
        }

        [Test]
        public void The_text_controls_are_in_the_set_while_they_live()
        {
            var before = LocaleFonts.Count;

            Open();
            Assert.AreEqual(before + 5, LocaleFonts.Count, "Text, Btn, Tab, Toggle and the probe");

            UI.Close("S");
            Assert.AreEqual(before, LocaleFonts.Count);
        }

        [Test]
        public void A_disposed_instance_leaves_the_set_with_everything_inside_it()
        {
            var screen = Open();
            var before = LocaleFonts.Count;
            var row = screen.Instantiate("Row", screen.Get("layer"));
            Assert.AreEqual(before + 2, LocaleFonts.Count, "its Text and its Btn");

            row.Dispose();

            Assert.AreEqual(before, LocaleFonts.Count);
        }

        [Test]
        public void A_locale_switch_applies_the_fonts_before_the_hosts_handlers_run()
        {
            var probe = Open().Get<FontProbe>("probe");
            var appliedWhenHostHeard = -1;
            UI.Locale.Changed += () => appliedWhenHostHeard = probe.Applied;

            UI.Locale.Set("en");

            Assert.AreEqual(1, probe.Applied);
            Assert.AreEqual(1, appliedWhenHostHeard, "a host handler sees the controls already in the new font");
        }

        [Test]
        public void A_control_destroyed_without_Dispose_is_dropped_at_the_next_switch()
        {
            var screen = Open();
            var count = LocaleFonts.Count;
            Object.DestroyImmediate(screen.Get("text").GameObject);

            UI.Locale.Set("en");

            Assert.AreEqual(count - 1, LocaleFonts.Count);
        }

        [Test]
        public void The_set_drops_the_dead_as_it_grows()
        {
            var screen = Open();
            var layer = screen.Get("layer");
            for (var i = 0; i < 400; i++)
                Object.DestroyImmediate(screen.Instantiate("Row", layer).GameObject);   // 2 entries each, never disposed

            Assert.Less(LocaleFonts.Count, 300, "the dead are swept out instead of piling up");
        }
    }
}
