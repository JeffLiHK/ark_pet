using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace ArkPet.Windows.Media;

internal sealed class SpineModelLibrary(string source, string cache, SpineFrameCache.SourcePack definition,
    bool verifySourceOnLoad = false)
{
    private const string SourceStamp = ".source-sha256";
    private const string EnemyFramesStamp = ".enemy-frames-v2";
    // Asset installation takes its own gate before this one. Model operations only take this gate.
    internal static SemaphoreSlim Gate { get; } = new(1);
    private readonly Dictionary<string, string> _modelsByOutfit =
        definition.Outfits.ToDictionary(outfit => outfit.Id, outfit => outfit.ModelId, StringComparer.Ordinal);
    private readonly Dictionary<string, (string Generation, CharacterPack Pack)> _decodedModels = new(StringComparer.Ordinal);

    internal Task ManageOutfitAsync(OutfitDefinition outfit, bool remove, bool hardwareAcceleration, CancellationToken token) =>
        remove ? DeleteAsync(_modelsByOutfit[outfit.Id], token) :
            BuildAsync(_modelsByOutfit[outfit.Id], hardwareAcceleration, token);

    internal bool ShareModel(OutfitDefinition first, OutfitDefinition second) =>
        _modelsByOutfit[first.Id] == _modelsByOutfit[second.Id];

    internal bool IsOutfitBuilt(OutfitDefinition outfit) => IsBuilt(_modelsByOutfit[outfit.Id]);
    internal bool IsBuilt(string modelId)
    {
        string directory = ModelDirectory(modelId);
        return HasCurrentEnemyFrames(directory) && File.Exists(Path.Combine(directory, "character.json"));
    }

    private bool HasCurrentEnemyFrames(string directory) =>
        !definition.IsEnemy || File.Exists(Path.Combine(directory, EnemyFramesStamp));

    internal string CacheDirectory => cache;
    internal IEnumerable<IGrouping<string, SpineFrameCache.SourceOutfit>> ModelOutfits =>
        definition.Outfits.GroupBy(outfit => outfit.ModelId, StringComparer.Ordinal);
    internal bool CanRegenerateCache(string modelId, CancellationToken token)
    {
        string stamp = Path.Combine(ModelDirectory(modelId), SourceStamp);
        if (!File.Exists(stamp))
        {
            return false;
        }
        Span<byte> saved = stackalloc byte[32];
        using (var stream = File.OpenRead(stamp))
        {
            if (stream.Length != saved.Length)
            {
                return false;
            }
            stream.ReadExactly(saved);
        }
        return saved.SequenceEqual(SpineFrameCache.SourceFingerprint(source, modelId, token));
    }

    internal string CachePath(OutfitDefinition outfit) => ModelDirectory(_modelsByOutfit[outfit.Id]);
    internal static string? CacheIdentity(string path)
    {
        try
        {
            var manifest = new FileInfo(Path.Combine(path, "character.json"));
            if (!manifest.Exists)
            {
                return null;
            }

            string stamp = Path.Combine(path, ".cache-id");
            if (File.Exists(stamp))
            {
                using FileStream file = File.OpenRead(stamp);
                var bytes = new byte[16];
                if (file.Length != bytes.Length)
                {
                    return null;
                }

                file.ReadExactly(bytes);
                var generation = new Guid(bytes);
                return generation == Guid.Empty ? null : generation.ToString("N");
            }

            return $"legacy-{manifest.CreationTimeUtc.Ticks}-{manifest.LastWriteTimeUtc.Ticks}-{manifest.Length}";
        }
        catch (Exception error) when (CharacterPack.IsAssetError(error))
        {
            return null;
        }
    }

    private async Task BuildAsync(string modelId, bool hardwareAcceleration, CancellationToken token)
    {
        await Gate.WaitAsync(token);
        try
        {
            await GetOrBuildAsync(modelId, hardwareAcceleration, token);
        }
        finally
        {
            Gate.Release();
        }
    }

    internal async Task<LoadedOutfit> LoadAsync(OutfitDefinition outfit, bool hardwareAcceleration, CancellationToken token,
        bool buildMissing)
    {
        await Gate.WaitAsync(token);
        try
        {
            string modelId = _modelsByOutfit[outfit.Id];
            var (generated, decoded) = await GetOrBuildAsync(
                modelId, hardwareAcceleration, token, outfit.Id, buildMissing);
            decoded ??= generated.LoadOutfit(generated.Outfits.Single(candidate => candidate.Id == outfit.Id), token);
            return decoded with { Definition = outfit, SpineSource = generated.PlaybackSource(source, definition, modelId) };
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task DeleteAsync(string modelId, CancellationToken token)
    {
        await Gate.WaitAsync(token);
        try
        {
            string directory = ModelDirectory(modelId);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
            _decodedModels.Remove(modelId);
        }
        finally
        {
            Gate.Release();
        }
    }

    internal BitmapSource? LoadCachedPreview(OutfitDefinition outfit)
    {
        string path = CachePath(outfit);
        using IDisposable? lease = ResourceUsageLeases.TryUse(path);
        if (lease is not null && HasCurrentEnemyFrames(path) && CharacterPack.TryOpen(path) is { } generated &&
            generated.Outfits.FirstOrDefault(candidate => candidate.Id == outfit.Id) is { } cached)
        {
            return generated.LoadPreview(cached);
        }

        return null;
    }

    private async Task<(CharacterPack Pack, LoadedOutfit? Decoded)> GetOrBuildAsync(string modelId,
        bool hardwareAcceleration, CancellationToken token, string? outfitId = null, bool buildMissing = true)
    {
        string destination = ModelDirectory(modelId);
        string? generationId = CacheIdentity(destination);
        CharacterPack? sameModel = _decodedModels.TryGetValue(modelId, out var previous) &&
            previous.Generation == generationId ? previous.Pack : null;
        if (HasCurrentEnemyFrames(destination) && CharacterPack.TryOpen(destination, sameModel) is { } existing &&
            (!verifySourceOnLoad || CanRegenerateCache(modelId, token)))
        {
            if (generationId is not null && outfitId is not null)
            {
                _decodedModels[modelId] = (generationId, existing);
            }
            return (existing, null);
        }

        if (!buildMissing)
        {
            throw new InvalidDataException("這套造型的已建置影格無法載入。");
        }

        string staging = Path.Combine(cache, $".stage-{Guid.NewGuid():N}");
        try
        {
            bool managed = ResourceUsageLeases.IsInside(ManagedCharacterAssets.RootDirectory, destination);
            byte[]? validatedSource = managed || verifySourceOnLoad
                ? SpineFrameCache.SourceFingerprint(source, modelId, token) : null;
            await SpineFrameCache.GenerateAsync(source, staging, definition.Id, hardwareAcceleration, token, modelId);
            var built = CharacterPack.TryOpen(staging) ?? throw new InvalidDataException("模型建置缺少動畫清單。");
            OutfitDefinition? selected = outfitId is null ? null : built.Outfits.Single(candidate => candidate.Id == outfitId);
            LoadedOutfit? decoded = selected is null ? null : built.LoadOutfit(selected, token, requireAllClips: true);
            built.ValidateArtwork(token, selected);
            var generation = Guid.NewGuid();
            File.WriteAllBytes(Path.Combine(staging, ".cache-id"), generation.ToByteArray());
            if (definition.IsEnemy)
            {
                File.WriteAllBytes(Path.Combine(staging, EnemyFramesStamp), []);
            }
            if (validatedSource is not null && validatedSource.AsSpan().SequenceEqual(
                SpineFrameCache.SourceFingerprint(source, modelId, token)))
            {
                File.WriteAllBytes(Path.Combine(staging, SourceStamp), validatedSource);
            }
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(destination))
            {
                Directory.Delete(destination, recursive: true);
            }
            Directory.Move(staging, destination);
            var installed = CharacterPack.TryOpen(destination, built) ?? throw new InvalidDataException("無法載入已建置的模型。");
            _decodedModels[modelId] = (generation.ToString("N"), installed);
            if (managed)
            {
                ResourceCleanup.Usage.Record(destination, () => generation.ToString("N"), used: false);
            }
            return (installed, decoded);
        }
        finally
        {
            ManagedCharacterAssets.TryDeleteDirectory(staging);
        }
    }

    internal string ModelDirectory(string modelId) =>
        _modelsByOutfit.ContainsValue(modelId) ? Path.Combine(cache, modelId) :
            throw new ArgumentException("Unknown Spine model.", nameof(modelId));
}
