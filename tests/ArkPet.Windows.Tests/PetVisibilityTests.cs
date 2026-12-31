using ArkPet.Windows.Desktop;

namespace ArkPet.Windows.Tests;

[TestClass]
public sealed class PetVisibilityTests
{
    [TestMethod]
    public void RestoringPinnedWindowRespectsManualAndScenarioVisibility()
    {
        var pinned = new PetVisibility(HasOutfit: true, WantsVisible: true, ScenarioHidden: false, PinHidesPet: true);
        Assert.IsFalse(pinned.IsShown);
        Assert.AreEqual("隨釘選視窗隱藏", pinned.Status);
        Assert.IsTrue(pinned.WantsVisible);

        var restored = pinned with { PinHidesPet = false };
        Assert.IsTrue(restored.IsShown);
        Assert.AreEqual("顯示中", restored.Status);
        foreach (var state in new[] { pinned, restored })
        {
            var scenario = state with { ScenarioHidden = true };
            Assert.IsFalse(scenario.IsShown);
            Assert.AreEqual("情境已隱藏", scenario.Status);
            var hidden = state with { WantsVisible = false };
            Assert.IsFalse(hidden.IsShown);
            Assert.AreEqual("已隱藏", hidden.Status);
            var unloaded = state with { HasOutfit = false };
            Assert.IsFalse(unloaded.IsShown);
            Assert.AreEqual("尚未載入造型", unloaded.Status);
        }
    }
}
