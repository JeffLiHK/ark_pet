using System;
using System.Windows;
using ArkPet.Windows.Media;

namespace ArkPet.Windows.Desktop;

internal enum DesktopActivity { Furniture, Chase, Race }
internal enum WalkResult { Arrived, Cancelled, Unreachable }
internal enum WalkDecision { Continue, Pause, Cancel }
internal enum WalkPurpose { Automatic, Yield, Chase, FurnitureInvitation }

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
        Pressed || PausesForHover ? WalkDecision.Pause : WalkDecision.Continue;

    internal bool CanTravel(WalkPurpose purpose) => Available && !MenuOpen && !AnimationsDisabled &&
        (purpose is WalkPurpose.Yield or WalkPurpose.FurnitureInvitation || FreeMode && CanWalk);
}

internal sealed class PetMovement(Func<Point, bool> isWithinReach)
{
    internal DesktopActivity? Activity { get; private set; }
    internal bool SuspendsManualAction => Activity.HasValue;
    internal WalkGoal? Goal { get; private set; }
    internal event Action? GoalStopped;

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
        !state.PausesTargeting && state.CanTravel(purpose) && (!state.ManualLoop || SuspendsManualAction ||
            purpose is WalkPurpose.Chase or WalkPurpose.FurnitureInvitation);

    internal bool CanWalkTo(WalkState state, Point destination, WalkPurpose purpose) =>
        CanAcceptGoal(state, purpose) && isWithinReach(destination);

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

    internal bool TryStartGoal(WalkState state, object owner, Point destination, DesktopSurface? support,
        Action<WalkResult> onFinished, WalkPurpose purpose = WalkPurpose.Automatic)
    {
        if (Goal is not null || (Activity is { } activity && !Equals(activity, owner)) ||
            !CanWalkTo(state, destination, purpose))
        {
            return false;
        }
        Goal = new WalkGoal(owner, destination, support, onFinished, purpose);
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
        if (state.Pressed)
        {
            return WalkDecision.Pause;
        }
        return state.CanTravel(Goal.Purpose) ? WalkDecision.Continue : WalkDecision.Cancel;
    }
}

internal sealed record WalkGoal(object Owner, Point Destination, DesktopSurface? Support, Action<WalkResult> OnFinished,
    WalkPurpose Purpose)
{
    internal double Remainder { get; set; }
}
