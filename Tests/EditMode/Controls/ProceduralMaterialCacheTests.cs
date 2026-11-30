using NUnit.Framework;
using PromptUGUI.Application;
using PromptUGUI.Controls.Internal;
using PromptUGUI.Parser;
using UnityEngine;

namespace PromptUGUI.Tests.EditMode.Controls
{
    /// <summary>
    /// <see cref="ProceduralMaterialCache"/> shares one material per parameter set and counts who holds it: a set
    /// stays live while anyone does and goes back to the spares when the last one lets go.
    /// </summary>
    public class ProceduralMaterialCacheTests
    {
        [SetUp] public void SetUp() => UI.ResetForTests();
        [TearDown] public void TearDown() => UI.ResetForTests();

        private static PanelParams Params(Color fill) =>
            new(ColorSpec.Solid(fill), ColorSpec.Solid(Color.clear), ColorSpec.Solid(Color.white),
                ColorSpec.Solid(Color.white), RadiusParser.Parse("6"), borderWidth: 0f, glowSize: 0f,
                innerGlowSize: 0f);

        [Test]
        public void The_same_parameters_share_one_material_until_the_last_holder_lets_go()
        {
            var before = ProceduralMaterialCache.LiveMaterialCount;
            var p = Params(Color.red);

            var a = ProceduralMaterialCache.Acquire(p);
            var b = ProceduralMaterialCache.Acquire(Params(Color.red));
            Assert.AreSame(a, b);
            Assert.AreEqual(before + 1, ProceduralMaterialCache.LiveMaterialCount);

            ProceduralMaterialCache.Release(p);
            Assert.AreEqual(before + 1, ProceduralMaterialCache.LiveMaterialCount, "still held once");

            ProceduralMaterialCache.Release(p);
            Assert.AreEqual(before, ProceduralMaterialCache.LiveMaterialCount, "the last holder let go");
        }

        [Test]
        public void Different_parameters_get_different_materials()
        {
            var a = ProceduralMaterialCache.Acquire(Params(Color.red));
            var b = ProceduralMaterialCache.Acquire(Params(Color.blue));

            Assert.AreNotSame(a, b);
            ProceduralMaterialCache.Release(Params(Color.red));
            ProceduralMaterialCache.Release(Params(Color.blue));
        }

        [Test]
        public void A_released_material_is_reused_for_the_next_new_set()
        {
            var a = ProceduralMaterialCache.Acquire(Params(Color.red));
            ProceduralMaterialCache.Release(Params(Color.red));

            var b = ProceduralMaterialCache.Acquire(Params(Color.green));

            Assert.AreSame(a, b, "taken from the spares, reconfigured for the new set");
            ProceduralMaterialCache.Release(Params(Color.green));
        }

        [Test]
        public void Releasing_a_set_nobody_holds_does_nothing()
        {
            var before = ProceduralMaterialCache.LiveMaterialCount;

            ProceduralMaterialCache.Release(Params(Color.yellow));

            Assert.AreEqual(before, ProceduralMaterialCache.LiveMaterialCount);
        }

        [Test]
        public void Equal_parameters_hash_alike()
        {
            Assert.AreEqual(Params(Color.red).GetHashCode(), Params(Color.red).GetHashCode());
            Assert.AreEqual(default(PanelParams).GetHashCode(), default(PanelParams).GetHashCode());
        }
    }
}
