using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ArkPet.Windows.Wardrobe;

internal static class WardrobeStyles
{
    internal static readonly StyleOption[] Options =
    [
        new("", "全部"),
        new("sleepwear", "睡衣"),
        new("swimwear", "泳裝"),
        new("synesthesia", "音律聯覺"),
        new("winter", "冬季"),
        new("glasses", "戴眼鏡")
    ];

    private static readonly Dictionary<string, Dictionary<string, string[]>> ByCharacter = ReadStyles();

    internal static bool Matches(string characterId, string outfitId, string styleId) =>
        styleId.Length == 0 ||
        (ByCharacter.TryGetValue(WardrobeProfessions.NormalizeCharacterId(characterId), out var outfits) &&
         outfits.TryGetValue(outfitId, out var tags) &&
         Array.IndexOf(tags, styleId) >= 0);

    private static Dictionary<string, Dictionary<string, string[]>> ReadStyles()
    {
        // Series and outfit descriptions from ArknightsGameResource skin_table.json at
        // f1c69646e3578c7b53230e3b76c8ced121e0bfaf, mapped to ArkPet manifest IDs.
        // Gnosis's default and elite-2 glasses are visible in their installed portraits.
        using Stream source = typeof(WardrobeStyles).Assembly.GetManifestResourceStream("ArkPet.OutfitStyles.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string[]>>>(source)!;
    }

    internal sealed record StyleOption(string Id, string Name);
}
