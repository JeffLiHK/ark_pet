using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace ArkPet.Windows.Media;

internal sealed class FurnitureLibrary
{
    private readonly string? _imageRoot;
    private readonly LruBitmapCache _themeCoverCache = new(160);
    private readonly LruBitmapCache _itemThumbCache = new(220);
    private readonly LruBitmapCache _desktopSpriteCache = new(32);

    internal FurnitureCatalog Catalog { get; }
    internal bool HasImagePack => _imageRoot is not null;

    internal FurnitureLibrary(FurnitureCatalog catalog, string? imageRoot)
    {
        Catalog = catalog;
        _imageRoot = imageRoot;
    }

    internal static FurnitureLibrary Load(AssetInstallation? installation)
    {
        FurnitureCatalog catalog = FurnitureCatalog.LoadEmbedded();
        string? root = ResolveImageRoot(installation);
        return new FurnitureLibrary(catalog, root);
    }

    internal FurnitureDefinition? Find(string? furnitureId) =>
        !string.IsNullOrWhiteSpace(furnitureId) && Catalog.ItemsById.TryGetValue(furnitureId, out FurnitureDefinition? def)
            ? def
            : null;

    internal FurnitureTheme? FindTheme(string? themeId) =>
        !string.IsNullOrWhiteSpace(themeId) && Catalog.ThemesById.TryGetValue(themeId, out FurnitureTheme? theme)
            ? theme
            : null;

    internal string ThemeName(FurnitureDefinition item) =>
        FindTheme(item.ThemeId)?.Name ?? "散件與紀念家具";

    internal string? GetItemImagePath(FurnitureDefinition item)
    {
        if (_imageRoot is null)
        {
            return null;
        }
        string path = Path.Combine(_imageRoot, "items", $"{item.IconId}.png");
        return File.Exists(path) ? path : null;
    }

    internal string? GetThemeCoverPath(string themeId)
    {
        if (_imageRoot is null || string.IsNullOrWhiteSpace(themeId))
        {
            return null;
        }
        string path = Path.Combine(_imageRoot, "themes", $"{themeId}.png");
        return File.Exists(path) ? path : null;
    }

    internal BitmapSource? LoadDesktopSprite(FurnitureDefinition item)
    {
        string key = item.IconId;
        if (_desktopSpriteCache.TryGet(key, out BitmapSource? cached))
        {
            return cached;
        }
        string? path = GetItemImagePath(item);
        if (path is null)
        {
            return null;
        }
        BitmapSource? decoded = DecodeBitmap(path, decodePixelWidth: 0);
        if (decoded is not null)
        {
            _desktopSpriteCache.Set(key, decoded);
        }
        return decoded;
    }

    internal Task<BitmapSource?> LoadThemeCoverAsync(string themeId, CancellationToken token = default)
    {
        if (token.IsCancellationRequested || string.IsNullOrWhiteSpace(themeId))
        {
            return Task.FromResult<BitmapSource?>(null);
        }
        if (_themeCoverCache.TryGet(themeId, out BitmapSource? cached))
        {
            return Task.FromResult<BitmapSource?>(cached);
        }
        if (_imageRoot is null)
        {
            return Task.FromResult<BitmapSource?>(null);
        }

        string path = Path.Combine(_imageRoot, "themes", $"{themeId}.png");
        return LoadPreviewAsync(_themeCoverCache, themeId, path, 240, token);
    }

    internal Task<BitmapSource?> LoadItemThumbnailAsync(
        FurnitureDefinition item,
        int decodeWidth = 128,
        CancellationToken token = default)
    {
        if (token.IsCancellationRequested)
        {
            return Task.FromResult<BitmapSource?>(null);
        }
        string key = $"{item.IconId}@{decodeWidth}";
        if (_itemThumbCache.TryGet(key, out BitmapSource? cached))
        {
            return Task.FromResult<BitmapSource?>(cached);
        }
        if (_imageRoot is null)
        {
            return Task.FromResult<BitmapSource?>(LoadEmbeddedFallbackIcon(item.Id));
        }

        string path = Path.Combine(_imageRoot, "items", $"{item.IconId}.png");
        return LoadPreviewAsync(_itemThumbCache, key, path, decodeWidth, token, item.Id);
    }

    private static async Task<BitmapSource?> LoadPreviewAsync(LruBitmapCache cache, string key,
        string path, int decodeWidth, CancellationToken token, string? fallbackId = null)
    {
        BitmapSource? decoded;
        try
        {
            decoded = await Task.Run(() => File.Exists(path)
                ? DecodeBitmap(path, decodeWidth)
                : fallbackId is null ? null : LoadEmbeddedFallbackIcon(fallbackId), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Navigation can cancel a queued preview before the decoder starts.
            return null;
        }
        if (token.IsCancellationRequested || decoded is null)
        {
            return null;
        }
        cache.Set(key, decoded);
        return decoded;
    }

    internal void ClearPreviewCaches()
    {
        _themeCoverCache.Clear();
        _itemThumbCache.Clear();
    }

    internal static string NormalizeSearchText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }
        return text.Trim()
            .ToLowerInvariant()
            .Replace('臺', '台')
            .Replace('傢', '家')
            .Replace('裏', '裡');
    }

    internal bool MatchesItem(FurnitureDefinition item, string normalizedQuery)
    {
        if (normalizedQuery.Length == 0)
        {
            return true;
        }
        if (NormalizeSearchText(item.Name).Contains(normalizedQuery, StringComparison.Ordinal) ||
            NormalizeSearchText(item.SubTypeName).Contains(normalizedQuery, StringComparison.Ordinal) ||
            NormalizeSearchText(item.Description).Contains(normalizedQuery, StringComparison.Ordinal) ||
            item.Id.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (FindTheme(item.ThemeId) is { } theme &&
            NormalizeSearchText(theme.Name).Contains(normalizedQuery, StringComparison.Ordinal))
        {
            return true;
        }
        return false;
    }

    internal bool MatchesTheme(FurnitureTheme theme, string normalizedQuery)
    {
        if (normalizedQuery.Length == 0)
        {
            return true;
        }
        if (NormalizeSearchText(theme.Name).Contains(normalizedQuery, StringComparison.Ordinal) ||
            NormalizeSearchText(theme.Description).Contains(normalizedQuery, StringComparison.Ordinal))
        {
            return true;
        }
        foreach (string itemId in theme.FurnitureIds)
        {
            if (Catalog.ItemsById.TryGetValue(itemId, out FurnitureDefinition? item) &&
                NormalizeSearchText(item.Name).Contains(normalizedQuery, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static string? ResolveImageRoot(AssetInstallation? installation)
    {
        string local = Path.Combine(ProjectStorage.DataDirectory, "release-images", "furniture");
        if (HasValidItemsDirectory(local))
        {
            return local;
        }
        if (installation is not null)
        {
            string managed = Path.Combine(ManagedCharacterAssets.GetDirectory(installation), "images", "furniture");
            if (HasValidItemsDirectory(managed))
            {
                return managed;
            }
        }
        return null;
    }

    private static bool HasValidItemsDirectory(string root)
    {
        string itemsDir = Path.Combine(root, "items");
        try
        {
            return Directory.Exists(itemsDir) &&
                Directory.EnumerateFiles(itemsDir, "*.png", SearchOption.TopDirectoryOnly).Any();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static BitmapSource? DecodeBitmap(string path, int decodePixelWidth)
    {
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodePixelWidth > 0)
            {
                image.DecodePixelWidth = decodePixelWidth;
            }
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception error) when (CharacterPack.IsAssetError(error))
        {
            return null;
        }
    }

    private static BitmapSource? LoadEmbeddedFallbackIcon(string furnitureId)
    {
        if (!FurnitureCatalog.TryToLegacyKind(furnitureId, out _))
        {
            return null;
        }
        try
        {
            var uri = new Uri($"pack://application:,,,/ArkPet;component/Desktop/PropIcons/{furnitureId}.png", UriKind.Absolute);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 128;
            image.UriSource = uri;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private sealed class LruBitmapCache(int capacity)
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, LinkedListNode<(string Key, BitmapSource Value)>> _map =
            new(capacity, StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<(string Key, BitmapSource Value)> _order = new();

        internal bool TryGet(string key, out BitmapSource? value)
        {
            lock (_gate)
            {
                if (_map.TryGetValue(key, out var node))
                {
                    _order.Remove(node);
                    _order.AddFirst(node);
                    value = node.Value.Value;
                    return true;
                }
            }
            value = null;
            return false;
        }

        internal void Set(string key, BitmapSource value)
        {
            lock (_gate)
            {
                if (_map.TryGetValue(key, out var existing))
                {
                    _order.Remove(existing);
                    _order.AddFirst(existing);
                    existing.Value = (key, value);
                    return;
                }

                var node = new LinkedListNode<(string Key, BitmapSource Value)>((key, value));
                _order.AddFirst(node);
                _map[key] = node;
                while (_map.Count > capacity && _order.Last is { } oldest)
                {
                    _order.RemoveLast();
                    _map.Remove(oldest.Value.Key);
                }
            }
        }

        internal void Clear()
        {
            lock (_gate)
            {
                _map.Clear();
                _order.Clear();
            }
        }
    }
}
