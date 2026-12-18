using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls;
using PromptUGUI.Registry;
using UnityEngine;
using PromptScreen = PromptUGUI.Application.Screen;

namespace PromptUGUI.Tests.EditMode.Application
{
    /// <summary>
    /// A Screen applies its attributes while its tree is still inactive and activates it once, inside the open window
    /// and before the factor scale is computed (spec 2026-11-30 screen-open-cost §3.1).
    /// </summary>
    public class ScreenOpenAppliesInactiveTests
    {
        /// <summary>Remembers whether it was in the active hierarchy while applied, and counts its passes.</summary>
        public sealed class ApplyProbe : Control
        {
            public bool? InSetter, AtAfterApply;
            public int Passes;

            public override void OnAttached() => GameObject.AddComponent<EnableProbe>().Owner = this;

            [UIAttr, Preserve]
            public string Mark { set => InSetter = GameObject.activeInHierarchy; }

            internal override void OnAfterApply()
            {
                AtAfterApply = GameObject.activeInHierarchy;
                Passes++;
            }
        }

        /// <summary>Builds a runtime subtree from a template while its Screen applies it, as a Markdown does.</summary>
        public sealed class SubtreeBuilder : Control
        {
            private string _template;
            private bool _built;

            [UIAttr, Preserve]
            public string Template { set => _template = value; }

            internal override void OnAfterApply()
            {
                if (_built || _template == null) return;
                _built = true;
                UI.OwnerScreenOf(this).Instantiate(_template, this);
            }
        }

        /// <summary>Remembers whether its Screen was still opening when it was enabled.</summary>
        [ExecuteAlways]
        public sealed class EnableProbe : MonoBehaviour
        {
            [System.NonSerialized] public Control Owner;
            [System.NonSerialized] public bool? OpeningAtEnable;

            private void OnEnable()
            {
                if (Owner != null && OpeningAtEnable == null) OpeningAtEnable = UI.OwnerScreenOf(Owner)?.IsOpening;
            }
        }

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            UI.Registry.Register<ApplyProbe>("ApplyProbe", null);
            UI.Registry.Register<SubtreeBuilder>("SubtreeBuilder", null);
        }

        [TearDown] public void TearDown() => UI.ResetForTests();

        private static PromptScreen Open(string body, string templates = "")
        {
            UI.LoadDocument("t", "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>" + templates
                                 + "<Screen name='S'>" + body + "</Screen></PromptUGUI>");
            return (PromptScreen)UI.Open("S");
        }

        [Test]
        public void A_screen_applies_its_attributes_before_it_is_activated()
        {
            var s = Open("<Frame><ApplyProbe id='p' mark='x'/></Frame>");
            var p = (ApplyProbe)s.Get("p");

            Assert.AreEqual(false, p.InSetter);
            Assert.AreEqual(false, p.AtAfterApply);
            Assert.IsTrue(p.GameObject.activeInHierarchy, "active once Open returns");
        }

        [Test]
        public void Components_are_enabled_inside_the_open_window()
        {
            // A trigger that replays its state on enable must see "this is the initial state".
            var s = Open("<ApplyProbe id='p'/>");
            var probe = s.Get("p").GameObject.GetComponent<EnableProbe>();

            Assert.AreEqual(true, probe.OpeningAtEnable);
        }

        [Test]
        public void A_factor_scale_known_before_the_activation_does_not_apply_the_screen_twice()
        {
            // A subtree built while the Screen is applied registers its factor scale before the activation — the one
            // case where the gate that turns a canvas resize into a full ReSolve is already open when the tree goes live.
            var s = Open("<VStack width='200' height='hug'><SubtreeBuilder template='T'/><ApplyProbe id='p'/></VStack>",
                         "<Template name='T'><Text scale='2x'>factor</Text></Template>");

            Assert.AreEqual(1, ((ApplyProbe)s.Get("p")).Passes);
        }
    }
}
