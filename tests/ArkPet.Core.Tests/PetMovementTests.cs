using System.Windows;
using ArkPet.Windows.Desktop;
using ArkPet.Windows.Media;

namespace ArkPet.Windows.Tests;

[TestClass]
public sealed class PetMovementTests
{
    private static readonly WalkState Walking = new(Available: true, FreeMode: true, CanWalk: true, ManualLoop: false);

    [TestMethod]
    public void PressAndTapDuringChaseKeepTheTargetAndResumeThroughSpeech()
    {
        var movement = new PetMovement(_ => true);
        var target = new Point(130, 30);
        Assert.IsTrue(movement.TryBeginActivity(DesktopActivity.Chase));
        Assert.IsTrue(movement.TryStartGoal(Walking, DesktopActivity.Chase, target, null, _ => Assert.Fail()));

        var held = Walking with { Pressed = true };
        Assert.AreEqual(WalkDecision.Pause, movement.Chase(held));
        Assert.AreEqual(WalkDecision.Pause, movement.AdvanceGoal(held));
        Assert.IsTrue(movement.KeepWalkingOnTap(freeWalk: false, canWalk: true));

        var released = Walking with { Hovered = true, Reaction = PetReaction.Breeze, Speaking = true };
        Assert.AreEqual(WalkDecision.Continue, movement.Chase(released));
        Assert.AreEqual(WalkDecision.Continue, movement.AdvanceGoal(released));
        Assert.AreEqual(target, movement.Goal?.Destination);
    }

    [TestMethod]
    public void DragCancelsOnlyTheCurrentGoalOnceEvenWhenTheOwnerAlsoCancels()
    {
        var movement = new PetMovement(_ => true);
        var other = new object();
        var results = new System.Collections.Generic.List<WalkResult>();
        Assert.IsTrue(movement.TryBeginActivity(DesktopActivity.Chase));
        Assert.IsTrue(movement.TryStartGoal(Walking, DesktopActivity.Chase, new Point(60, 80), null, result =>
        {
            results.Add(result);
            movement.CancelGoal(DesktopActivity.Chase);
        }));

        movement.CancelGoal(other);
        Assert.IsNotNull(movement.Goal);
        Assert.IsTrue(movement.EndActivity(DesktopActivity.Chase));
        movement.CancelGoal();
        Assert.IsNull(movement.Goal);
        Assert.IsNull(movement.Activity);
        CollectionAssert.AreEqual(new[] { WalkResult.Cancelled }, results);
    }

    [TestMethod]
    public void ManualLoopOnlyYieldsControlToAnExplicitActivity()
    {
        var movement = new PetMovement(_ => true);
        var manual = Walking with { ManualLoop = true };
        Assert.IsFalse(movement.CanAcceptGoal(manual));
        Assert.IsFalse(movement.CanAcceptGoal(manual, WalkPurpose.Yield));
        Assert.IsTrue(movement.CanAcceptGoal(manual, WalkPurpose.Chase));

        Assert.IsTrue(movement.TryBeginActivity(DesktopActivity.Chase));
        Assert.IsTrue(movement.SuspendsManualAction);
        Assert.IsFalse(movement.TryBeginActivity(DesktopActivity.Furniture));
        Assert.IsTrue(movement.CanAcceptGoal(manual));
        Assert.IsFalse(movement.EndActivity(DesktopActivity.Furniture));
        Assert.IsTrue(movement.EndActivity(DesktopActivity.Chase));
        Assert.IsFalse(movement.SuspendsManualAction);
        Assert.IsFalse(movement.CanAcceptGoal(manual));

        var stationary = manual with { FreeMode = false, CanWalk = false };
        Assert.IsFalse(movement.CanAcceptGoal(stationary, WalkPurpose.Chase));
        Assert.IsTrue(movement.CanAcceptGoal(stationary, WalkPurpose.FurnitureInvitation));
    }

    [TestMethod]
    public void HoverCannotStopSpeechOrGravityAndOnlyAClipBlocksTheNextGoal()
    {
        var movement = new PetMovement(_ => true);
        var hover = Walking with { Hovered = true };
        var speech = hover with { Speaking = true };
        var breeze = hover with { Reaction = PetReaction.Breeze };
        var clip = hover with { Reaction = PetReaction.Clip };
        Assert.AreEqual(WalkDecision.Pause, hover.Roaming);
        Assert.AreEqual(WalkDecision.Continue, speech.Roaming);
        Assert.AreEqual(WalkDecision.Continue, breeze.Roaming);
        Assert.IsTrue(speech.AllowsGravity);
        Assert.IsFalse((speech with { Pressed = true }).AllowsGravity);
        Assert.AreEqual(WalkDecision.Cancel, (speech with { MenuOpen = true }).Roaming);
        Assert.IsTrue(movement.CanAcceptGoal(speech));
        Assert.IsTrue(movement.CanAcceptGoal(breeze));
        Assert.IsFalse(movement.CanAcceptGoal(clip));

        Assert.IsTrue(movement.TryBeginActivity(DesktopActivity.Chase));
        Assert.AreEqual(WalkDecision.Pause, movement.Chase(clip));
        Assert.AreEqual(WalkDecision.Cancel, movement.Chase(speech with { Available = false }));
    }

    [TestMethod]
    public void AReactionClipPausesBothChaseAndItsCurrentGoalUntilPlaybackEnds()
    {
        var movement = new PetMovement(_ => true);
        Assert.IsTrue(movement.TryBeginActivity(DesktopActivity.Chase));
        Assert.IsTrue(movement.TryStartGoal(Walking, DesktopActivity.Chase, new Point(130, 30), null, _ => Assert.Fail()));
        var goal = movement.Goal;

        var clip = Walking with { Reaction = PetReaction.Clip };
        Assert.AreEqual(WalkDecision.Pause, movement.Chase(clip));
        Assert.AreEqual(WalkDecision.Pause, movement.AdvanceGoal(clip));
        Assert.AreEqual(WalkDecision.Continue, movement.AdvanceGoal(Walking));
        Assert.AreSame(goal, movement.Goal);
    }
}
