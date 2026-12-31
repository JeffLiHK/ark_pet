using System.Drawing;
using System.Collections.Generic;

namespace ArkPet.Core.Tests;

[TestClass]
public sealed class PetMovementTests
{
    private static readonly WalkState _walking = new(Available: true, FreeMode: true, CanWalk: true, ManualLoop: false);

    [TestMethod]
    public void PressAndTapDuringChaseKeepTheTargetAndResumeThroughSpeech()
    {
        var movement = new PetMovement<Point>(_ => true);
        var target = new Point(130, 30);
        Assert.IsTrue(movement.TryBeginActivity(DesktopActivity.Chase));
        Assert.IsTrue(movement.TryStartGoal(_walking, DesktopActivity.Chase, target, _ => Assert.Fail()));

        var held = _walking with { Pressed = true };
        Assert.AreEqual(WalkDecision.Pause, movement.Chase(held));
        Assert.AreEqual(WalkDecision.Pause, movement.AdvanceGoal(held));
        Assert.IsTrue(movement.KeepWalkingOnTap(freeWalk: false, canWalk: true));

        var released = _walking with { Hovered = true, Reaction = PetReaction.Breeze, Speaking = true };
        Assert.AreEqual(WalkDecision.Continue, movement.Chase(released));
        Assert.AreEqual(WalkDecision.Continue, movement.AdvanceGoal(released));
        Assert.AreEqual(target, movement.Goal?.Target);
    }

    [TestMethod]
    public void DragCancelsOnlyTheCurrentGoalOnceEvenWhenTheOwnerAlsoCancels()
    {
        var movement = new PetMovement<Point>(_ => true);
        var other = new object();
        var results = new List<WalkResult>();
        Assert.IsTrue(movement.TryBeginActivity(DesktopActivity.Chase));
        Assert.IsTrue(movement.TryStartGoal(_walking, DesktopActivity.Chase, new Point(60, 80), result =>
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
        var movement = new PetMovement<Point>(_ => true);
        var manual = _walking with { ManualLoop = true };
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
        var movement = new PetMovement<Point>(_ => true);
        var hover = _walking with { Hovered = true };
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
    public void FullInteractionPausesFreeWalkingAndKeepsTheCurrentDestination()
    {
        var movement = new PetMovement<Point>(_ => true);
        Assert.IsTrue(movement.TryStartGoal(_walking, new object(), new Point(42, 10), _ => Assert.Fail()));
        var goal = movement.Goal;
        var clip = _walking with { Reaction = PetReaction.Clip, Speaking = true };

        Assert.AreEqual(WalkDecision.Pause, clip.Roaming);
        Assert.AreEqual(WalkDecision.Pause, movement.AdvanceGoal(clip));
        Assert.IsTrue(clip.AllowsGravity);
        Assert.AreEqual(WalkDecision.Cancel, (clip with { MenuOpen = true }).Roaming);

        var speech = clip with { Reaction = PetReaction.None };
        Assert.AreEqual(WalkDecision.Continue, speech.Roaming);
        Assert.AreEqual(WalkDecision.Continue, movement.AdvanceGoal(speech));
        Assert.AreSame(goal, movement.Goal);
    }

    [TestMethod]
    public void AReactionClipPausesBothChaseAndItsCurrentGoalUntilPlaybackEnds()
    {
        var movement = new PetMovement<Point>(_ => true);
        Assert.IsTrue(movement.TryBeginActivity(DesktopActivity.Chase));
        Assert.IsTrue(movement.TryStartGoal(_walking, DesktopActivity.Chase, new Point(130, 30), _ => Assert.Fail()));
        var goal = movement.Goal;

        var clip = _walking with { Reaction = PetReaction.Clip };
        Assert.AreEqual(WalkDecision.Pause, movement.Chase(clip));
        Assert.AreEqual(WalkDecision.Pause, movement.AdvanceGoal(clip));
        Assert.AreEqual(WalkDecision.Continue, movement.AdvanceGoal(_walking));
        Assert.AreSame(goal, movement.Goal);
    }

    [TestMethod]
    [DataRow(4, 0)]
    [DataRow(0, -6)]
    public void CrossingTheDragThresholdCancelsExactlyOnce(int dx, int dy)
    {
        var movement = new PetMovement<Point>(_ => true);
        var start = new Point(-100, 75);
        var results = new List<WalkResult>();
        Assert.IsTrue(movement.TryBeginActivity(DesktopActivity.Chase));
        Assert.IsTrue(movement.TryStartGoal(_walking, DesktopActivity.Chase, new Point(20, 10), results.Add));

        Assert.IsFalse(movement.TryBeginDrag(start, new(-97, 70), 4, 6));
        Assert.IsNotNull(movement.Goal);
        Assert.IsTrue(movement.TryBeginDrag(start, new(start.X + dx, start.Y + dy), 4, 6));
        Assert.IsNull(movement.Goal);
        Assert.IsTrue(movement.EndActivity(DesktopActivity.Chase));
        Assert.IsFalse(movement.TryBeginDrag(start, new(50, 110), 4, 6));
        Assert.IsFalse(movement.CanAcceptGoal(_walking));
        CollectionAssert.AreEqual(new[] { WalkResult.Cancelled }, results);
        movement.EndGesture();
        Assert.IsFalse(movement.IsDragging);
        Assert.IsTrue(movement.CanAcceptGoal(_walking));
    }

    [TestMethod]
    public void PressDuringFurnitureWalkKeepsTheClaimUntilDragOrArrival()
    {
        var movement = new PetMovement<Point>(_ => true);
        var state = _walking with { FreeMode = false };
        Assert.IsTrue(movement.TryBeginActivity(DesktopActivity.Furniture));
        Assert.IsTrue(movement.TryStartGoal(state, DesktopActivity.Furniture, new Point(50, 60),
            _ => { }, WalkPurpose.FurnitureInvitation));
        var held = state with { Pressed = true };
        Assert.AreEqual(WalkDecision.Pause, movement.AdvanceGoal(held));
        Assert.IsTrue(movement.CanContinueFurniture(held, WalkPurpose.FurnitureInvitation));
        Assert.AreEqual(WalkDecision.Continue, movement.AdvanceGoal(state));
        movement.FinishGoal(movement.Goal!, WalkResult.Arrived);
        Assert.IsFalse(movement.CanContinueFurniture(held, WalkPurpose.FurnitureInvitation));
    }
}
