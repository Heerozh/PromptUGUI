using System;
using System.Collections;
using LitMotion;
using NUnit.Framework;
using PromptUGUI.Application;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;
using Screen = PromptUGUI.Application.Screen;

namespace PromptUGUI.Tests.PlayMode.Controls
{
    /// <summary>
    /// An <c>&lt;Animation&gt;</c> still running when its nodes are destroyed without a Screen.Close(). The motion's
    /// <c>.AddTo</c> link cancels from OnDestroy, which Unity sends only to objects that have been active: a loop in a
    /// subtree that was never shown used to write to a destroyed CanvasGroup every frame until Play mode ended.
    /// </summary>
    public class AnimationDestroyedWithoutClosePlayTests
    {
        private const string Loop = "<Animation id='a' on='loop' fade='0.1:1' duration='0.2s'><Frame/></Animation>";

        private int _errors;
        private Action<Exception> _handler;

        [SetUp]
        public void SetUp()
        {
            UI.ResetForTests();
            _errors = 0;
            _handler = MotionDispatcher.GetUnhandledExceptionHandler();
            MotionDispatcher.RegisterUnhandledExceptionHandler(_ => _errors++);
        }

        [TearDown]
        public void TearDown()
        {
            UI.ResetForTests();
            MotionDispatcher.Clear();   // a motion that got away would fail every test after this one
            MotionDispatcher.RegisterUnhandledExceptionHandler(_handler);
        }

        private static Screen Open(string body)
        {
            UI.LoadDocument("t", "<?xml version='1.0' encoding='utf-8'?><PromptUGUI version='1'>"
                + "<Template name='Row'>" + Loop + "</Template><Screen name='S'>" + body + "</Screen></PromptUGUI>");
            return UI.Open("S");
        }

        private static IEnumerator Frames(int count)
        {
            for (var i = 0; i < count; i++) yield return null;
        }

        [UnityTest]
        public IEnumerator Loop_in_a_never_shown_block_stops_when_its_scene_unloads()
        {
            var home = SceneManager.GetActiveScene();
            var scene = SceneManager.CreateScene("never-shown");
            SceneManager.SetActiveScene(scene);
            Open("<Toggle id='t' isOn='true'>t</Toggle><Show on='unchecked@t' anchor='stretch'>" + Loop + "</Show>");
            SceneManager.SetActiveScene(home);
            yield return Frames(2);

            var unload = SceneManager.UnloadSceneAsync(scene);
            while (!unload.isDone) yield return null;
            yield return Frames(5);

            Assert.AreEqual(0, _errors);
        }

        [UnityTest]
        public IEnumerator Loop_hidden_from_the_start_stops_when_the_root_is_destroyed()
        {
            var screen = Open(Loop.Replace("id='a'", "id='a' hidden='true'"));
            yield return Frames(2);

            Object.Destroy(screen.RootGameObject);
            yield return Frames(5);

            Assert.AreEqual(0, _errors);
        }

        [UnityTest]
        public IEnumerator Loop_in_a_runtime_subtree_of_a_hidden_host_stops_when_the_root_is_destroyed()
        {
            var screen = Open("<Frame id='host' hidden='true' anchor='stretch'/>");
            screen.Instantiate("Row", screen.Get("host"));
            yield return Frames(2);

            Object.Destroy(screen.RootGameObject);
            yield return Frames(5);

            Assert.AreEqual(0, _errors);
        }

        [UnityTest]
        public IEnumerator Reveal_running_when_the_root_is_destroyed_settles_without_an_error()
        {
            // Cancelling a reveal runs its settle callback — here on a tree that is being destroyed.
            var screen = Open("<VStack anchor='top-left' width='200' height='400'>"
                + "<Animation on='open' reveal='y' duration='10s'>"
                + "<VStack width='200'><Btn height='44'/></VStack></Animation></VStack>");
            yield return Frames(2);

            Object.Destroy(screen.RootGameObject);
            yield return Frames(5);

            Assert.AreEqual(0, _errors);
        }

        [UnityTest]
        public IEnumerator Loop_whose_never_shown_node_alone_is_destroyed_reports_one_error()
        {
            // The Screen stays open and is not told, so the motion does hit the destroyed CanvasGroup — once.
            var screen = Open("<Frame id='host' hidden='true' anchor='stretch'>" + Loop + "</Frame>");
            yield return Frames(2);

            Object.Destroy(screen.Get("host").GameObject);
            yield return Frames(5);

            Assert.AreEqual(1, _errors);
        }
    }
}
