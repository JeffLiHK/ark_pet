using System;
using System.Drawing;

namespace ArkPet.Core;

internal enum DesktopActivity
{
    Furniture,
    Chase,
    Race
}

internal enum WalkResult
{
    Arrived,
    Cancelled,
    Unreachable
}

internal enum WalkDecision
{
    Continue,
    Pause,
    Cancel
}

internal enum WalkPurpose
{
    Automatic,
    Yield,
    Chase,
    FurnitureInvitation
}

internal enum PetReaction
{
    None,
    Breeze,
    Clip
}

internal readonly record struct WalkState(bool Available, bool FreeMode, bool CanWalk, bool ManualLoop)
{
    internal bool Pressed { get; init; }
    internal bool Hovered { get; init; }
    internal bool Speaking { get; init; }
    internal PetReaction Reaction { get; init; }
    internal bool MenuOpen { get; init; }
    internal bool AnimationsDisabled { get; init; }

    internal bool AllowsGravity => !Pressed && !MenuOpen;
    internal bool PausesForHover => Hovered && Reaction == PetReaction.None && !Speaking;
    internal bool CanChooseNext => Reaction != PetReaction.Clip;
    internal bool PausesTargeting => Pressed || !CanChooseNext;
    internal WalkDecision Roaming => AnimationsDisabled || MenuOpen ? WalkDecision.Cancel :
        PausesTargeting || PausesForHover ? WalkDecision.Pause : WalkDecision.Continue;

    internal bool CanTravel(WalkPurpose purpose) => Available && !MenuOpen && !AnimationsDisabled &&
        (purpose is WalkPurpose.Yield or WalkPurpose.FurnitureInvitation || FreeMode && CanWalk);
}

internal sealed class PetMovement<TTarget>(Func<TTarget, bool> isWithinReach)
{
    internal sealed record WalkGoal(object Owner, TTarget Target, Action<WalkResult> OnFinished, WalkPurpose Purpose);

    internal DesktopActivity? Activity { get; private set; }
    internal bool SuspendsManualAction => Activity.HasValue;
    internal WalkGoal? Goal { get; private set; }
    internal bool IsDragging { get; private set; }
    internal event Action? GoalStopped;

    internal bool TryBeginDrag(Point start, Point cursor, int dragWidth, int dragHeight)
    {
        if (IsDragging || (Math.Abs(cursor.X - start.X) < dragWidth && Math.Abs(cursor.Y - start.Y) < dragHeight))
        {
            return false;
        }
        IsDragging = true;
        CancelGoal();
        return true;
    }

    internal void EndGesture() => IsDragging = false;

    internal bool TryBeginActivity(DesktopActivity activity)
    {
        if (Activity.HasValue)
        {
            return false;
        }
        Activity = activity;
        return true;
    }

    internal bool EndActivity(DesktopActivity? expected)
    {
        if (Activity is null || (expected.HasValue && expected != Activity))
        {
            return false;
        }
        Activity = null;
        CancelGoal();
        return true;
    }

    internal void CancelGoal(object? owner = null)
    {
        if (Goal is { } goal && (owner is null || Equals(goal.Owner, owner)))
        {
            FinishGoal(goal, WalkResult.Cancelled);
        }
    }

    internal void FinishGoal(WalkGoal goal, WalkResult result)
    {
        // Owners can release the activity or start another walk from their completion callback.
        if (!ReferenceEquals(goal, Goal))
        {
            return;
        }
        Goal = null;
        GoalStopped?.Invoke();
        goal.OnFinished(result);
    }

    internal bool KeepWalkingOnTap(bool freeWalk, bool canWalk) => freeWalk || (Goal is not null && canWalk);

    internal bool CanAcceptGoal(WalkState state, WalkPurpose purpose = WalkPurpose.Automatic) =>
        !IsDragging && !state.PausesTargeting && state.CanTravel(purpose) && (!state.ManualLoop || SuspendsManualAction ||
            purpose is WalkPurpose.Chase or WalkPurpose.FurnitureInvitation);

    internal bool CanContinueFurniture(WalkState state, WalkPurpose purpose) =>
        Activity == DesktopActivity.Furniture && (Goal is not null
            ? AdvanceGoal(state) != WalkDecision.Cancel
            : !state.Pressed && state.CanTravel(purpose));

    internal WalkDecision Chase(WalkState state)
    {
        if (Activity != DesktopActivity.Chase)
        {
            return WalkDecision.Cancel;
        }
        if (state.PausesTargeting)
        {
            return WalkDecision.Pause;
        }
        return state.CanTravel(WalkPurpose.Chase) ? WalkDecision.Continue : WalkDecision.Cancel;
    }

    internal bool TryStartGoal(WalkState state, object owner, TTarget target,
        Action<WalkResult> onFinished, WalkPurpose purpose = WalkPurpose.Automatic)
    {
        if (Goal is not null || (Activity is { } activity && !Equals(activity, owner)) ||
            !CanAcceptGoal(state, purpose) || !isWithinReach(target))
        {
            return false;
        }
        Goal = new WalkGoal(owner, target, onFinished, purpose);
        return true;
    }

    internal WalkDecision AdvanceGoal(WalkState state)
    {
        if (Goal is null)
        {
            return WalkDecision.Cancel;
        }
        if (Activity == DesktopActivity.Chase)
        {
            return Chase(state);
        }
        if (state.PausesTargeting)
        {
            return WalkDecision.Pause;
        }
        return state.CanTravel(Goal.Purpose) ? WalkDecision.Continue : WalkDecision.Cancel;
    }
}
