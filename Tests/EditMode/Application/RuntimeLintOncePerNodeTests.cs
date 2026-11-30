using System.Collections.Generic;
using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Parser;
using UnityEngine;
using PromptScreen = PromptUGUI.Application.Screen;

namespace PromptUGUI.Tests.EditMode.Application
{
    /// <summary>
    /// Runtime lint runs once per <c>ElementNode</c>, not once per instance (spec 2026-11-30
    /// template-instance-build-cost §3.3): every instance of a template shares its expanded nodes, and gets the same
    /// answers. The one rule that looks at the parent is kept per kind of parent, and a theme that rewrites a node's
    /// pack has it checked again.
    /// </summary>
    public class RuntimeLintOncePerNodeTests
    {
        private System.Action _stopCapture;

        [SetUp] public void SetUp() => UI.ResetForTests();

        [TearDown]
        public void TearDown()
        {
            _stopCapture?.Invoke();
            _stopCapture = null;
            UI.ResetForTests();
        }

        private static PromptScreen Open(string prelude, string body)
        {
            UI.LoadDocument("t", "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>" + prelude
                                 + "<Screen name='S'>" + body + "</Screen></PromptUGUI>");
            return UI.Open("S");
        }

        // Themes only register through the async load path (the sync overload bypasses it).
        private static void LoadAsync(string body)
        {
            var files = new Dictionary<string, string>
            {
                ["main"] = "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>" + body + "</PromptUGUI>",
            };
            UI.SourceResolver = src => AwaitableHelpers.Completed(files.TryGetValue(src, out var v) ? v : null);
            UI.LoadDocumentAsync("main").GetAwaiter().GetResult();
        }

        // The runtime warning carries the rule's message, not its code: match a phrase of it.
        private const string NavPhrase = "has no effect on a non-selectable tag";
        private const string HugStretchPhrase = "collapses to 0";
        private const string AnchorPhrase = "'anchor' is ignored because the parent is a layout group";

        private List<string> Capture(string phrase)
        {
            var seen = new List<string>();
            void OnLog(string message, string stack, LogType type)
            {
                if (type == LogType.Warning && message.Contains(phrase)) seen.Add(message);
            }
            UnityEngine.Application.logMessageReceived += OnLog;
            _stopCapture = () => UnityEngine.Application.logMessageReceived -= OnLog;
            return seen;
        }

        [Test]
        public void A_template_node_warns_once_however_many_instances_there_are()
        {
            var s = Open("<Template name='Row'><Frame><Frame id='x' navUp='y'/></Frame></Template>",
                         "<Frame id='host'/>");
            var warnings = Capture(NavPhrase);

            for (var i = 0; i < 3; i++) s.Instantiate("Row", s.Get("host"));

            Assert.AreEqual(1, warnings.Count, "the instances share the node, and its answer");
        }

        [Test]
        public void A_node_and_child_rule_warns_once_too()
        {
            var s = Open("<Template name='Row'><VStack width='100' height='hug'><Btn id='c' height='stretch'/></VStack></Template>",
                         "<Frame id='host'/>");
            var warnings = Capture(HugStretchPhrase);

            for (var i = 0; i < 3; i++) s.Instantiate("Row", s.Get("host"));

            Assert.AreEqual(1, warnings.Count);
        }

        [Test]
        public void The_root_is_checked_again_under_another_kind_of_parent()
        {
            // anchor on a layout-group child: the one rule that looks at where the node is put.
            var s = Open("<Template name='Row'><Frame anchor='top-left' size='10x10'/></Template>",
                         "<Frame id='free'/><VStack id='stack' width='100'/>");
            var warnings = Capture(AnchorPhrase);

            s.Instantiate("Row", s.Get("free"));
            Assert.AreEqual(0, warnings.Count, "free positioning takes an anchor");

            s.Instantiate("Row", s.Get("stack"));
            Assert.AreEqual(1, warnings.Count, "the same node, now in a layout group");

            s.Instantiate("Row", s.Get("stack"));
            Assert.AreEqual(1, warnings.Count, "and only once there too");
        }

        [Test]
        public void A_theme_that_rewrites_the_pack_has_the_node_checked_again()
        {
            LoadAsync(@"<Style name='cell' color='#fff'/>
                <Theme name='plain'><Color name='ink' value='#000'/></Theme>
                <Theme name='nav'><Style name='cell' color='#fff' navUp='y'/></Theme>
                <Template name='Row'><Frame><Frame class='cell'/></Frame></Template>
                <Screen name='S'><Frame id='host'/></Screen>");
            UI.Theme.Set("plain");
            var s = UI.Open("S");
            var warnings = Capture(NavPhrase);
            s.Instantiate("Row", s.Get("host"));
            Assume.That(warnings, Is.Empty, "guard: the plain pack declares no nav");

            UI.Theme.Set("nav");
            s.Instantiate("Row", s.Get("host"));
            Assert.AreEqual(1, warnings.Count, "the pack now declares navUp");

            s.ReSolve(); // re-merges the same pack
            s.Instantiate("Row", s.Get("host"));
            Assert.AreEqual(1, warnings.Count, "an unchanged pack keeps the record");
        }

        [Test]
        public void A_hard_error_still_throws_for_every_instance()
        {
            var s = Open("<Template name='Bad'><Frame width='clamp(10, 50%, 100)' scale='2'/></Template>",
                         "<Frame id='host'/>");

            Assert.Throws<ParseException>(() => s.Instantiate("Bad", s.Get("host")));
            Assert.Throws<ParseException>(() => s.Instantiate("Bad", s.Get("host")),
                "a node that failed is not recorded as checked");
        }
    }
}
