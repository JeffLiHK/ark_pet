using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ArkPet.Windows.Media;

namespace ArkPet.Windows;

internal sealed class Companionship(CompanionshipData data)
{
    private readonly Dictionary<string, CompanionRecord> _records = new(data.Records, StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _visible = new(StringComparer.OrdinalIgnoreCase);
    private long _lastObservation;

    internal bool Enabled { get; set; } = data.Enabled;
    internal bool ShowBadges { get; set; } = data.ShowBadges;
    internal bool PreferTrustVoice { get; set; } = data.PreferTrustVoice;

    internal void Observe(long now, IEnumerable<string> visibleCharacters)
    {
        long delta = Math.Max(0, now - _lastObservation);
        if (Enabled && delta > 0)
        {
            foreach (string id in _visible)
            {
                CompanionRecord record = GetRecord(id);
                _records[id] = record with { Ticks = Math.Min(record.Ticks, long.MaxValue - delta) + delta };
            }
        }

        _lastObservation = Math.Max(now, _lastObservation);
        _visible = Enabled ? visibleCharacters.ToHashSet(StringComparer.OrdinalIgnoreCase) :
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    internal void Touch(string id)
    {
        CompanionRecord record = GetRecord(id);
        if (Enabled && record.Touches < int.MaxValue)
        {
            _records[id] = record with { Touches = record.Touches + 1 };
        }
    }

    internal CompanionRecord GetRecord(string id) => _records.GetValueOrDefault(id) ?? new(0, 0);
    internal void Clear() => _records.Clear();

    internal CompanionshipData Snapshot() => new(CompanionshipStore.SchemaVersion,
        new(_records, StringComparer.OrdinalIgnoreCase), Enabled, ShowBadges, PreferTrustVoice);
}

internal sealed record CompanionRecord(long Ticks, int Touches)
{
    internal TimeSpan Duration => TimeSpan.FromTicks(Ticks);
    internal int TimeMilestones => Duration.TotalHours switch { >= 50 => 3, >= 10 => 2, >= 1 => 1, _ => 0 };
    internal int TouchMilestones => Touches switch { >= 200 => 3, >= 50 => 2, >= 10 => 1, _ => 0 };
    internal int TrustRank => Math.Max(TimeMilestones, TouchMilestones);
    internal bool HasBadge => TrustRank > 0;
}

internal sealed record CompanionshipData(int SchemaVersion, Dictionary<string, CompanionRecord> Records,
    bool Enabled = true, bool ShowBadges = true, bool PreferTrustVoice = false);

internal sealed class CompanionshipStore(string path)
{
    internal const int SchemaVersion = 1;
    private const int MaximumFileBytes = 4 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private readonly object _gate = new();
    private long _lastProcessed;

    internal CompanionshipData Load()
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            if (stream.Length <= MaximumFileBytes &&
                JsonSerializer.Deserialize<CompanionshipData>(stream, Options) is { SchemaVersion: SchemaVersion, Records: { } records } data)
            {
                var validRecords = new Dictionary<string, CompanionRecord>(StringComparer.OrdinalIgnoreCase);
                foreach (var (id, record) in records)
                {
                    if (SpineFrameCache.IsIdentifier(id) && record is { Ticks: >= 0, Touches: >= 0 })
                    {
                        validRecords.TryAdd(id, record);
                    }
                }
                return data with { Records = validRecords };
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        return new(SchemaVersion, Records: []);
    }

    internal bool Save(CompanionshipData snapshot, long revision)
    {
        lock (_gate)
        {
            if (revision <= _lastProcessed)
            {
                return true;
            }
            _lastProcessed = revision;

            string temporary = path + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, snapshot, Options);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, path, overwrite: true);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
