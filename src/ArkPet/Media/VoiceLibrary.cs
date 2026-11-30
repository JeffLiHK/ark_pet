using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ArkPet.Windows.Media;

internal static class VoiceLibrary
{
    private const string RemovedSuffix = ".removed-";
    internal static string Root => Path.Combine(ManagedCharacterAssets.RootDirectory, "voice-packs");

    internal static bool HasChoice(string language) => File.Exists(StatePath(language));

    internal static AssetInstallation? GetInstalled(string language) =>
        TryReadState(language, out AssetInstallation? installed) && installed is not null &&
        Directory.Exists(InstallationDirectory(language, installed)) ? installed : null;

    private static bool TryReadState(string language, out AssetInstallation? installed)
    {
        installed = null;
        try
        {
            using FileStream file = File.Open(StatePath(language), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            installed = JsonSerializer.Deserialize<AssetInstallation>(file, ManagedCharacterAssets.JsonOptions);
            return installed is null || (installed.Id != Guid.Empty && AssetReleaseManifest.IsReleaseVersion(installed.Version));
        }
        catch (Exception error) when (CharacterPack.IsAssetError(error) || error is JsonException)
        {
            return false;
        }
    }

    internal static string? GetVoiceRoot(string language) => GetInstalled(language) is { } installed
        ? Path.Combine(InstallationDirectory(language, installed), VoiceAssets.DirectoryName) : null;

    internal static void Activate(string language, Version version, string payload)
    {
        AssetInstallation? previous = GetInstalled(language);
        var installed = new AssetInstallation(version, Guid.NewGuid());
        string destination = InstallationDirectory(language, installed);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        Directory.Move(payload, destination);
        try
        {
            WriteState(language, installed);
        }
        catch
        {
            ManagedCharacterAssets.TryDeleteDirectory(destination);
            throw;
        }
        ResourceCleanup.Usage.Record(destination, () => installed.Id.ToString("N"), used: false);
        if (previous is not null)
        {
            string path = InstallationDirectory(language, previous);
            using IDisposable? removal = ResourceUsageLeases.TryRemove(path);
            if (removal is not null)
            {
                ManagedCharacterAssets.TryDeleteDirectory(path);
            }
        }
    }

    internal static void Remove(string language)
    {
        string directory = GetStorageDirectory(language);
        using IDisposable removal = ResourceUsageLeases.TryRemove(directory) ??
            throw new IOException("仍有配音正在使用，請稍後再試。");
        if (Unregister(language, directory) is { } removed)
        {
            Directory.Delete(removed, recursive: true);
        }
    }

    internal static string? Unregister(string language, string directory)
    {
        string? removed = null;
        if (Directory.Exists(directory))
        {
            removed = Path.Combine(Root, SafeLanguage(language) + RemovedSuffix + Guid.NewGuid().ToString("N"));
            Directory.Move(directory, removed);
        }
        try
        {
            WriteState(language, null);
        }
        catch
        {
            if (removed is not null)
            {
                Directory.Move(removed, directory);
            }
            throw;
        }
        return removed;
    }

    private static void WriteState(string language, AssetInstallation? installation)
    {
        string state = StatePath(language);
        Directory.CreateDirectory(Root);
        string staging = state + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(staging, JsonSerializer.SerializeToUtf8Bytes(installation, ManagedCharacterAssets.JsonOptions));
            File.Move(staging, state, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
    }

    private static string StatePath(string language) => Path.Combine(Root, SafeLanguage(language) + ".json");
    internal static IEnumerable<string> GetStorageDirectories(string language)
    {
        yield return GetStorageDirectory(language);
        foreach (string directory in GetRemovedDirectories(language))
        {
            yield return directory;
        }
    }

    internal static IEnumerable<string> GetRemovedDirectories(string language)
    {
        if (Directory.Exists(Root))
        {
            // A failed deletion can leave a renamed folder after the package is unregistered.
            string prefix = SafeLanguage(language) + RemovedSuffix;
            foreach (string directory in Directory.EnumerateDirectories(Root, prefix + "*"))
            {
                string name = Path.GetFileName(directory);
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    Guid.TryParseExact(name.AsSpan(prefix.Length), "N", out _))
                {
                    yield return directory;
                }
            }
        }
    }

    internal static IEnumerable<string> GetSupersededDirectories(string language)
    {
        string root = GetStorageDirectory(language);
        if (ResourceCleanup.IsSafeDirectory(root) && TryReadState(language, out AssetInstallation? installed))
        {
            foreach (string directory in Directory.EnumerateDirectories(root))
            {
                if (Guid.TryParseExact(Path.GetFileName(directory), "N", out Guid id) && id != installed?.Id)
                {
                    yield return directory;
                }
            }
        }
    }

    private static string GetStorageDirectory(string language) => Path.Combine(Root, SafeLanguage(language));

    internal static string InstallationDirectory(string language, AssetInstallation installed) =>
        Path.Combine(GetStorageDirectory(language), installed.Id.ToString("N"));

    internal static string? GetPlaybackInstallation(string file)
    {
        string path = Path.GetFullPath(file);
        if (!ResourceUsageLeases.IsInside(Root, path))
        {
            return null;
        }

        string[] parts = Path.GetRelativePath(Root, path).Split(Path.DirectorySeparatorChar);
        return parts is [var language, var id, VoiceAssets.DirectoryName, var character, var audioLanguage, var name] &&
            VoiceAssets.IsAudioLanguage(language) && language == audioLanguage &&
            Guid.TryParseExact(id, "N", out _) && SpineFrameCache.IsIdentifier(character) &&
            Path.GetExtension(name).Equals(".mp3", StringComparison.OrdinalIgnoreCase) &&
            VoiceAssets.IsLineId(Path.GetFileNameWithoutExtension(name).ToLowerInvariant())
            ? Path.Combine(Root, language, id) : null;
    }

    private static string SafeLanguage(string language) => VoiceAssets.IsAudioLanguage(language)
        ? language : throw new ArgumentException("Unknown voice language.", nameof(language));
}
