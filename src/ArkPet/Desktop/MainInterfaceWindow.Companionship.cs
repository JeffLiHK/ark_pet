using System;
using System.Windows;

namespace ArkPet.Windows.Desktop;

internal partial class MainInterfaceWindow
{
    internal void RefreshCompanionship()
    {
        if (_closed)
        {
            return;
        }

        bool enabled = _app.CompanionshipEnabled;
        CompanionshipOption.IsChecked = enabled;
        CompanionshipBadges.IsChecked = _app.ShowCompanionshipBadges;
        CompanionshipVoice.IsChecked = _app.PreferTrustVoice;
        CompanionshipVoice.IsEnabled = enabled;
        CompanionshipStatus.Text = _app.CompanionshipSaveFailed ? "無法儲存陪伴紀錄。請確認本機資料目錄可寫入。" : string.Empty;
        if (SelectedPet?.Session.Pack is not { } pack)
        {
            CompanionshipSummary.Text = string.Empty;
            return;
        }

        CompanionRecord record = _app.GetCompanionship(pack.Id);
        TimeSpan time = record.Duration;
        string summary = $"{pack.DisplayName} · {(long)time.TotalHours} 小時 {time.Minutes} 分鐘 · 摸摸 {record.Touches:N0} 次";
        if (_app.ShowCompanionshipBadges && record.HasBadge)
        {
            summary += $"\n★ 陪伴 {record.TimeMilestones}/3 · 摸摸 {record.TouchMilestones}/3";
        }
        CompanionshipSummary.Text = summary;
    }

    private void CompanionshipOptionChanged(object sender, RoutedEventArgs e) => _app.SetCompanionshipPreferences(
        CompanionshipOption.IsChecked == true, CompanionshipBadges.IsChecked == true,
        CompanionshipVoice.IsChecked == true);

    private void ClearCompanionshipClick(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "要清除所有角色的陪伴時間、摸摸次數及里程碑嗎？", "陪伴紀錄",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
        {
            _app.ClearCompanionship();
        }
    }

    private void PhotoTrustStickersChanged(object sender, RoutedEventArgs e) => RefreshPhotoPreview();

    private void RefreshBattleEasterEgg(PetWindow window)
    {
        BattleEasterEggOption.IsChecked = window.BattleEasterEggEnabled;
        BattleEasterEggOption.IsEnabled = window.HasBattleAnimation;
        PlayBattleAnimation.IsEnabled = window.HasBattleAnimation && window.BattleEasterEggEnabled;
        BattleAnimationStatus.Text = window.HasBattleAnimation ? string.Empty : "這套造型沒有可用的戰鬥動作。";
    }

    private void BattleEasterEggChanged(object sender, RoutedEventArgs e) =>
        SelectedPet?.Window.SetBattleEasterEgg(BattleEasterEggOption.IsChecked == true);

    private void PlayBattleAnimationClick(object sender, RoutedEventArgs e)
    {
        if (SelectedPet?.Window is { } window)
        {
            BattleAnimationStatus.Text = window.PlayBattleTowardCursor() ? "正在播放戰鬥動作。" :
                "目前無法播放。請在日常情境中等待小人完成活動及 30 秒冷卻。";
        }
    }
}
