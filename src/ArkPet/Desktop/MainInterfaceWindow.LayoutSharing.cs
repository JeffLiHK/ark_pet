using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Screen = System.Windows.Forms.Screen;

namespace ArkPet.Windows.Desktop;

internal partial class MainInterfaceWindow
{
    private const string LayoutFileFilter = "ArkPet 桌面配置 (*.arkpet-layout.json)|*.arkpet-layout.json";
    private CancellationTokenSource? _layoutSharingOperation;
    private SharedDesktopLayout? _sharedLayout;
    private string[] _sharedLayoutDisplays = [];

    private async void ExportConfigurationClick(object sender, RoutedEventArgs e)
    {
        if (_layoutSharingOperation is not null || sender is not Button { DataContext: DesktopConfiguration configuration })
        {
            return;
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        string name = new(configuration.Name.Select(character => invalid.Contains(character) ? '_' : character).ToArray());
        var dialog = new SaveFileDialog
        {
            Title = "匯出桌面配置",
            Filter = LayoutFileFilter,
            DefaultExt = DesktopLayoutSharing.FileExtension,
            FileName = $"ArkPet-{name}{DesktopLayoutSharing.FileExtension}"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        if (!dialog.FileName.EndsWith(DesktopLayoutSharing.FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            LayoutSharingStatus.Text = $"檔名須以 {DesktopLayoutSharing.FileExtension} 結尾。";
            return;
        }

        string[] displays = GetLayoutDisplayIds();
        await RunLayoutSharingAsync("正在匯出配置…", async token =>
        {
            await Task.Run(() => DesktopLayoutSharing.WriteAsync(dialog.FileName, configuration, displays, token), token);
            return $"已匯出「{configuration.Name}」。";
        });
    }

    private async void ImportConfigurationClick(object sender, RoutedEventArgs e)
    {
        if (_layoutSharingOperation is not null)
        {
            return;
        }

        var dialog = new OpenFileDialog { Title = "匯入桌面配置", Filter = LayoutFileFilter };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        _sharedLayout = null;
        await RunLayoutSharingAsync("正在讀取配置…", async token =>
        {
            SharedDesktopLayout layout = await Task.Run(() => DesktopLayoutSharing.ReadAsync(dialog.FileName, token), token);
            token.ThrowIfCancellationRequested();
            _sharedLayout = layout;
            SharedLayoutName.Text = layout.Name;
            RefreshSharedLayoutPreview(GetLayoutDisplayIds());
            return _app.ValidateDesktopConfigurationName(layout.Name) ??
                "請核對配置後選擇儲存或套用。";
        });
    }

    private void SaveImportedConfigurationClick(object sender, RoutedEventArgs e)
    {
        if (GetImportedConfiguration() is not { } configuration)
        {
            return;
        }

        if (_app.SaveDesktopConfiguration(configuration) is { } error)
        {
            LayoutSharingStatus.Text = error;
            return;
        }

        _sharedLayout = null;
        LayoutSharingStatus.Text = $"已儲存「{configuration.Name}」。";
        RefreshLayoutPage();
    }

    private async void ApplyImportedConfigurationClick(object sender, RoutedEventArgs e)
    {
        if (GetImportedConfiguration() is not { } configuration)
        {
            return;
        }

        await RunLayoutSharingAsync($"正在套用「{configuration.Name}」…", async token =>
        {
            if (await _app.ApplyDesktopConfigurationAsync(configuration, token) is { } error)
            {
                return error;
            }

            _sharedLayout = null;
            return $"已套用「{configuration.Name}」。";
        });
    }

    private DesktopConfiguration? GetImportedConfiguration()
    {
        if (_layoutSharingOperation is not null || _sharedLayout is not { } layout)
        {
            return null;
        }
        string name = SharedLayoutName.Text.Trim();
        if (_app.ValidateDesktopConfigurationName(name) is { } error)
        {
            LayoutSharingStatus.Text = error;
            return null;
        }

        string[] displays = GetLayoutDisplayIds();
        if (!displays.SequenceEqual(_sharedLayoutDisplays, StringComparer.OrdinalIgnoreCase))
        {
            RefreshSharedLayoutPreview(displays);
            LayoutSharingStatus.Text = "螢幕已變更，請再次確認預覽。";
            return null;
        }

        return DesktopLayoutSharing.ToLocal(layout, name, displays);
    }

    private void CancelLayoutSharingClick(object sender, RoutedEventArgs e)
    {
        if (_layoutSharingOperation is { } operation)
        {
            operation.Cancel();
        }
        else
        {
            _sharedLayout = null;
            LayoutSharingStatus.Text = string.Empty;
        }
        RefreshLayoutSharingControls();
    }

    private async Task RunLayoutSharingAsync(string status, Func<CancellationToken, Task<string>> action)
    {
        using var operation = new CancellationTokenSource();
        _layoutSharingOperation = operation;
        LayoutSharingStatus.Text = status;
        RefreshLayoutSharingControls();
        string result;
        try
        {
            result = await action(operation.Token);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            result = "已取消操作。";
        }
        catch (InvalidDataException error)
        {
            result = error.Message;
        }
        catch (JsonException)
        {
            result = "配置檔的 JSON 格式或欄位無效。";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            result = "無法讀寫配置檔，請檢查檔案及資料夾的存取權限。";
        }
        finally
        {
            _layoutSharingOperation = null;
            if (!_closed)
            {
                RefreshLayoutSharingControls();
            }
        }
        if (!_closed)
        {
            LayoutSharingStatus.Text = result;
        }
    }

    private void RefreshSharedLayoutPreview(string[] displays)
    {
        SharedDesktopLayout layout = _sharedLayout!;
        _sharedLayoutDisplays = displays;
        OutfitKey[] missing = layout.Pets.Select(pet => pet.Outfit).Distinct().Where(outfit =>
            !_app.InstalledPacks.Any(pack => StringComparer.OrdinalIgnoreCase.Equals(pack.Id, outfit.CharacterId) &&
                pack.Outfits.Any(candidate => candidate.Id == outfit.OutfitId))).ToArray();
        string[] mapping = layout.Pets.SelectMany(pet => new[] { pet.Position?.Display, pet.Activity.Display })
            .OfType<int>().Distinct().Order().Select(ordinal =>
            {
                int target = DesktopLayoutSharing.ResolveDisplay(ordinal, displays.Length);
                string fallback = target == ordinal ? string.Empty : "（原序位不存在）";
                return $"{LayoutDisplayName(ordinal)} → 本機{LayoutDisplayName(target)}{fallback}";
            }).ToArray();
        SharedLayoutSummary.Text = $"{layout.Name} · {layout.Pets.Length} 隻小人";
        SharedLayoutMissingOutfits.Text = missing.Length == 0 ? string.Empty :
            $"缺少造型：{string.Join("、", missing.Select(outfit => $"{outfit.CharacterId} / {outfit.OutfitId}"))}";
        SharedLayoutScreenMapping.Text = mapping.Length == 0 ? string.Empty : string.Join("\n", mapping);
    }

    private void RefreshLayoutSharingControls()
    {
        bool busy = _layoutSharingOperation is not null;
        bool idle = !busy && !_app.ApplyingDesktopConfiguration;
        ImportLayoutButton.IsEnabled = SavedConfigurations.IsEnabled = idle;
        SharedLayoutPreview.Visibility = ShowWhen(_sharedLayout is not null);
        SharedLayoutPreview.IsEnabled = idle;
        CancelLayoutSharing.Visibility = ShowWhen(busy || _sharedLayout is not null);
        CancelLayoutSharing.IsEnabled = _layoutSharingOperation?.IsCancellationRequested != true;
    }

    private static string[] GetLayoutDisplayIds()
    {
        string[] displays = Screen.AllScreens.OrderByDescending(screen => screen.Primary)
            .ThenBy(screen => screen.Bounds.Left).ThenBy(screen => screen.Bounds.Top)
            .ThenBy(screen => screen.DeviceName, StringComparer.OrdinalIgnoreCase)
            .Select(screen => screen.DeviceName).ToArray();
        return displays.Length == 0 ? [Screen.FromPoint(System.Drawing.Point.Empty).DeviceName] : displays;
    }

    private static string LayoutDisplayName(int ordinal) => ordinal == 0 ? "主螢幕" : $"次要螢幕 {ordinal}";
}
