using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ArkPet.Windows;

internal sealed record PetSettings
{
    internal const int DefaultSize = 100;
    internal const int DefaultAnimationFps = 30;
    internal const int DefaultWalkingSpeedPercent = 100;
    internal const int DefaultIdleLoopsPerAction = 12;
    internal const int MinIdleLoopsPerAction = 1;
    internal const int MaxIdleLoopsPerAction = 100;
    internal const string Japanese = "ja";
    internal const string Mandarin = "zh-CN";
    internal const string TraditionalChinese = "zh-TW";
    internal const string SubtitlesOff = "off";
    internal const string LightInterfaceTheme = "light";
    internal const string NightInterfaceTheme = "night";
    internal const string ClassicSubtitleTheme = "classic";
    internal const string RhodesSubtitleTheme = "rhodes";
    internal const string ComicSubtitleTheme = "comic";
    internal const string MinimalSubtitleTheme = "minimal";
    internal const string OverheadSubtitlePosition = "overhead";
    internal const string BottomSubtitlePosition = "bottom";
    internal const int DefaultSubtitleSize = 14;
    internal const int MinSubtitleSize = 12;
    internal const int MaxSubtitleSize = 24;
    internal const int MaxFurnitureCount = 20;
    internal static ReadOnlySpan<int> Sizes => [25, 50, 75, DefaultSize, 125, 150, 175, 200, 225, 250, 275, 300];
    internal static ReadOnlySpan<int> FrameRates => [DefaultAnimationFps, 60];
    internal static ReadOnlySpan<int> WalkingSpeeds => [50, 75, DefaultWalkingSpeedPercent, 125, 150];
    internal static ReadOnlySpan<int> FurnitureScales => [75, 100, 125, 150];

    public int SchemaVersion { get; init; } = 1;
    public int SizePercent { get; init; } = DefaultSize;
    public int AnimationFps { get; init; } = DefaultAnimationFps;
    public int IdleLoopsPerAction { get; init; } = DefaultIdleLoopsPerAction;
    public bool InteractionEnabled { get; init; } = true;
    public bool FreeModeEnabled { get; init; } = true;
    public bool CrossDisplayPortalsEnabled { get; init; } = true;
    public bool PhysicsModeEnabled { get; init; } = true;
    public bool AutoYieldEnabled { get; init; } = true;
    public int CursorCompanionMinutes { get; init; }
    public Desktop.AvoidanceAction FullScreenAvoidance { get; init; }
    public Desktop.AvoidanceAction MicrophoneAvoidance { get; init; }
    public bool MusicRhythmEnabled { get; init; }
    public bool HardwareAccelerationEnabled { get; init; } = true;
    public int WalkingSpeedPercent { get; init; } = DefaultWalkingSpeedPercent;
    public int OutlineLevel { get; init; }
    public int ShadowLevel { get; init; }
    public bool FollowWindowsAppearance { get; init; }
    public string InterfaceTheme { get; init; } = LightInterfaceTheme;
    public int VoiceVolumePercent { get; init; } = 100;
    public string VoiceLanguage { get; init; } = Japanese;
    public string SubtitleLanguage { get; init; } = TraditionalChinese;
    public string SubtitleTheme { get; init; } = ClassicSubtitleTheme;
    public string SubtitleFontFamily { get; init; } = string.Empty;
    public int SubtitleSize { get; init; } = DefaultSubtitleSize;
    public string SubtitlePosition { get; init; } = OverheadSubtitlePosition;

    public string[] FavoriteCharacterIds { get; init; } = [];
    public VoiceFavorite[] VoiceFavorites { get; init; } = [];
    public bool PreferFavoriteVoices { get; init; }

    public bool RememberDesktopLayout { get; init; } = true;
    public SavedPet[] DesktopLayout { get; init; } = [];
    public DesktopConfiguration[] DesktopConfigurations { get; init; } = [];
    public DesktopFurniture[] Furniture { get; init; } = [];
    public bool DailyRotationEnabled { get; init; }
    public OutfitKey[] RotationCandidates { get; init; } = [];
    public DailyOutfit? DailyOutfit { get; init; }
    public bool FortuneAutoDisplay { get; init; } = true;
    public DailyFortune? DailyFortune { get; init; }

    public Guid? LastAppliedRestoreId { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? OtherSettings { get; init; }
}

internal sealed record VoiceFavorite(string CharacterId, string LineId, string? Text);

internal sealed class PetSettingsStore(string filePath)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private bool _preserveOriginal;

    internal PetSettings Load()
    {
        try
        {
            using FileStream stream = File.OpenRead(filePath);
            PetSettings? settings;
            try
            {
                settings = JsonSerializer.Deserialize<PetSettings>(stream, JsonOptions);
            }
            catch (JsonException)
            {
                _preserveOriginal = true;
                stream.Position = 0;
                settings = RecoverSettings(stream);
            }
            if (settings is { SchemaVersion: 1 })
            {
                return Normalize(settings);
            }

            _preserveOriginal = true;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            _preserveOriginal = true;
        }

        return new PetSettings();
    }

    // Only retry valid JSON objects. A broken field or list entry should not reset unrelated preferences.
    private static PetSettings? RecoverSettings(Stream stream)
    {
        var fields = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(stream, JsonOptions);
        if (fields is null)
        {
            return null;
        }

        var properties = JsonOptions.GetTypeInfo(typeof(PetSettings)).Properties
            .Where(property => !property.IsExtensionData)
            .ToDictionary(property => property.Name, StringComparer.OrdinalIgnoreCase);
        var settings = new PetSettings();
        Dictionary<string, JsonElement>? unknown = null;
        foreach ((string name, JsonElement value) in fields)
        {
            if (!properties.TryGetValue(name, out var property))
            {
                (unknown ??= [])[name] = value;
                continue;
            }

            try
            {
                property.Set!(settings, value.Deserialize(property.PropertyType, JsonOptions));
            }
            catch (JsonException) when (!name.Equals(nameof(PetSettings.SchemaVersion), StringComparison.OrdinalIgnoreCase))
            {
                if (property.PropertyType.IsArray && value.ValueKind == JsonValueKind.Array)
                {
                    property.Set!(settings, RecoverEntries(value, property.PropertyType.GetElementType()!));
                }
            }
        }
        return settings with { OtherSettings = unknown };
    }

    private static Array RecoverEntries(JsonElement array, Type itemType)
    {
        var entries = new ArrayList();
        foreach (JsonElement item in array.EnumerateArray())
        {
            try
            {
                entries.Add(item.Deserialize(itemType, JsonOptions));
            }
            catch (JsonException)
            {
                // A named configuration is one entry. Never restore just some of its pets.
            }
        }
        return entries.ToArray(itemType);
    }

    internal static PetSettings Normalize(PetSettings settings)
    {
        return settings with
        {
            FavoriteCharacterIds = (settings.FavoriteCharacterIds ?? [])
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            VoiceFavorites = settings.VoiceFavorites is { } favorites
                ? Array.FindAll(favorites, favorite => favorite is not null &&
                    !string.IsNullOrWhiteSpace(favorite.CharacterId) && !string.IsNullOrWhiteSpace(favorite.LineId))
                : [],
            DesktopLayout = (settings.DesktopLayout ?? []).Where(DesktopConfiguration.IsValidPet)
                .DistinctBy(pet => pet.Slot).Select(NormalizePet).ToArray(),
            DesktopConfigurations = (settings.DesktopConfigurations ?? [])
                .Where(configuration => configuration is { Pets: { Length: > 0 } } &&
                    DesktopConfiguration.IsValidName(configuration.Name?.Trim()) &&
                    DesktopConfiguration.HasValidPets(configuration.Pets))
                .Select(configuration => configuration with
                {
                    Name = configuration.Name.Trim(),
                    Pets = Array.ConvertAll(configuration.Pets, NormalizePet)
                })
                .DistinctBy(configuration => configuration.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            Furniture = NormalizeFurnitureList(settings.Furniture),
            RotationCandidates = settings.RotationCandidates is { } candidates
                ? Array.FindAll(candidates, OutfitKey.IsValid)
                : [],
            DailyOutfit = OutfitKey.IsValid(settings.DailyOutfit?.Outfit)
                ? settings.DailyOutfit : null,
            SizePercent = PetSettings.Sizes.Contains(settings.SizePercent) ? settings.SizePercent : PetSettings.DefaultSize,
            AnimationFps = PetSettings.FrameRates.Contains(settings.AnimationFps) ? settings.AnimationFps : PetSettings.DefaultAnimationFps,
            FullScreenAvoidance = Enum.IsDefined(settings.FullScreenAvoidance) ? settings.FullScreenAvoidance : Desktop.AvoidanceAction.Off,
            MicrophoneAvoidance = Enum.IsDefined(settings.MicrophoneAvoidance) ? settings.MicrophoneAvoidance : Desktop.AvoidanceAction.Off,
            CursorCompanionMinutes = settings.CursorCompanionMinutes is 2 or 5 or 10 ? settings.CursorCompanionMinutes : 0,
            WalkingSpeedPercent = PetSettings.WalkingSpeeds.Contains(settings.WalkingSpeedPercent)
                ? settings.WalkingSpeedPercent
                : PetSettings.DefaultWalkingSpeedPercent,
            InterfaceTheme = settings.InterfaceTheme == PetSettings.NightInterfaceTheme
                ? PetSettings.NightInterfaceTheme : PetSettings.LightInterfaceTheme,
            OutlineLevel = Math.Clamp(settings.OutlineLevel, 0, 3),
            ShadowLevel = Math.Clamp(settings.ShadowLevel, 0, 3),
            VoiceVolumePercent = Math.Clamp(settings.VoiceVolumePercent, 0, 100),
            IdleLoopsPerAction = settings.IdleLoopsPerAction is >= PetSettings.MinIdleLoopsPerAction and <= PetSettings.MaxIdleLoopsPerAction
                ? settings.IdleLoopsPerAction
                : PetSettings.DefaultIdleLoopsPerAction,
            VoiceLanguage = settings.VoiceLanguage is PetSettings.Japanese or PetSettings.Mandarin
                ? settings.VoiceLanguage
                : PetSettings.Japanese,
            SubtitleLanguage = settings.SubtitleLanguage is PetSettings.TraditionalChinese or PetSettings.Japanese or PetSettings.SubtitlesOff
                ? settings.SubtitleLanguage
                : PetSettings.TraditionalChinese,
            SubtitleTheme = settings.SubtitleTheme is PetSettings.ClassicSubtitleTheme or PetSettings.RhodesSubtitleTheme or
                PetSettings.ComicSubtitleTheme or PetSettings.MinimalSubtitleTheme
                ? settings.SubtitleTheme
                : PetSettings.ClassicSubtitleTheme,
            SubtitleFontFamily = settings.SubtitleFontFamily is { Length: <= 128 } fontFamily
                ? fontFamily.Trim()
                : string.Empty,
            SubtitleSize = settings.SubtitleSize is >= PetSettings.MinSubtitleSize and <= PetSettings.MaxSubtitleSize
                ? settings.SubtitleSize
                : PetSettings.DefaultSubtitleSize,
            SubtitlePosition = settings.SubtitlePosition == PetSettings.BottomSubtitlePosition
                ? PetSettings.BottomSubtitlePosition
                : PetSettings.OverheadSubtitlePosition
        };
    }

    private static SavedPet NormalizePet(SavedPet pet)
    {
        // Finite positions outside the work area are intentional when a pet was dragged past the edge.
        if (pet.Position is { } position &&
            (position.Display is null || !double.IsFinite(position.X) || !double.IsFinite(position.Y)))
        {
            pet = pet with { Position = null };
        }

        return pet.Activity is { } activity && Enum.IsDefined(activity.Scope) && Enum.IsDefined(activity.Corner)
            ? pet
            : pet with { Activity = new ActivityArea() };
    }

    internal static DesktopFurniture[] NormalizeFurnitureList(DesktopFurniture[]? list)
    {
        if (list is null || list.Length == 0)
        {
            return [];
        }

        var result = new List<DesktopFurniture>(Math.Min(list.Length, PetSettings.MaxFurnitureCount));
        var usedIds = new HashSet<Guid>();
        foreach (DesktopFurniture? item in list)
        {
            if (result.Count >= PetSettings.MaxFurnitureCount)
            {
                break;
            }
            if (NormalizeFurniture(item, usedIds) is { } normalized)
            {
                result.Add(normalized);
            }
        }
        return result.ToArray();
    }

    internal static DesktopFurniture? NormalizeFurniture(DesktopFurniture? furniture, HashSet<Guid>? usedIds = null)
    {
        if (furniture is not { Position: { Display: { Length: <= 128 } display } pos } ||
            !double.IsFinite(pos.X) || pos.X is < 0 or > 1 ||
            !double.IsFinite(pos.Y) || pos.Y is < 0 or > 1)
        {
            return null;
        }

        string? furnitureId = !string.IsNullOrWhiteSpace(furniture.FurnitureId) && furniture.FurnitureId.Trim().Length <= 128
            ? furniture.FurnitureId.Trim()
            : furniture.Kind is { } legacyKind && Enum.IsDefined(legacyKind)
                ? Media.FurnitureCatalog.FromLegacyKind(legacyKind)
                : null;
        if (furnitureId is null)
        {
            return null;
        }

        int scale = PetSettings.FurnitureScales.Contains(furniture.ScalePercent) ? furniture.ScalePercent : 100;
        Guid instanceId = furniture.InstanceId;
        if (instanceId == Guid.Empty || (usedIds is not null && !usedIds.Add(instanceId)))
        {
            do
            {
                instanceId = Guid.NewGuid();
            }
            while (usedIds is not null && !usedIds.Add(instanceId));
        }

        return new DesktopFurniture(
            furnitureId,
            new DesktopPosition(display, pos.X, pos.Y),
            scale,
            furniture.Flipped,
            instanceId,
            Kind: null);
    }

    internal string PendingRestorePath => filePath + ".pending-restore";

    internal bool TrySave(PetSettings settings, bool preservePrevious = false)
    {
        string temporaryPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            using (FileStream stream = File.Open(temporaryPath, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, settings, JsonOptions);
                if (preservePrevious)
                {
                    stream.Flush(flushToDisk: true);
                }
            }

            if (File.Exists(filePath))
            {
                string? backup = (_preserveOriginal || preservePrevious) ? $"{filePath}.{Guid.NewGuid():N}.bak" : null;
                File.Replace(temporaryPath, filePath, backup);
            }
            else
            {
                File.Move(temporaryPath, filePath);
            }

            _preserveOriginal = false;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
