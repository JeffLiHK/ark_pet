using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ArkPet.Windows.Media;

internal sealed class ResourceUseHistory(string file, TimeProvider clock)
{
    private readonly object _gate = new();
    private readonly ConcurrentQueue<(string Path, Func<string?> Identity, DateTimeOffset Time, bool Used)> _events = new();
    private Dictionary<string, Usage>? _items;
    private bool _dirty;
    private int _writing;

    internal void Record(string path, Func<string?> identity, bool used = true)
    {
        _events.Enqueue((path, identity, clock.GetUtcNow(), used));
        ScheduleWrite();
    }

    private void ScheduleWrite()
    {
        if (Interlocked.Exchange(ref _writing, 1) == 0)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    Flush();
                }
                finally
                {
                    Interlocked.Exchange(ref _writing, 0);
                    if (!_events.IsEmpty)
                    {
                        ScheduleWrite();
                    }
                }
            });
        }
    }

    internal Usage Observe(string path, string identity)
    {
        lock (_gate)
        {
            Update();
            return GetOrObserve(path, identity, clock.GetUtcNow());
        }
    }

    internal bool IsExpired(Usage usage) => clock.GetUtcNow() - usage.Latest > TimeSpan.FromDays(30);

    internal void Flush()
    {
        lock (_gate)
        {
            Update();
            if (!_dirty)
            {
                return;
            }

            string stage = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using (FileStream stream = File.Open(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, new History(1, _items!), ManagedCharacterAssets.JsonOptions);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(stage, file, overwrite: true);
                _dirty = false;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Keep in-memory observations for this session and retry on the next update.
            }
            finally
            {
                try
                {
                    File.Delete(stage);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private void Update()
    {
        _items ??= Read();
        while (_events.TryDequeue(out var entry))
        {
            if (entry.Identity() is not { } identity)
            {
                continue;
            }

            Usage previous = GetOrObserve(entry.Path, identity, entry.Time);
            if (entry.Used && (previous.LastUsed is not { } last || entry.Time > last))
            {
                _items[entry.Path] = previous with { LastUsed = entry.Time };
                _dirty = true;
            }
        }
    }

    private Usage GetOrObserve(string path, string identity, DateTimeOffset now)
    {
        if (_items!.TryGetValue(path, out Usage? previous) && previous.Identity == identity)
        {
            return previous;
        }

        _dirty = true;
        return _items[path] = new Usage(identity, now, null);
    }

    private Dictionary<string, Usage> Read()
    {
        try
        {
            using FileStream stream = File.OpenRead(file);
            if (stream.Length <= 16 * 1024 * 1024 &&
                JsonSerializer.Deserialize<History>(stream, ManagedCharacterAssets.JsonOptions) is
                    { Version: 1, Items: { } items } &&
                items.Values.All(item => item is { Identity.Length: > 0, FirstObserved.Offset.Ticks: 0 } &&
                    item.FirstObserved != default && (item.LastUsed is null || item.LastUsed.Value.Offset == TimeSpan.Zero)))
            {
                return new(items, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
        }

        return new(StringComparer.OrdinalIgnoreCase);
    }

    internal sealed record Usage(string Identity, DateTimeOffset FirstObserved, DateTimeOffset? LastUsed)
    {
        internal DateTimeOffset Latest => LastUsed is { } last && last > FirstObserved ? last : FirstObserved;
    }

    private sealed record History(int Version, Dictionary<string, Usage> Items);
}
