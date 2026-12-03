using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;

namespace ArkPet.Windows;

internal sealed record PersonalBackup([property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] DateTimeOffset ExportedAt, [property: JsonRequired] PetSettings Settings);
internal sealed record PendingPersonalRestore([property: JsonRequired] Guid Id,
    [property: JsonRequired] PersonalBackup Backup);
internal sealed record PersonalBackupStartup(PetSettings Settings, string? Status = null);

internal static class PersonalBackups
{
    internal const string FileExtension = ".arkpet-backup.json";
    private const int SchemaVersion = 1;
    private const int MaximumBackupBytes = 16 * 1024 * 1024;
    private const int MaximumPendingBytes = 2 * MaximumBackupBytes;

    // Declared user preferences are portable. Machine preferences, runtime state and extension data
    // belong to the current installation, including settings this version does not recognize.
    private static readonly HashSet<string> LocalSettings =
    [
        nameof(PetSettings.SchemaVersion),
        nameof(PetSettings.HardwareAccelerationEnabled),
        nameof(PetSettings.DailyOutfit),
        nameof(PetSettings.DailyFortune),
        nameof(PetSettings.LastAppliedRestoreId)
    ];
    private static readonly DefaultJsonTypeInfoResolver SettingsResolver = new();
    private static readonly JsonSerializerOptions PortableOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.Strict,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers = { OmitLocalSettings }
        }
    };

    internal static bool IsPending(PetSettingsStore store) => File.Exists(store.PendingRestorePath);

    internal static async Task<PersonalBackup> ReadAsync(string path, CancellationToken token) =>
        Validate(await ReadBoundedAsync<PersonalBackup>(path, MaximumBackupBytes, token).ConfigureAwait(false));

    internal static Task ExportAsync(string path, PetSettings profile, CancellationToken token)
    {
        // Local desktop positions can be outside the work area. Share their effective on-screen coordinates.
        PetSettings settings = PetSettingsStore.Normalize(profile) with
        {
            DesktopLayout = profile.DesktopLayout.Select(ExportPosition).ToArray(),
            DesktopConfigurations = profile.DesktopConfigurations.Select(configuration =>
                configuration with { Pets = configuration.Pets.Select(ExportPosition).ToArray() }).ToArray()
        };
        var backup = new PersonalBackup(SchemaVersion, DateTimeOffset.UtcNow, settings);
        Validate(backup);
        return WriteAtomicAsync(path, backup, MaximumBackupBytes, token);
    }

    internal static Task ScheduleAsync(PetSettingsStore store, PersonalBackup backup, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(store.PendingRestorePath)!);
        return WriteAtomicAsync(store.PendingRestorePath, new PendingPersonalRestore(Guid.NewGuid(), Validate(backup)),
            MaximumPendingBytes, token);
    }

    internal static void CancelPending(PetSettingsStore store) => File.Delete(store.PendingRestorePath);

    internal static async Task<PersonalBackupStartup> LoadAtStartupAsync(PetSettingsStore store, CancellationToken token)
    {
        PetSettings current = store.Load();
        PendingPersonalRestore? pending;
        try
        {
            pending = await ReadBoundedAsync<PendingPersonalRestore>(store.PendingRestorePath, MaximumPendingBytes, token)
                .ConfigureAwait(false);
            if (pending is null || pending.Id == Guid.Empty)
            {
                throw new InvalidDataException("待還原資料缺少有效識別碼。");
            }
            if (pending.Id == current.LastAppliedRestoreId)
            {
                return FinishRestore(store, current);
            }
            Validate(pending.Backup);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new PersonalBackupStartup(current);
        }
        catch (InvalidDataException error)
        {
            return new PersonalBackupStartup(current, $"未能還原個人資料。{error.Message}");
        }
        catch (JsonException)
        {
            return new PersonalBackupStartup(current, "未能還原個人資料。待還原的 JSON 格式或欄位已損毀。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new PersonalBackupStartup(current, "無法讀取待還原資料，請檢查設定資料夾的存取權限。");
        }

        PetSettings restored = pending.Backup.Settings with { };
        foreach (JsonPropertyInfo property in SettingsResolver.GetTypeInfo(typeof(PetSettings), PortableOptions).Properties)
        {
            if (IsLocalProperty(property))
            {
                property.Set!(restored, property.Get!(current));
            }
        }
        restored = restored with { LastAppliedRestoreId = pending.Id };
        token.ThrowIfCancellationRequested();
        if (!store.TrySave(restored, preservePrevious: true))
        {
            return new PersonalBackupStartup(current, "未能寫入還原設定，已保留原設定和待還原資料。");
        }
        return FinishRestore(store, restored);
    }

    private static PersonalBackupStartup FinishRestore(PetSettingsStore store, PetSettings settings)
    {
        try
        {
            CancelPending(store);
            return new PersonalBackupStartup(settings, "個人資料已還原。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new PersonalBackupStartup(settings, "個人資料已還原，無法移除待還原檔。下次啟動會再嘗試移除。");
        }
    }

    private static bool IsLocalProperty(JsonPropertyInfo property) => property.IsExtensionData ||
        property.AttributeProvider is MemberInfo member && LocalSettings.Contains(member.Name);

    private static void OmitLocalSettings(JsonTypeInfo info)
    {
        if (info.Type == typeof(PetSettings))
        {
            for (int index = info.Properties.Count - 1; index >= 0; index--)
            {
                if (IsLocalProperty(info.Properties[index]))
                {
                    info.Properties.RemoveAt(index);
                }
            }
        }
    }

    private static PersonalBackup Validate(PersonalBackup? backup)
    {
        if (backup?.SchemaVersion != SchemaVersion)
        {
            throw new InvalidDataException("不支援此備份版本。");
        }
        if (backup.ExportedAt == default || backup.Settings is not { } settings)
        {
            throw new InvalidDataException("備份缺少匯出時間或個人資料。");
        }
        if (!IsLayoutValid(settings.DesktopLayout) || settings.DesktopConfigurations is not { } configurations ||
            configurations.Any(configuration => configuration?.Name is not { } name || string.IsNullOrWhiteSpace(name) ||
                name.Trim() != name || name.Length > DesktopConfiguration.MaxNameLength || name.Any(char.IsControl) ||
                !IsLayoutValid(configuration.Pets) || !configuration.Pets.Any(pet => pet.Slot == 0)) ||
            configurations.DistinctBy(configuration => configuration.Name, StringComparer.OrdinalIgnoreCase).Count() != configurations.Length)
        {
            throw new InvalidDataException("備份的桌面配置名稱、槽位、活動範圍或位置無效。");
        }
        if (settings.VoiceFavorites is not { } favorites || favorites.Any(favorite => favorite is null ||
            string.IsNullOrWhiteSpace(favorite.CharacterId) || string.IsNullOrWhiteSpace(favorite.LineId)) ||
            settings.RotationCandidates is not { } candidates || candidates.Any(key => !IsOutfitValid(key)))
        {
            throw new InvalidDataException("備份的語音收藏或輪值造型無效。");
        }
        if (!IsFurnitureValid(settings.Furniture))
        {
            throw new InvalidDataException("備份的桌面家具設定無效。");
        }

        PetSettings normalized = PetSettingsStore.Normalize(settings);
        if (normalized with
            {
                DesktopLayout = settings.DesktopLayout,
                DesktopConfigurations = settings.DesktopConfigurations,
                Furniture = settings.Furniture,
                FavoriteCharacterIds = settings.FavoriteCharacterIds,
                VoiceFavorites = settings.VoiceFavorites,
                RotationCandidates = settings.RotationCandidates,
                DailyOutfit = settings.DailyOutfit
            } != settings)
        {
            throw new InvalidDataException("備份包含無效的設定值。");
        }
        return backup with
        {
            Settings = settings with
            {
                Furniture = normalized.Furniture,
                FavoriteCharacterIds = normalized.FavoriteCharacterIds
            }
        };
    }

    private static bool IsFurnitureValid(DesktopFurniture[]? furniture)
    {
        if (furniture is null || furniture.Length > PetSettings.MaxFurnitureCount)
        {
            return false;
        }
        foreach (DesktopFurniture? item in furniture)
        {
            if (item is not { Position: { Display: { Length: <= 128 } } pos } ||
                !IsCoordinate(pos.X) || !IsCoordinate(pos.Y))
            {
                return false;
            }
            bool hasId = !string.IsNullOrWhiteSpace(item.FurnitureId) && item.FurnitureId.Trim().Length <= 128;
            bool hasLegacyKind = item.Kind is { } kind && Enum.IsDefined(kind);
            if (!hasId && !hasLegacyKind)
            {
                return false;
            }
            if (item.ScalePercent != 0 && !PetSettings.FurnitureScales.Contains(item.ScalePercent))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsLayoutValid(SavedPet[]? layout) => layout is not null &&
        layout.All(pet => pet is { Slot: >= 0 and < int.MaxValue } && IsOutfitValid(pet.Outfit) &&
            (pet.Position is null || (IsCoordinate(pet.Position.X) && IsCoordinate(pet.Position.Y) && pet.Position.Display is not null)) &&
            (pet.Activity is null || (Enum.IsDefined(pet.Activity.Scope) && Enum.IsDefined(pet.Activity.Corner)))) &&
        layout.DistinctBy(pet => pet.Slot).Count() == layout.Length;

    private static bool IsOutfitValid(OutfitKey? key) => key is not null &&
        !string.IsNullOrWhiteSpace(key.CharacterId) && !string.IsNullOrWhiteSpace(key.OutfitId);

    private static bool IsCoordinate(double value) => double.IsFinite(value) && value is >= 0 and <= 1;

    private static SavedPet ExportPosition(SavedPet pet) => pet.Position is { } position
        ? pet with { Position = position with { X = Math.Clamp(position.X, 0, 1), Y = Math.Clamp(position.Y, 0, 1) } }
        : pet;

    private static async Task<T?> ReadBoundedAsync<T>(string path, int limit, CancellationToken token)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (file.Length > limit)
        {
            throw new InvalidDataException("備份檔不可超過 16 MiB。");
        }
        return await JsonSerializer.DeserializeAsync<T>(file, PortableOptions, token).ConfigureAwait(false);
    }

    private static async Task WriteAtomicAsync<T>(string path, T value, int limit, CancellationToken token)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(value, PortableOptions);
        if (json.Length > limit)
        {
            throw new InvalidDataException("備份檔不可超過 16 MiB。");
        }
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous))
            {
                await file.WriteAsync(json, token).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
