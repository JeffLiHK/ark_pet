using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ArkPet.Windows.Media;

namespace ArkPet.Windows.Desktop;

internal partial class SettingsWindow
{
    private Func<AssetSnapshot?>? _cleanupArtwork;
    private CancellationTokenSource? _cleanupOperation;
    private CacheChoice[] _cacheChoices = [];

    internal void ConnectResourceCleanup(App app) => _cleanupArtwork = () => app.ActiveArtwork;

    private async void ScanCache(object sender, RoutedEventArgs e)
    {
        if (_cleanupOperation is not null)
        {
            return;
        }

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_updates.Token);
        AssetSnapshot? artwork = _cleanupArtwork?.Invoke();
        BeginCacheOperation(operation, "正在掃描已下載的配音和模型影格…");
        try
        {
            ResourceCleanup.Candidate[] candidates =
                await Task.Run(() => ResourceCleanup.ScanAsync(artwork, operation.Token), operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            _cacheChoices = candidates.Select(candidate => new CacheChoice(candidate)).ToArray();
            CacheCandidates.ItemsSource = _cacheChoices;
            CacheCleanupStatus.Text = _cacheChoices.Length == 0
                ? "沒有符合條件的快取。未使用時間須超過 30 天。"
                : "可取消勾選要保留的項目。確認後會逐項重新檢查。";
            if (_cacheChoices.Length > 0)
            {
                CachePreview.Visibility = Visibility.Visible;
                ConfirmCacheButton.IsEnabled = true;
            }
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            CacheCleanupStatus.Text = "已取消掃描。";
        }
        catch (Exception error) when (CharacterPack.IsAssetError(error))
        {
            CacheCleanupStatus.Text = "掃描失敗，" + error.Message;
        }
        finally
        {
            FinishCacheOperation();
        }
    }

    private void CacheSelectionChanged(object sender, RoutedEventArgs e) =>
        ConfirmCacheButton.IsEnabled = _cacheChoices.Any(choice => choice.Selected);

    private void CloseCachePreview(object sender, RoutedEventArgs e)
    {
        ClearCachePreview();
        CacheCleanupStatus.Text = string.Empty;
    }

    private async void ConfirmCache(object sender, RoutedEventArgs e)
    {
        ResourceCleanup.Candidate[] selected = _cacheChoices.Where(choice => choice.Selected)
            .Select(choice => choice.Candidate).ToArray();
        if (_cleanupOperation is not null || selected.Length == 0)
        {
            return;
        }

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_updates.Token);
        CancellationToken updatesToken = _updates.Token;
        AssetSnapshot? artwork = _cleanupArtwork?.Invoke();
        BeginCacheOperation(operation, "正在清理。取消會在完成目前項目後生效。");
        try
        {
            ResourceCleanup.Removal[] removed =
                await Task.Run(() => ResourceCleanup.CleanAsync(artwork, selected, operation.Token));
            var report = removed.Select(result =>
                $"{result.Candidate.Display} · {result.Status}" +
                (result.Unregistered ? " · 已取消配音登記" : string.Empty) +
                (result.RemovedBytes is { } bytes ? $" · 移除 {FormatCacheBytes(bytes)}" : string.Empty) +
                (result.RemainingBytes is { } remaining ? $" · 剩餘 {FormatCacheBytes(remaining)}" : string.Empty));
            string summary = operation.IsCancellationRequested
                ? $"已取消清理。已處理 {removed.Length} / {selected.Length} 項。"
                : $"清理完成。已處理 {removed.Length} 項。";
            CacheCleanupStatus.Text = string.Join(Environment.NewLine, report.Prepend(summary));
        }
        finally
        {
            FinishCacheOperation();
            if (!updatesToken.IsCancellationRequested)
            {
                RefreshResourceControls();
                await RefreshStorageUsageAsync(updatesToken);
            }
        }
    }

    private void BeginCacheOperation(CancellationTokenSource operation, string status)
    {
        _cleanupOperation = operation;
        ClearCachePreview();
        ScanCacheButton.IsEnabled = false;
        CancelCacheButton.Visibility = Visibility.Visible;
        CancelCacheButton.IsEnabled = true;
        CacheCleanupStatus.Text = status;
    }

    private void ClearCachePreview()
    {
        CachePreview.Visibility = Visibility.Collapsed;
        CacheCandidates.ItemsSource = null;
        _cacheChoices = [];
    }

    private void FinishCacheOperation()
    {
        _cleanupOperation = null;
        ScanCacheButton.IsEnabled = true;
        CancelCacheButton.Visibility = Visibility.Collapsed;
    }

    private void CancelCache(object sender, RoutedEventArgs e)
    {
        _cleanupOperation?.Cancel();
        CancelCacheButton.IsEnabled = false;
    }

    private static string FormatCacheBytes(long bytes) => bytes >= 1_000_000_000 ? $"{bytes / 1_000_000_000d:0.##} GB" :
        bytes >= 1_000_000 ? $"{bytes / 1_000_000d:0.##} MB" :
        bytes >= 1_000 ? $"{bytes / 1_000d:0.##} KB" : $"{bytes} B";

    private sealed class CacheChoice(ResourceCleanup.Candidate candidate)
    {
        internal ResourceCleanup.Candidate Candidate { get; } = candidate;
        public bool Selected { get; set; } = true;
        public string Description => $"{Candidate.Display} · {FormatCacheBytes(Candidate.Bytes)}" +
            (Candidate.Latest is { } date
                ? $" · {(Candidate.Used ? "最近使用" : "首次觀察")} {date.ToLocalTime():yyyy-MM-dd HH:mm}"
                : string.Empty);
    }
}
