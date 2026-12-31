using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ArkPet.Windows.Media;
using Choice = (ArkPet.Windows.Media.CharacterPack Pack, ArkPet.Windows.Media.OutfitDefinition Outfit);

namespace ArkPet.Windows.Wardrobe;

internal sealed class WardrobeReadiness(Func<CharacterPack, OutfitDefinition, bool> isReady)
{
    private readonly Dictionary<Choice, (long Revision, bool Ready)> _results = [];
    private CancellationTokenSource? _catalogScan;
    private long _revision;

    internal bool HasCatalog { get; private set; }
    internal bool? GetStatus(Choice choice) =>
        _results.TryGetValue(choice, out var result) ? result.Ready : null;
    internal bool IsBuilt(Choice choice) => GetStatus(choice) == true;

    internal async Task<bool> RefreshCatalogAsync(CharacterPack[] packs, CancellationToken token)
    {
        _catalogScan?.Cancel();
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(token);
        _catalogScan = scan;
        try
        {
            await RefreshAsync(packs.SelectMany(pack => pack.Outfits.Select(outfit => (pack, outfit))), scan.Token);
            HasCatalog = true;
            return true;
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            if (_catalogScan == scan)
            {
                _catalogScan = null;
            }
        }
    }

    internal async Task RefreshAsync(IEnumerable<Choice> choices, CancellationToken token)
    {
        long revision = ++_revision;
        var results = await Task.Run(() => Scan(choices, token), token);
        token.ThrowIfCancellationRequested();
        // Merge on the dispatcher. A slow catalog scan may predate a newly built model.
        foreach (var (choice, ready) in results)
        {
            if (_results.GetValueOrDefault(choice).Revision < revision)
            {
                _results[choice] = (revision, ready);
            }
        }
    }

    private Dictionary<Choice, bool> Scan(IEnumerable<Choice> choices, CancellationToken token)
    {
        var results = new Dictionary<Choice, bool>();
        foreach (var choice in choices)
        {
            token.ThrowIfCancellationRequested();
            if (results.ContainsKey(choice))
            {
                continue;
            }

            bool ready = isReady(choice.Pack, choice.Outfit);
            results[choice] = ready;
            if (choice.Pack.Models is { } models)
            {
                foreach (var outfit in choice.Pack.Outfits)
                {
                    if (models.ShareModel(choice.Outfit, outfit))
                    {
                        results[(choice.Pack, outfit)] = ready;
                    }
                }
            }
        }
        return results;
    }

    internal async Task<Choice?> DrawAsync(Choice[] choices, bool includeUnbuilt, Random random, CancellationToken token)
    {
        if (includeUnbuilt && choices.Length > 0)
        {
            var selected = choices[random.Next(choices.Length)];
            await RefreshAsync([selected], token);
            return selected;
        }

        await RefreshAsync(choices, token);
        var built = choices.Where(IsBuilt).ToArray();
        return built.Length > 0 ? built[random.Next(built.Length)] : null;
    }
}
