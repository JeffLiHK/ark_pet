using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ArkPet.Windows.Desktop;
using ArkPet.Windows.Media;

namespace ArkPet.Windows;

public partial class App
{
    private async Task CheckStartupProgramUpdateAsync(CancellationToken token)
    {
        ReleaseCheck? result = await TryCheckStartupReleaseAsync(() => ReleaseUpdater.CheckAsync(token));
        if (!_exiting && !token.IsCancellationRequested && result?.Notes is { } notes)
        {
            string message = AppendPrtsNoticeOverride(result.Message);
            var notice = new NoticeWindow("程式更新", message, automatic: true);
            await notice.ShowUpdateAsync(notes, "下載更新並重新啟動",
                result.Update is not null && ReleaseUpdater.CanInstall ? () => InstallProgramUpdateAsync(result) : null, token);
        }
    }

    private async Task InstallProgramUpdateAsync(ReleaseCheck result)
    {
        OpenMainInterface();
        if (_mainInterface is { } window)
        {
            await window.InstallStartupUpdateAsync(result);
        }
    }

    private async Task CheckStartupAssetUpdateAsync(AssetInstallation installed, CancellationToken token)
    {
        AssetReleaseCheck? result = await TryCheckStartupReleaseAsync(() => AssetReleaseUpdater.CheckAsync(installed, token));
        if (!_exiting && !token.IsCancellationRequested && result?.Notes is { } notes)
        {
            if (result.Update is { } update && AssetReleaseUpdater.Pending?.Version >= update.Manifest.AssetVersion)
            {
                return;
            }
            string message = AppendPrtsNoticeOverride(result.Message);
            var notice = new NoticeWindow("資源更新", message, automatic: true);
            await notice.ShowUpdateAsync(notes, "下載資源更新",
                result.Update is { } available ? () => InstallAssetsAsync(available) : null, token);
        }
    }

    private async Task InstallAssetsAsync(AssetReleaseUpdate update)
    {
        OpenMainInterface();
        if (_mainInterface is { } window)
        {
            await window.InstallStartupAssetsAsync(update);
        }
    }

    private static async Task<T?> TryCheckStartupReleaseAsync<T>(Func<Task<T>> check) where T : class
    {
        try
        {
            return await check();
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException ||
            CharacterPack.IsAssetError(error))
        {
            return null;
        }
    }
}
