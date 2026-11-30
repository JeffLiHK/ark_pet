using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ArkPet.Windows.Media;

internal static class ResourceUsageLeases
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, int> Readers = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Removing = new(StringComparer.OrdinalIgnoreCase);
    private static PetSettings _settings = new();

    internal static PetSettings Settings
    {
        get
        {
            lock (Gate)
            {
                return _settings;
            }
        }
    }

    internal static void UpdateProtection(PetSettings settings)
    {
        lock (Gate)
        {
            _settings = settings;
        }
    }

    internal static IDisposable? TryUse(string path)
    {
        lock (Gate)
        {
            if (Removing.Any(candidate => Related(candidate, path)))
            {
                return null;
            }

            Readers[path] = Readers.GetValueOrDefault(path) + 1;
            return new Lease(path, false);
        }
    }

    internal static bool IsInUse(string path)
    {
        lock (Gate)
        {
            return Readers.Keys.Any(candidate => Related(candidate, path));
        }
    }

    internal static IDisposable? TryRemove(string path, PetSettings? settings = null)
    {
        lock (Gate)
        {
            if ((settings is not null && !ReferenceEquals(settings, _settings)) ||
                Removing.Any(candidate => Related(candidate, path)) ||
                Readers.Keys.Any(candidate => Related(candidate, path)))
            {
                return null;
            }

            Removing.Add(path);
            return new Lease(path, true);
        }
    }

    internal static bool IsInside(string root, string path) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static bool Related(string first, string second) =>
        first.Equals(second, StringComparison.OrdinalIgnoreCase) || IsInside(first, second) || IsInside(second, first);

    private sealed class Lease(string path, bool removal) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            lock (Gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                if (removal)
                {
                    Removing.Remove(path);
                }
                else if (--Readers[path] == 0)
                {
                    Readers.Remove(path);
                }
            }
        }
    }
}
