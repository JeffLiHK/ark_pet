using System.Drawing;

namespace ArkPet.Core.Tests;

[TestClass]
public sealed class RaceSetupTests
{
    [TestMethod]
    [DataRow(640, false)]
    [DataRow(647, false)]
    [DataRow(648, true)]
    public void StartRequiresAtLeastOneHundredDipBetweenTheMargins(int width, bool canStart)
    {
        var plan = RacePlan.Measure(new Rectangle(-640, 0, width, 800), 1,
            [new RaceCandidate(250, 200), new RaceCandidate(200, 180)]);

        Assert.AreEqual(3, plan.Capacity);
        Assert.AreEqual(canStart, plan.CanStart);
        if (canStart)
        {
            Assert.AreEqual(-366d, plan.Left);
            Assert.AreEqual(12, plan.Top);
            Assert.AreEqual(776, plan.Height);
            Assert.AreEqual(100d, plan.DistanceDip);
        }
    }

    [TestMethod]
    public void RecheckingTheSameSelectionDetectsLostEligibilityAndChangesInScale()
    {
        var work = new Rectangle(0, 0, 1200, 600);
        var first = new RaceCandidate(150, 140);
        var other = new RaceCandidate(155, 145);
        var uncheckedPet = new RaceCandidate(590, 420, Selected: false);

        Assert.IsTrue(RacePlan.Measure(work, 1, [first, other, uncheckedPet]).CanStart);
        Assert.IsFalse(RacePlan.Measure(work, 1, [first, other with { Eligible = false }]).CanStart);
        Assert.IsFalse(RacePlan.Measure(work, 2, [first, other]).CanStart);
        Assert.IsFalse(RacePlan.Measure(work, 1, [first, uncheckedPet]).CanStart);
        Assert.IsFalse(RacePlan.Measure(work, 1, []).CanStart);
    }

    [TestMethod]
    public void ReturningPetsKeepChoicesUntilRemovedFromTheDesktop()
    {
        var roster = new RaceRoster<string>();
        var original = roster.Refresh(["pet"], _ => "First")[0];
        original.Selected = false;
        original.Label = "Tea";

        Assert.IsEmpty(roster.Refresh(["pet"], _ => null));
        var returning = roster.Refresh(["pet"], _ => "After outfit change")[0];
        Assert.AreEqual("After outfit change", returning.Name);
        Assert.IsFalse(returning.Selected);
        Assert.AreEqual("Tea", returning.Label);

        roster.Refresh([], _ => null);
        var replacement = roster.Refresh(["pet"], _ => "Replacement")[0];
        Assert.IsTrue(replacement.Selected);
        Assert.AreEqual(string.Empty, replacement.Label);
    }
}
