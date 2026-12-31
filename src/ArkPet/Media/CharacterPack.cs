using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using ArkPet.Windows.Desktop;

namespace ArkPet.Windows.Media;

internal sealed class CharacterPack
{
    internal const int SupportedSchemaVersion = 1;
    internal const string EnemyBoss = "enemy-boss";
    internal const string EnemyOther = "enemy-other";
    private const string CharacterFolder = "霍爾海雅";
    private const string LegacyCharacterFolder = "hoolheyak";
    private const int MaximumOutfitFrames = 4096;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _directory;
    private readonly CanvasDefinition _canvas;
    private readonly ConcurrentDictionary<ClipDefinition, CachedClip> _decodedClips;

    private CharacterPack(string directory, CharacterDefinition definition, CharacterPack? sameModel = null)
    {
        string root = Path.GetFullPath(directory);
        _directory = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        _canvas = definition.Canvas;
        _decodedClips = sameModel?._canvas == _canvas ? sameModel._decodedClips : new(concurrencyLevel: 1, capacity: 7);
        Id = definition.Id;
        DisplayName = definition.DisplayName;
        Outfits = definition.Outfits;
        DefaultOutfit = Outfits.Single(outfit => outfit.Id == definition.DefaultOutfitId);
    }

    internal string Id { get; }
    internal string DisplayName { get; }
    internal IReadOnlyList<OutfitDefinition> Outfits { get; }
    internal OutfitDefinition DefaultOutfit { get; }
    internal SpineModelLibrary? Models { get; private init; }
    internal string? UnitType { get; private init; }
    internal int? Rarity { get; private init; }
    internal IEnumerable<OutfitDefinition> StartupOutfits => Outfits.Where(outfit => outfit != DefaultOutfit).Prepend(DefaultOutfit);

    internal static IEnumerable<CharacterPack> FindInstalled(AssetSnapshot? snapshot)
    {
        foreach (CharacterPack pack in snapshot?.Packs ?? [])
        {
            yield return pack;
        }

        string bundledAssets = ProjectStorage.BundledAssetsDirectory;
        string legacyBundledAssets = ProjectStorage.LegacyBundledAssetsDirectory;
        string localAssets = ProjectStorage.ImportedAssetsDirectory;
        string legacyLocalCharacter = Path.Combine(localAssets, LegacyCharacterFolder);
        string[] directories =
        [
            Path.Combine(bundledAssets, CharacterFolder),
            Path.Combine(bundledAssets, LegacyCharacterFolder),
            Path.Combine(legacyBundledAssets, CharacterFolder),
            Path.Combine(legacyBundledAssets, LegacyCharacterFolder),
            Path.Combine(localAssets, CharacterFolder),
            Path.Combine(legacyLocalCharacter, "desktop-60"),
            Path.Combine(legacyLocalCharacter, "desktop")
        ];

        var candidates = directories
            .Concat(FindCharacterDirectories(bundledAssets))
            .Concat(FindCharacterDirectories(legacyBundledAssets))
            .Concat(FindCharacterDirectories(localAssets))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string directory in candidates)
        {
            if (TryOpen(directory) is { } pack &&
                !StringComparer.OrdinalIgnoreCase.Equals(pack.Id, ArtworkCatalog.RetiredCharacterId) &&
                snapshot?.Packs.Any(candidate =>
                    candidate.Models is not null && StringComparer.OrdinalIgnoreCase.Equals(candidate.Id, pack.Id)) != true)
            {
                yield return pack;
            }
        }

        if (ProjectStorage.DevelopmentEnemiesDirectory is { } sources)
        {
            var managedIds = (snapshot?.Packs ?? []).Select(pack => pack.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string directory in FindCharacterDirectories(sources))
            {
                string id = Path.GetFileName(directory);
                if (id == ArtworkCatalog.RetiredCharacterId || !SpineFrameCache.IsIdentifier(id) || managedIds.Contains(id))
                {
                    continue;
                }
                CharacterPack pack;
                try
                {
                    pack = OpenSpineSource(directory, Path.Combine(ProjectStorage.DataDirectory, "model-cache", id),
                        id, CancellationToken.None, validateFiles: false);
                }
                catch (Exception error) when (IsAssetError(error))
                {
                    continue;
                }
                yield return pack;
            }
        }
    }

    internal static CharacterPack OpenSpineSource(string directory, string cache, string characterId, CancellationToken token,
        bool validateFiles = true)
    {
        var definition = SpineFrameCache.ReadSourcePack(directory, characterId);
        if (validateFiles)
        {
            SpineFrameCache.ValidateSource(directory, definition, token);
        }
        var outfits = definition.Outfits.Select(outfit => new OutfitDefinition(outfit.Id, outfit.DisplayName,
            $"previews/{outfit.Id}.png", null, null, null, null, null, $"portraits/{outfit.Id}.png", outfit.MoveFacesLeft)).ToArray();
        return new CharacterPack(directory, new(SupportedSchemaVersion, characterId, definition.DisplayName,
            definition.DefaultOutfitId, new(1, 1, 0, 0), outfits))
        {
            Models = new(directory, cache, definition, verifySourceOnLoad: !validateFiles),
            UnitType = definition.UnitType,
            Rarity = definition.Rarity
        };
    }

    internal bool IsOutfitReady(OutfitDefinition outfit) => Models?.IsOutfitBuilt(outfit) ?? true;

    internal Task<bool> IsOutfitReadyAsync(OutfitDefinition outfit) =>
        Models is null ? Task.FromResult(true) : Task.Run(() => IsOutfitReady(outfit));

    internal Task<LoadedOutfit> LoadOutfitAsync(OutfitDefinition outfit, bool hardwareAcceleration, CancellationToken token,
        bool buildMissing = true) =>
        Models is { } models ? models.LoadAsync(outfit, hardwareAcceleration, token, buildMissing) :
            Task.FromResult(LoadOutfit(outfit, token));

    internal SpinePlaybackSource PlaybackSource(string directory, SpineFrameCache.SourcePack definition, string modelId) =>
        new(directory, definition, modelId, _canvas.Width, _canvas.Height, _canvas.AnchorX, _canvas.AnchorY);

    private static IEnumerable<string> FindCharacterDirectories(string assets)
    {
        try
        {
            return Directory.GetDirectories(assets).Order(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal static CharacterPack? TryOpen(string directory, CharacterPack? sameModel = null)
    {
        try
        {
            return Open(directory, sameModel);
        }
        catch (Exception error) when (IsAssetError(error))
        {
            // Discovery can skip a broken pack. Installation calls Open to report the error.
            return null;
        }
    }

    internal static CharacterPack Open(string directory, CharacterPack? sameModel = null)
    {
        string path = Path.Combine(directory, "character.json");
        CharacterDefinition? definition;
        try
        {
            definition = JsonSerializer.Deserialize<CharacterDefinition>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"角色清單「{path}」的 JSON 格式無效，請檢查 {error.Path}。", error);
        }

        if (definition?.SchemaVersion != SupportedSchemaVersion)
        {
            throw InvalidField("schemaVersion");
        }
        if (string.IsNullOrWhiteSpace(definition.Id) || string.IsNullOrWhiteSpace(definition.DisplayName))
        {
            throw InvalidField("id / displayName");
        }
        if (definition.Canvas is not { Width: > 0 and <= 512, Height: > 0 and <= 512 } canvas)
        {
            throw InvalidField("canvas.width / canvas.height");
        }
        if (canvas.AnchorX < 0 || canvas.AnchorX >= canvas.Width || canvas.AnchorY < 0 || canvas.AnchorY >= canvas.Height)
        {
            throw InvalidField("canvas.anchorX / canvas.anchorY");
        }
        if (definition.Outfits is not { Length: > 0 } outfits)
        {
            throw InvalidField("outfits");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < outfits.Length; index++)
        {
            OutfitDefinition? outfit = outfits[index];
            if (string.IsNullOrWhiteSpace(outfit?.Id) || !ids.Add(outfit.Id))
            {
                throw InvalidField($"outfits[{index}].id");
            }
            if (string.IsNullOrWhiteSpace(outfit.DisplayName))
            {
                throw InvalidField($"outfits[{index}].displayName");
            }
        }
        if (!ids.Contains(definition.DefaultOutfitId))
        {
            throw InvalidField("defaultOutfitId");
        }

        return new CharacterPack(directory, definition, sameModel);

        InvalidDataException InvalidField(string field) => new($"角色清單「{path}」的 {field} 無效。");
    }

    internal void ValidateArtwork(CancellationToken token, OutfitDefinition? decodedOutfit = null)
    {
        var checkedClips = new HashSet<ClipDefinition>();
        if (decodedOutfit is { } decoded)
        {
            checkedClips.UnionWith(ValidateClips(decoded));
        }

        foreach (OutfitDefinition outfit in Outfits)
        {
            token.ThrowIfCancellationRequested();
            foreach (ClipDefinition clip in ValidateClips(outfit))
            {
                if (checkedClips.Add(clip))
                {
                    for (int index = 0; index < clip.FrameCount; index++)
                    {
                        token.ThrowIfCancellationRequested();
                        DecodeFrame(clip, index);
                    }
                }
            }

            foreach (string image in new[] { outfit.Preview, outfit.Portrait, outfit.Icon }.OfType<string>())
            {
                token.ThrowIfCancellationRequested();
                DecodeThumbnail(Resolve(image), 360, 720);
            }
        }
    }

    internal OutfitDefinition? FindLoadableOutfit(CancellationToken token)
    {
        foreach (OutfitDefinition outfit in StartupOutfits)
        {
            token.ThrowIfCancellationRequested();
            if (outfit.Idle is not { } idle || InvalidClipField(idle, MaximumOutfitFrames) is not null)
            {
                continue;
            }

            try
            {
                // Only idle is required. Validate every frame without retaining a full animation.
                for (int index = 0; index < idle.FrameCount; index++)
                {
                    token.ThrowIfCancellationRequested();
                    DecodeFrame(idle, index);
                }

                return outfit;
            }
            catch (Exception error) when (IsAssetError(error))
            {
            }
        }

        return null;
    }

    internal LoadedOutfit LoadOutfit(OutfitDefinition outfit, CancellationToken cancellationToken, bool requireAllClips = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        OutfitDefinition clips = SelectClips(outfit, requireAllClips);
        var idleClips = new List<FrameClip>(4) { DecodeClip(clips.Idle!, cancellationToken) };
        FrameClip? move = LoadVariation(clips.Move);
        FrameClip? sit = LoadVariation(clips.Sit);
        FrameClip? sleep = LoadVariation(clips.Sleep);
        FrameClip? touch = LoadOptional(clips.Touch);
        FrameClip? attack = LoadOptional(clips.Attack);
        FrameClip? skill = LoadOptional(clips.Skill);

        Rect frameArea = ArtworkBounds.FrameArea(idleClips[0].Frames[0]);
        var anchor = new System.Windows.Point(
            frameArea.X + frameArea.Width * _canvas.AnchorX / _canvas.Width,
            frameArea.Y + frameArea.Height * _canvas.AnchorY / _canvas.Height);
        BitmapSource? icon = null;
        if (!string.IsNullOrWhiteSpace(outfit.Icon))
        {
            try
            {
                icon = DecodeThumbnail(Resolve(outfit.Icon), 256, 256);
            }
            catch (Exception error) when (IsAssetError(error))
            {
                // The desktop can derive an icon from the outfit preview.
            }
        }
        return new LoadedOutfit(outfit, idleClips, touch, anchor, idleClips[0].FirstVisibleBounds, LoadPreview(outfit),
            move, sleep, icon, sit, attack, skill);

        FrameClip? LoadVariation(ClipDefinition? clip)
        {
            FrameClip? loaded = LoadOptional(clip);
            if (loaded is not null)
            {
                idleClips.Add(loaded);
            }
            return loaded;
        }

        FrameClip? LoadOptional(ClipDefinition? clip) =>
            clip is null ? null : DecodeOptionalClip(clip, cancellationToken, requireAllClips);
    }

    internal BitmapSource? LoadPortrait(OutfitDefinition outfit)
    {
        try
        {
            string? portrait = outfit.Portrait;
            if (string.IsNullOrWhiteSpace(portrait))
            {
                if (outfit.Idle is not { Directory: { Length: > 0 } idleDirectory })
                {
                    return null;
                }

                portrait = Path.Combine(Path.GetDirectoryName(idleDirectory) ?? string.Empty, "portrait.png");
            }

            return DecodeThumbnail(Resolve(portrait), 360, 720);
        }
        catch (Exception error) when (IsAssetError(error))
        {
            return null;
        }
    }

    internal BitmapSource? LoadPreview(OutfitDefinition outfit)
    {
        if (Models?.LoadCachedPreview(outfit) is { } cached)
        {
            return cached;
        }

        if (!string.IsNullOrWhiteSpace(outfit.Preview))
        {
            try
            {
                return DecodeThumbnail(Resolve(outfit.Preview), 256, 256);
            }
            catch (Exception error) when (IsAssetError(error))
            {
                // The idle pose is available in packs without a separate preview.
            }
        }

        try
        {
            return outfit.Idle is { } idle ? DecodeThumbnail(ResolveFrame(idle, 0), 256, 256) : null;
        }
        catch (Exception error) when (IsAssetError(error))
        {
            return null;
        }
    }

    internal static bool IsAssetError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or
        FormatException or NotSupportedException or ArgumentException or InvalidOperationException;

    private static IEnumerable<ClipDefinition> ValidateClips(OutfitDefinition outfit)
    {
        var clips = SelectClips(outfit, requireAllClips: true);
        return new[] { clips.Idle, clips.Touch, clips.Move, clips.Sit, clips.Sleep, clips.Attack, clips.Skill }
            .OfType<ClipDefinition>();
    }

    private static OutfitDefinition SelectClips(OutfitDefinition outfit, bool requireAllClips)
    {
        if (outfit.Idle is null)
        {
            throw new InvalidDataException($"造型「{outfit.Id}」缺少待機動畫 idle。");
        }

        // Installation and playback use the same order and limits. Only playback may skip an optional clip.
        int remaining = MaximumOutfitFrames;
        return outfit with
        {
            Idle = Select("idle", outfit.Idle, required: true),
            Touch = Select("touch", outfit.Touch),
            Move = Select("move", outfit.Move),
            Sit = Select("sit", outfit.Sit),
            Sleep = Select("sleep", outfit.Sleep),
            Attack = Select("attack", outfit.Attack, SpineFrameCache.MaximumBattleFrames),
            Skill = Select("skill", outfit.Skill, SpineFrameCache.MaximumBattleFrames)
        };

        ClipDefinition? Select(string name, ClipDefinition? clip, int limit = MaximumOutfitFrames, bool required = false)
        {
            if (clip is null)
            {
                return null;
            }
            if (InvalidClipField(clip, Math.Min(remaining, limit)) is { } field)
            {
                if (required || requireAllClips)
                {
                    throw new InvalidDataException($"造型「{outfit.Id}」的 {name}.{field} 無效。");
                }
                return null;
            }

            remaining -= clip.FrameCount;
            return clip;
        }
    }

    private static string? InvalidClipField(ClipDefinition clip, int maximumFrames) =>
        string.IsNullOrWhiteSpace(clip.Directory) ? "directory" :
        clip.Fps is < 1 or > 60 ? "fps" :
        clip.FrameCount < 1 || clip.FrameCount > maximumFrames ? "frameCount" : null;

    private FrameClip? DecodeOptionalClip(ClipDefinition clip, CancellationToken cancellationToken, bool requireAllClips)
    {
        try
        {
            return DecodeClip(clip, cancellationToken);
        }
        catch (Exception error) when (!requireAllClips && IsAssetError(error))
        {
            return null;
        }
    }

    private FrameClip DecodeClip(ClipDefinition clip, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_decodedClips.TryGetValue(clip, out var cached) &&
            cached.Frames.TryGetTarget(out var existing) && FramesUnchanged(clip, cached.Files, cancellationToken))
        {
            // Playback distinguishes actions by clip identity, even when they use identical frames.
            return new FrameClip(clip.Fps, existing, cached.HeadTop, cached.FirstVisibleBounds, cached.PreviewOffset);
        }

        var files = new FrameStamp[clip.FrameCount];
        var frames = new BitmapSource[clip.FrameCount];
        System.Windows.Point? headTop = null;
        Rect firstVisibleBounds = Rect.Empty;
        Vector previewOffset = default;
        for (int index = 0; index < frames.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            frames[index] = DecodeFrame(clip, index, files);
            headTop ??= ArtworkBounds.HeadTop(frames[index]);
            if (firstVisibleBounds.IsEmpty)
            {
                // Keep one offset for the whole clip so the preview preserves the motion.
                (firstVisibleBounds, previewOffset) = ArtworkBounds.MeasureFrame(frames[index]);
            }
        }

        _decodedClips[clip] = new(new(frames), headTop, firstVisibleBounds, previewOffset, files);
        return new FrameClip(clip.Fps, frames, headTop, firstVisibleBounds, previewOffset);
    }

    private bool FramesUnchanged(ClipDefinition clip, FrameStamp[] files, CancellationToken token)
    {
        for (int index = 0; index < files.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var file = new FileInfo(ResolveFrame(clip, index));
            if (!file.Exists || files[index] != new FrameStamp(file.Length, file.LastWriteTimeUtc))
            {
                return false;
            }
        }

        return true;
    }

    private BitmapSource DecodeFrame(ClipDefinition clip, int index, FrameStamp[]? files = null)
    {
        using var stream = File.OpenRead(ResolveFrame(clip, index));
        if (files is not null)
        {
            files[index] = new(stream.Length, File.GetLastWriteTimeUtc(stream.SafeFileHandle));
        }

        // Check the PNG IHDR before WPF allocates the full bitmap for a malformed frame.
        Span<byte> header = stackalloc byte[24];
        ReadOnlySpan<byte> pngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52];
        if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length ||
            !header.StartsWith(pngHeader))
        {
            throw new InvalidDataException($"動畫影格「{stream.Name}」不是有效的 PNG。");
        }

        if (BinaryPrimitives.ReadInt32BigEndian(header[16..]) != _canvas.Width ||
            BinaryPrimitives.ReadInt32BigEndian(header[20..]) != _canvas.Height)
        {
            throw new InvalidDataException($"動畫影格「{stream.Name}」的尺寸與角色畫布不符。");
        }

        stream.Position = 0;
        try
        {
            // BitmapFrameDecode still consults its decoder's dispatcher when WPF draws it on another STA.
            return DecodeBitmap(stream, width: 0, options: BitmapCreateOptions.PreservePixelFormat);
        }
        catch (Exception error) when (IsAssetError(error) || error is COMException)
        {
            throw new InvalidDataException($"無法解碼動畫影格「{stream.Name}」。", error);
        }
    }

    internal static BitmapSource DecodeThumbnail(string file, int maximumWidth, int maximumHeight)
    {
        using var stream = File.OpenRead(file);
        try
        {
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
            BitmapFrame frame = decoder.Frames[0];
            double scale = Math.Min(1, Math.Min((double)maximumWidth / frame.PixelWidth, (double)maximumHeight / frame.PixelHeight));
            stream.Position = 0;
            return DecodeBitmap(stream, Math.Max(1, (int)Math.Floor(frame.PixelWidth * scale)));
        }
        catch (Exception error) when (IsAssetError(error) || error is COMException)
        {
            throw new InvalidDataException($"無法解碼縮圖「{file}」。", error);
        }
    }

    private static BitmapSource DecodeBitmap(Stream stream, int width, BitmapCreateOptions options = BitmapCreateOptions.None)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = stream;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = options;
        image.DecodePixelWidth = width;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private string ResolveFrame(ClipDefinition clip, int index) =>
        Path.Combine(Resolve(clip.Directory), index.ToString("D4", CultureInfo.InvariantCulture) + ".png");

    private string Resolve(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) || relativePath.Contains(':'))
        {
            throw new InvalidDataException($"素材路徑「{relativePath}」必須是相對於角色資料夾的路徑。");
        }

        string path = Path.GetFullPath(relativePath, _directory);
        if (!path.StartsWith(_directory, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"素材路徑「{relativePath}」超出角色資料夾。");
        }

        return path;
    }

    private sealed record CharacterDefinition(int SchemaVersion, string Id, string DisplayName, string DefaultOutfitId,
        CanvasDefinition Canvas, OutfitDefinition[] Outfits);

    private sealed record CanvasDefinition(int Width, int Height, int AnchorX, int AnchorY);

    private readonly record struct FrameStamp(long Length, DateTime LastWriteTimeUtc);
    private sealed record CachedClip(WeakReference<BitmapSource[]> Frames, System.Windows.Point? HeadTop,
        Rect FirstVisibleBounds, Vector PreviewOffset, FrameStamp[] Files);
}

internal sealed record OutfitDefinition(string Id, string DisplayName, string? Preview, ClipDefinition? Idle, ClipDefinition? Touch,
    ClipDefinition? Move, ClipDefinition? Sit, ClipDefinition? Sleep, string? Portrait = null, bool MoveFacesLeft = false,
    string? Icon = null, ClipDefinition? Attack = null, ClipDefinition? Skill = null);

internal sealed record ClipDefinition(string Directory, int Fps, int FrameCount);

internal sealed record FrameClip(int Fps, BitmapSource[] Frames, System.Windows.Point? HeadTop, Rect FirstVisibleBounds,
    Vector PreviewOffset)
{
    internal FrameSampling SampleAt(int outputFps) => new(Frames.Length, Fps, outputFps);
}

internal sealed record LoadedOutfit(OutfitDefinition Definition, IReadOnlyList<FrameClip> IdleClips, FrameClip? Touch,
    System.Windows.Point Anchor, Rect RestingBounds, BitmapSource? Preview, FrameClip? Move = null, FrameClip? Sleep = null, BitmapSource? Icon = null,
    FrameClip? Sit = null, FrameClip? Attack = null, FrameClip? Skill = null)
{
    internal FrameClip Idle => IdleClips[0];
    internal SpinePlaybackSource? SpineSource { get; init; }
}
