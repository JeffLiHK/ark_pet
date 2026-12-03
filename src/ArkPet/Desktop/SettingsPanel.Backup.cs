using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace ArkPet.Windows.Desktop;

internal partial class SettingsPanel
{
    private const string BackupFilter = "ArkPet 個人備份 (*.arkpet-backup.json)|*.arkpet-backup.json";
    private App? _backupApp;
    private PersonalBackup? _backupPreview;
    private bool _backupBusy;

    internal void ConnectPersonalBackup(App app)
    {
        _backupApp = app;
        PersonalBackupStatus.Text = app.PersonalRestoreStatus ??
            (PersonalBackups.IsPending(app.PersonalBackupStore) ? "已排程，下次由你啟動 ArkPet 時套用。" : string.Empty);
        RefreshPersonalBackup();
    }

    private async void ExportPersonalBackupClick(object sender, RoutedEventArgs e)
    {
        if (_backupBusy || _backupApp is not { } app)
        {
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "匯出個人備份",
            Filter = BackupFilter,
            DefaultExt = PersonalBackups.FileExtension,
            FileName = $"ArkPet-{DateTime.Today:yyyy-MM-dd}{PersonalBackups.FileExtension}"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            return;
        }
        if (!dialog.FileName.EndsWith(PersonalBackups.FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            PersonalBackupStatus.Text = $"檔名須以 {PersonalBackups.FileExtension} 結尾。";
            return;
        }

        PetSettings settings = app.Settings;
        await RunPersonalBackupAsync("正在匯出備份…", async token =>
        {
            await Task.Run(() => PersonalBackups.ExportAsync(dialog.FileName, settings, token), token);
            return "已匯出個人備份。";
        });
    }

    private async void SelectPersonalBackupClick(object sender, RoutedEventArgs e)
    {
        if (_backupBusy || _backupApp is not { } app)
        {
            return;
        }
        var dialog = new OpenFileDialog { Title = "選擇要還原的個人備份", Filter = BackupFilter };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            return;
        }

        _backupPreview = null;
        PetSettings current = app.Settings;
        var installedPacks = app.InstalledPacks;
        await RunPersonalBackupAsync("正在讀取備份…", async token =>
        {
            var (backup, description) = await Task.Run(async () =>
            {
                PersonalBackup data = await PersonalBackups.ReadAsync(dialog.FileName, token).ConfigureAwait(false);
                OutfitKey[] missing = data.Settings.DesktopLayout.Select(pet => pet.Outfit)
                    .Concat(data.Settings.DesktopConfigurations.SelectMany(configuration => configuration.Pets.Select(pet => pet.Outfit)))
                    .Concat(data.Settings.RotationCandidates)
                    .Distinct()
                    .Where(key => !installedPacks.Any(pack => StringComparer.OrdinalIgnoreCase.Equals(pack.Id, key.CharacterId) &&
                        pack.Outfits.Any(outfit => outfit.Id == key.OutfitId)))
                    .ToArray();
                string preview = DescribeBackup(current, data, missing);
                return (data, preview);
            }, token);
            token.ThrowIfCancellationRequested();
            _backupPreview = backup;
            PersonalBackupSummary.Text = description;
            return "請核對將被替換的資料，再確認是否還原。";
        });
    }

    private async void SchedulePersonalRestoreClick(object sender, RoutedEventArgs e)
    {
        if (_backupBusy || _backupApp is not { } app || _backupPreview is not { } backup)
        {
            return;
        }
        await RunPersonalBackupAsync("正在排程還原…", async token =>
        {
            await Task.Run(() => PersonalBackups.ScheduleAsync(app.PersonalBackupStore, backup, token), token);
            _backupPreview = null;
            app.PersonalRestoreStatus = "已排程，下次由你啟動 ArkPet 時套用。";
            return app.PersonalRestoreStatus;
        });
    }

    private async void CancelPersonalRestoreClick(object sender, RoutedEventArgs e)
    {
        if (_backupBusy || _backupApp is not { } app)
        {
            return;
        }
        await RunPersonalBackupAsync("正在取消還原排程…", async token =>
        {
            await Task.Run(() => PersonalBackups.CancelPending(app.PersonalBackupStore), token);
            app.PersonalRestoreStatus = null;
            return "已取消還原排程。";
        });
    }

    private void DismissBackupPreviewClick(object sender, RoutedEventArgs e)
    {
        _backupPreview = null;
        PersonalBackupStatus.Text = _backupApp?.PersonalRestoreStatus ?? string.Empty;
        RefreshPersonalBackup();
    }

    private async Task RunPersonalBackupAsync(string working, Func<CancellationToken, Task<string>> action)
    {
        CancellationToken token = _updates.Token;
        _backupBusy = true;
        PersonalBackupStatus.Text = working;
        RefreshPersonalBackup();
        try
        {
            string result = await action(token);
            if (!token.IsCancellationRequested)
            {
                PersonalBackupStatus.Text = result;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (InvalidDataException error)
        {
            PersonalBackupStatus.Text = error.Message;
        }
        catch (JsonException)
        {
            PersonalBackupStatus.Text = "備份的 JSON 格式或欄位無效。";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            PersonalBackupStatus.Text = "無法存取備份或設定資料夾，請檢查存取權限後重試。";
        }
        finally
        {
            _backupBusy = false;
            if (!token.IsCancellationRequested)
            {
                RefreshPersonalBackup();
            }
        }
    }

    private void RefreshPersonalBackup()
    {
        bool pending = _backupApp is { } app && PersonalBackups.IsPending(app.PersonalBackupStore);
        CancelPersonalRestore.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        PersonalBackupActions.IsEnabled = !_backupBusy && _backupApp is not null;
        PersonalBackupPreview.IsEnabled = !_backupBusy;
        PersonalBackupPreview.Visibility = _backupPreview is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string DescribeBackup(PetSettings current, PersonalBackup backup, OutfitKey[] missing)
    {
        PetSettings restored = backup.Settings;
        string missingText = missing.Length == 0 ? string.Empty :
            $"\n缺少造型（{missing.Length} 套）：{string.Join("、", missing.Take(10).Select(key => $"{key.CharacterId} / {key.OutfitId}"))}" +
            (missing.Length > 10 ? " 等。" : "。");
        return $"備份時間 {backup.ExportedAt.LocalDateTime:g}\n" +
            $"桌面小人 {current.DesktopLayout.Length} → {restored.DesktopLayout.Length}\n" +
            $"具名配置 {current.DesktopConfigurations.Length} → {restored.DesktopConfigurations.Length}\n" +
            $"語音收藏 {current.VoiceFavorites.Length} → {restored.VoiceFavorites.Length}\n" +
            $"輪值候選 {current.RotationCandidates.Length} → {restored.RotationCandidates.Length}\n" +
            "也會替換桌面記憶、輪值、外觀、播放、語音字幕及玩法偏好。" + missingText;
    }
}
