using System;
using System.Windows.Controls;
using ArkPet.Windows.Media;

namespace ArkPet.Windows.Desktop;

public partial class PetWindow
{
    internal event EventHandler? ManualActionChanged;
    internal ManualPetAction SelectedManualAction => _player.SelectedManualAction;
    internal bool CanChangeManualAction => HasOutfit && !HasDesktopActivity;
    internal string? ManualActionUnavailableReason => HasDesktopActivity ? "目前的桌面活動正在控制動作" : null;

    internal bool TrySetManualAction(ManualPetAction action)
    {
        if (!CanChangeManualAction || !_player.SupportsManualAction(action))
        {
            return false;
        }
        if (action == ManualPetAction.Interact)
        {
            return _player.PlayManualInteraction();
        }
        if (_player.SelectedManualAction == action)
        {
            return true;
        }

        if (action != ManualPetAction.Free)
        {
            EndAutoYield(restore: false);
            CancelGoalWalk();
            EndScreenEdgeActivity(restore: false);
            _idleCompanionRest = false;
        }
        _player.SetManualLoop(action);
        PauseRoaming();
        RefreshRoaming();
        return true;
    }

    private void RefreshManualActionMenu()
    {
        ManualActionItem.IsEnabled = CanChangeManualAction;
        ManualActionItem.ToolTip = ManualActionUnavailableReason;
        ManualActionItem.Items.Clear();
        foreach (PetActionOption action in _player.ManualActions)
        {
            var item = new MenuItem
            {
                Header = action.Name,
                IsCheckable = true,
                IsChecked = SelectedManualAction == action.Action
            };
            item.Click += (_, _) => TrySetManualAction(action.Action);
            ManualActionItem.Items.Add(item);
        }
    }

    private void NotifyManualActionChanged(object? sender, EventArgs e) =>
        ManualActionChanged?.Invoke(this, EventArgs.Empty);
}
