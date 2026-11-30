using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ArkPet.Windows.Desktop;

namespace ArkPet.Windows.Media;

internal static class ResourceCleanup
{
    private const string RemovedModelMarker = ".removed-";
    private static readonly string[] Languages = [PetSettings.Japanese, PetSettings.Mandarin];
    internal static ResourceUseHistory Usage { get; } =
        new(Path.Combine(ProjectStorage.DataDirectory, "resource-usage.json"), TimeProvider.System);

    internal static void UpdateProtection(PetSettings settings) => ResourceUsageLeases.UpdateProtection(settings);

    internal static Task<Candidate[]> ScanAsync(AssetSnapshot? artwork, CancellationToken token) =>
        WithResourceLocksAsync(() =>
        {
            PetSettings settings = ResourceUsageLeases.Settings;
            var candidates = new List<Candidate>();
            try
            {
                foreach (Entry entry in ReadEntries(artwork))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (Check(entry, settings, token) is { } candidate)
                        {
                            candidates.Add(candidate);
                        }
                    }
                    catch (Exception error) when (IsResourceError(error))
                    {
                        // A resource that cannot currently be inspected is ineligible.
                    }
                }

                return candidates.ToArray();
            }
            finally
            {
                Usage.Flush();
            }
        }, token);

    internal static async Task<Removal[]> CleanAsync(AssetSnapshot? artwork, Candidate[] selected, CancellationToken token)
    {
        var results = new List<Removal>();
        try
        {
            foreach (Candidate candidate in selected)
            {
                results.Add(await WithResourceLocksAsync(() => CleanOne(artwork, candidate), token));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }

        return results.ToArray();
    }

    private static async Task<T> WithResourceLocksAsync<T>(Func<T> action, CancellationToken token)
    {
        await AssetReleaseUpdater.InstallGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await SpineModelLibrary.Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                return action();
            }
            finally
            {
                SpineModelLibrary.Gate.Release();
            }
        }
        finally
        {
            AssetReleaseUpdater.InstallGate.Release();
        }
    }

    private static Removal CleanOne(AssetSnapshot? artwork, Candidate candidate)
    {
        try
        {
            Entry? entry = ReadEntries(artwork).FirstOrDefault(item =>
                StringComparer.OrdinalIgnoreCase.Equals(item.Path, candidate.Path));
            if (entry is null || Identity(entry) != candidate.Identity)
            {
                return new(candidate, "略過，資源已變更");
            }

            PetSettings settings = ResourceUsageLeases.Settings;
            if (Check(entry, settings, CancellationToken.None) is not { } current)
            {
                return new(candidate, "略過，資源已使用或受保護");
            }

            using IDisposable? removal = ResourceUsageLeases.TryRemove(entry.Path, settings);
            if (removal is null)
            {
                return new(candidate, "略過，資源已使用或設定已變更");
            }

            if (Identity(entry) != candidate.Identity ||
                (!entry.IsResidual && !Usage.IsExpired(Usage.Observe(entry.Path, candidate.Identity))) ||
                !ReferenceEquals(settings, ResourceUsageLeases.Settings))
            {
                return new(candidate, "略過，資源已變更或最近使用");
            }

            long bytes = current.Bytes;
            string? residual = entry.IsResidual ? entry.Path :
                entry.Language is { } language ? VoiceLibrary.Unregister(language, entry.Path) :
                DetachModel(entry.Path);
            bool unregistered = !entry.IsResidual && entry.Language is not null;
            if (residual is null)
            {
                return new(candidate, "已清理", 0, Unregistered: unregistered);
            }

            try
            {
                bytes = MeasureSafeTree(entry.Root, residual);
                Directory.Delete(residual, recursive: true);
                return new(candidate, "已清理", bytes, Unregistered: unregistered);
            }
            catch (Exception error) when (IsResourceError(error))
            {
                long? remaining = null;
                try
                {
                    remaining = Directory.Exists(residual) ? MeasureSafeTree(entry.Root, residual) : 0;
                }
                catch (Exception measureError) when (IsResourceError(measureError))
                {
                }

                return new(candidate, "有殘留，可再次掃描重試",
                    remaining.HasValue ? Math.Max(0, bytes - remaining.Value) : null, remaining, unregistered);
            }
        }
        catch (Exception error) when (IsResourceError(error))
        {
            return new(candidate, "清理失敗，" + error.Message);
        }
    }

    private static Candidate? Check(Entry entry, PetSettings settings, CancellationToken token)
    {
        if (Identity(entry) is not { } identity || ResourceUsageLeases.IsInUse(entry.Path))
        {
            return null;
        }

        if (entry.IsResidual)
        {
            return new(entry.Path, identity, entry.Display, null, false, MeasureSafeTree(entry.Root, entry.Path, token));
        }

        ResourceUseHistory.Usage usage = Usage.Observe(entry.Path, identity);
        if (!Usage.IsExpired(usage) ||
            (entry.Outfits is { } outfits && HasSavedOutfit(settings, outfits)))
        {
            return null;
        }

        if (entry.Models is { } models && !models.CanRegenerateCache(Path.GetFileName(entry.Path), token))
        {
            return null;
        }
        long bytes = MeasureSafeTree(entry.Root, entry.Path, token);
        if (entry.Language is { } language && HasFavorite(settings, entry.Path, language))
        {
            return null;
        }

        return new(entry.Path, identity, entry.Display, usage.Latest,
            usage.LastUsed == usage.Latest, bytes);
    }

    private static bool HasSavedOutfit(PetSettings settings, OutfitKey[] outfits) =>
        settings.DesktopLayout.Any(pet => outfits.Contains(pet.Outfit)) ||
        settings.DesktopConfigurations.SelectMany(config => config.Pets).Any(pet => outfits.Contains(pet.Outfit)) ||
        settings.RotationCandidates.Any(outfits.Contains) ||
        settings.DailyOutfit is { } daily && outfits.Contains(daily.Outfit);

    private static bool HasFavorite(PetSettings settings, string path, string language) =>
        settings.VoiceFavorites.Any(favorite => SpineFrameCache.IsIdentifier(favorite.CharacterId) &&
            VoiceAssets.IsLineId(favorite.LineId) &&
            File.Exists(Path.Combine(path, VoiceAssets.DirectoryName, favorite.CharacterId, language, favorite.LineId + ".mp3")));

    private static IEnumerable<Entry> ReadEntries(AssetSnapshot? artwork)
    {
        if (artwork is not null && IsSafeDirectory(ManagedCharacterAssets.RootDirectory) &&
            ManagedCharacterAssets.IsInstalledSplitResource(artwork.Installation))
        {
            string root = ManagedCharacterAssets.GetDirectory(artwork.Installation);
            foreach (CharacterPack pack in artwork.Packs)
            {
                if (pack.Models is not { } models ||
                    !Path.GetFullPath(models.CacheDirectory).Equals(Path.Combine(root, "cache", pack.Id),
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (IGrouping<string, SpineFrameCache.SourceOutfit> group in models.ModelOutfits)
                {
                    string path = models.ModelDirectory(group.Key);
                    string display = $"{pack.DisplayName} / {string.Join("、", group.Select(outfit => outfit.DisplayName))}";
                    var outfits = group.Select(outfit => new OutfitKey(pack.Id, outfit.Id)).ToArray();
                    yield return new(root, path, display, Models: models, Outfits: outfits);
                    string prefix = group.Key + RemovedModelMarker;
                    foreach (string removed in RemovedDirectories(models.CacheDirectory, prefix))
                    {
                        yield return new(root, removed, display + "（殘留）", IsResidual: true);
                    }
                }
            }
        }

        if (!IsSafeDirectory(VoiceLibrary.Root))
        {
            yield break;
        }

        foreach (string language in Languages)
        {
            string display = language == PetSettings.Japanese ? "日語下載配音" : "普通話下載配音";
            if (VoiceLibrary.GetInstalled(language) is { } installed)
            {
                yield return new(VoiceLibrary.Root, VoiceLibrary.InstallationDirectory(language, installed),
                    display, Language: language, Installation: installed.Id);
            }

            foreach (string removed in VoiceLibrary.GetRemovedDirectories(language).Concat(
                VoiceLibrary.GetSupersededDirectories(language)))
            {
                yield return new(VoiceLibrary.Root, removed, display + "（殘留）", IsResidual: true);
            }
        }
    }

    private static IEnumerable<string> RemovedDirectories(string root, string prefix) =>
        IsSafeDirectory(root) ? Directory.EnumerateDirectories(root, prefix + "*").Where(path =>
            Path.GetFileName(path) is { } name && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(name.AsSpan(prefix.Length), "N", out _)) : [];

    private static string? Identity(Entry entry) =>
        entry.IsResidual ? Directory.Exists(entry.Path) ? Path.GetFileName(entry.Path) : null :
        entry.Installation is { } installation ? installation.ToString("N") :
        SpineModelLibrary.CacheIdentity(entry.Path);

    private static string DetachModel(string path)
    {
        string removed = path + RemovedModelMarker + Guid.NewGuid().ToString("N");
        Directory.Move(path, removed);
        return removed;
    }

    internal static long MeasureSafeTree(string root, string path, CancellationToken token = default)
    {
        string fullPath = Path.GetFullPath(path);
        if (!ResourceUsageLeases.IsInside(Path.GetFullPath(root), fullPath))
        {
            throw new IOException("資源路徑位於受管目錄以外。");
        }

        ValidateDirectory(fullPath);
        long bytes = 0;
        var pending = new Stack<string>();
        pending.Push(fullPath);
        while (pending.TryPop(out string? directory))
        {
            foreach (string child in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                FileAttributes attributes = File.GetAttributes(child);
                ValidateAttributes(attributes);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(child);
                }
                else
                {
                    bytes = checked(bytes + new FileInfo(child).Length);
                }
            }
        }

        return bytes;
    }

    internal static bool IsSafeDirectory(string path)
    {
        try
        {
            ValidateDirectory(path);
            return true;
        }
        catch (Exception error) when (IsResourceError(error))
        {
            return false;
        }
    }

    private static void ValidateDirectory(string path)
    {
        for (DirectoryInfo? directory = new(path); directory is not null; directory = directory.Parent)
        {
            FileAttributes attributes = File.GetAttributes(directory.FullName);
            ValidateAttributes(attributes);
            if ((attributes & FileAttributes.Directory) == 0)
            {
                throw new IOException("資源路徑缺少資料夾。");
            }
        }
    }

    private static void ValidateAttributes(FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("資源路徑包含 Windows 連結或重新解析點。");
        }
    }

    private static bool IsResourceError(Exception error) =>
        CharacterPack.IsAssetError(error) || error is JsonException or OverflowException;

    private sealed record Entry(string Root, string Path, string Display, SpineModelLibrary? Models = null,
        OutfitKey[]? Outfits = null, string? Language = null, Guid? Installation = null, bool IsResidual = false);

    internal sealed record Candidate(string Path, string Identity, string Display, DateTimeOffset? Latest,
        bool Used, long Bytes);

    internal sealed record Removal(Candidate Candidate, string Status, long? RemovedBytes = null,
        long? RemainingBytes = null, bool Unregistered = false);
}
