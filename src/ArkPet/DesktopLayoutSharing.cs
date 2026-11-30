using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ArkPet.Windows.Desktop;

namespace ArkPet.Windows;

internal sealed record SharedDesktopLayout([property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] string Name, [property: JsonRequired] SharedPet[] Pets);

internal sealed record SharedPet([property: JsonRequired] int Slot, [property: JsonRequired] OutfitKey Outfit,
    SharedPosition? Position, [property: JsonRequired] bool Topmost, [property: JsonRequired] bool Visible,
    [property: JsonRequired] SharedActivity Activity, bool AllowPetInteraction = false, bool Flipped = false,
    bool FollowLeader = false);

internal sealed record SharedPosition([property: JsonRequired] int Display,
    [property: JsonRequired] double X, [property: JsonRequired] double Y);

internal sealed record SharedActivity([property: JsonRequired] ActivityScope Scope, int? Display,
    [property: JsonRequired] ActivityCorner Corner);

internal static class DesktopLayoutSharing
{
    internal const string FileExtension = ".arkpet-layout.json";
    private const int SchemaVersion = 1;
    private const int MaximumBytes = 64 * 1024;
    private const int MaximumPets = 16;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.Strict,
        Converters =
        {
            new JsonStringEnumConverter<ActivityScope>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new JsonStringEnumConverter<ActivityCorner>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
        }
    };

    internal static async Task<SharedDesktopLayout> ReadAsync(string path, CancellationToken token)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] buffer = new byte[MaximumBytes + 1];
        int read = await file.ReadAtLeastAsync(buffer, buffer.Length, false, token)
            .ConfigureAwait(false);
        if (read > MaximumBytes)
        {
            throw new InvalidDataException("配置檔不可超過 64 KiB。");
        }

        ReadOnlySpan<byte> json = buffer.AsSpan(0, read);
        if (json.StartsWith("\uFEFF"u8))
        {
            json = json[3..];
        }
        return Validate(JsonSerializer.Deserialize<SharedDesktopLayout>(json, JsonOptions));
    }

    internal static async Task WriteAsync(string destination, DesktopConfiguration configuration,
        IReadOnlyList<string> displays, CancellationToken token)
    {
        if (configuration.Pets.Length > MaximumPets)
        {
            throw new InvalidDataException("分享配置最多可包含 16 隻小人。");
        }

        var layout = Validate(new SharedDesktopLayout(SchemaVersion, configuration.Name,
            configuration.Pets.Select(pet => EncodePet(pet, displays)).ToArray()));
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(layout, JsonOptions);
        if (json.Length > MaximumBytes)
        {
            throw new InvalidDataException("配置檔不可超過 64 KiB。");
        }

        string staging = $"{destination}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous))
            {
                await file.WriteAsync(json, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(staging, destination, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(staging);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    internal static DesktopConfiguration ToLocal(SharedDesktopLayout layout, string name, IReadOnlyList<string> displays)
    {
        SavedPet[] pets = layout.Pets.Select(pet =>
        {
            DesktopPosition? position = pet.Position is { } saved
                ? new DesktopPosition(displays[ResolveDisplay(saved.Display, displays.Count)], saved.X, saved.Y)
                : null;
            string? activityDisplay = pet.Activity.Display is { } display
                ? displays[ResolveDisplay(display, displays.Count)]
                : null;
            return new SavedPet(pet.Slot, pet.Outfit, position, pet.Topmost, pet.Visible,
                new ActivityArea(pet.Activity.Scope, activityDisplay, pet.Activity.Corner),
                pet.AllowPetInteraction, pet.Flipped, pet.FollowLeader);
        }).ToArray();
        return new DesktopConfiguration(name.Trim(), pets);
    }

    internal static int ResolveDisplay(int ordinal, int displayCount) => ordinal >= 0 && ordinal < displayCount ? ordinal : 0;

    private static SharedDesktopLayout Validate(SharedDesktopLayout? layout)
    {
        if (layout?.SchemaVersion != SchemaVersion)
        {
            throw new InvalidDataException("配置檔使用不支援的版本。");
        }
        if (layout.Name?.Trim() is not { Length: > 0 and <= DesktopConfiguration.MaxNameLength } name ||
            name.Any(char.IsControl))
        {
            throw new InvalidDataException($"配置檔須有 1 至 {DesktopConfiguration.MaxNameLength} 字元的有效名稱。");
        }
        if (layout.Pets is not { Length: > 0 and <= MaximumPets } pets)
        {
            throw new InvalidDataException("分享配置須包含 1 至 16 隻小人。");
        }
        if (pets.Any(pet => pet is null || pet.Slot < 0 ||
            string.IsNullOrWhiteSpace(pet.Outfit?.CharacterId) || string.IsNullOrWhiteSpace(pet.Outfit?.OutfitId)) ||
            !pets.Any(pet => pet.Slot == 0) || pets.DistinctBy(pet => pet.Slot).Count() != pets.Length)
        {
            throw new InvalidDataException("配置檔的小人槽位或造型識別碼無效。");
        }
        if (pets.Any(pet => pet.Position is { } position &&
            (position.Display < 0 || !IsCoordinate(position.X) || !IsCoordinate(position.Y))))
        {
            throw new InvalidDataException("配置檔的螢幕序位或腳底位置無效。");
        }
        if (pets.Any(pet => pet.Activity is not { } activity ||
            !Enum.IsDefined(activity.Scope) || !Enum.IsDefined(activity.Corner) ||
            (activity.Scope == ActivityScope.CurrentDisplay ? activity.Display is not null : activity.Display is not >= 0)))
        {
            throw new InvalidDataException("配置檔的小人活動範圍無效。");
        }
        return layout with { Name = name };
    }

    private static SharedPet EncodePet(SavedPet pet, IReadOnlyList<string> displays)
    {
        SharedPosition? position = pet.Position is { } saved
            ? new SharedPosition(FindDisplay(saved.Display, displays),
                Math.Clamp(saved.X, 0, 1), Math.Clamp(saved.Y, 0, 1))
            : null;
        ActivityArea activity = pet.Activity ?? new ActivityArea();
        int? activityDisplay = activity.Scope == ActivityScope.CurrentDisplay
            ? null
            : FindDisplay(activity.Display, displays);
        return new SharedPet(pet.Slot, pet.Outfit, position, pet.Topmost, pet.Visible,
            new SharedActivity(activity.Scope, activityDisplay, activity.Corner),
            pet.AllowPetInteraction, pet.Flipped, pet.FollowLeader);
    }

    private static int FindDisplay(string? id, IReadOnlyList<string> displays)
    {
        // Zero represents the primary display. Other ordinal values use the same order on both computers.
        for (int index = 1; index < displays.Count; index++)
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(displays[index], id))
            {
                return index;
            }
        }
        return 0;
    }

    private static bool IsCoordinate(double value) => double.IsFinite(value) && value is >= 0 and <= 1;
}
