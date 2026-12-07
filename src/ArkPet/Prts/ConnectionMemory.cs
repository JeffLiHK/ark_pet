using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ArkPet.Windows.Prts;

internal static class PrtsAddressing
{
    internal const string Oracle = "預言家";
    internal const string Doctor = "博士";

    internal static bool IsValid(string? value) =>
        string.Equals(value, Oracle, StringComparison.Ordinal) ||
        string.Equals(value, Doctor, StringComparison.Ordinal);

    internal static string Normalize(string? value)
    {
        if (string.Equals(value, Doctor, StringComparison.Ordinal))
        {
            return Doctor;
        }

        return Oracle;
    }
}

internal sealed record ConnectionMemory(
    int SchemaVersion,
    DateTimeOffset? FirstContactUtc,
    int InteractionCount,
    IReadOnlyList<string> UnlockedNodeIds,
    IReadOnlyDictionary<string, string> SelectedChoices,
    string Addressing = PrtsAddressing.Oracle,
    DateTimeOffset? LastIntrusionUtc = null,
    IReadOnlyDictionary<string, DateTimeOffset>? LastIntrusionByKindUtc = null,
    string? DailyIntrusionDate = null,
    int DailyIntrusionCount = 0)
{
    internal static ConnectionMemory CreateEmpty() => new(
        ConnectionMemoryStore.SchemaVersion,
        FirstContactUtc: null,
        InteractionCount: 0,
        UnlockedNodeIds: [],
        SelectedChoices: new Dictionary<string, string>(StringComparer.Ordinal),
        Addressing: PrtsAddressing.Oracle,
        LastIntrusionUtc: null,
        LastIntrusionByKindUtc: new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal),
        DailyIntrusionDate: null,
        DailyIntrusionCount: 0);
}

internal sealed class ConnectionMemoryStore(string filePath)
{
    internal const int SchemaVersion = 1;
    private const int MaximumFileBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly object _gate = new();
    private bool _preserveOriginal;

    internal ConnectionMemory Load()
    {
        lock (_gate)
        {
            _preserveOriginal = false;
            if (!File.Exists(filePath))
            {
                return ConnectionMemory.CreateEmpty();
            }

            try
            {
                using FileStream stream = File.OpenRead(filePath);
                if (stream.Length <= MaximumFileBytes &&
                    JsonSerializer.Deserialize<ConnectionMemory>(stream, SerializerOptions) is { } loaded &&
                    loaded.SchemaVersion == SchemaVersion &&
                    loaded.InteractionCount >= 0)
                {
                    return Normalize(loaded);
                }

                _preserveOriginal = true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                _preserveOriginal = true;
            }

            return ConnectionMemory.CreateEmpty();
        }
    }

    internal bool TrySave(ConnectionMemory memory)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ConnectionMemory normalized = Normalize(memory) with { SchemaVersion = SchemaVersion };

        lock (_gate)
        {
            string? directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temporaryPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, normalized, SerializerOptions);
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(filePath))
                {
                    string? backupPath = _preserveOriginal ? $"{filePath}.{Guid.NewGuid():N}.bak" : null;
                    File.Replace(temporaryPath, filePath, backupPath);
                }
                else
                {
                    File.Move(temporaryPath, filePath);
                }

                _preserveOriginal = false;
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return false;
            }
            finally
            {
                try
                {
                    if (File.Exists(temporaryPath))
                    {
                        File.Delete(temporaryPath);
                    }
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private static ConnectionMemory Normalize(ConnectionMemory memory)
    {
        List<string> unlocked = [];
        if (memory.UnlockedNodeIds is not null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in memory.UnlockedNodeIds)
            {
                if (!string.IsNullOrWhiteSpace(id) && seen.Add(id))
                {
                    unlocked.Add(id);
                }
            }
        }

        var choices = new Dictionary<string, string>(StringComparer.Ordinal);
        if (memory.SelectedChoices is not null)
        {
            foreach (var (key, value) in memory.SelectedChoices)
            {
                if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
                {
                    choices[key] = value;
                }
            }
        }

        var intrusionTimes = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        if (memory.LastIntrusionByKindUtc is not null)
        {
            foreach (var (key, timestamp) in memory.LastIntrusionByKindUtc)
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    intrusionTimes[key] = timestamp;
                }
            }
        }

        string? dailyDate = string.IsNullOrWhiteSpace(memory.DailyIntrusionDate)
            ? null
            : memory.DailyIntrusionDate;

        return new ConnectionMemory(
            SchemaVersion,
            memory.FirstContactUtc,
            Math.Max(0, memory.InteractionCount),
            unlocked,
            choices,
            PrtsAddressing.Normalize(memory.Addressing),
            memory.LastIntrusionUtc,
            intrusionTimes,
            dailyDate,
            Math.Max(0, memory.DailyIntrusionCount));
    }
}
