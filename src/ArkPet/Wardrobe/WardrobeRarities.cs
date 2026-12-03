using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ArkPet.Windows.Wardrobe;

internal static class WardrobeRarities
{
    internal static readonly RarityOption[] Options =
    [
        new(0, "全部"),
        new(6, "6 星"),
        new(5, "5 星"),
        new(4, "4 星"),
        new(3, "3 星"),
        new(2, "2 星"),
        new(1, "1 星")
    ];

    private static readonly Dictionary<string, int> ByCharacter = ReadRarities();

    internal static int? Find(string characterId) =>
        ByCharacter.TryGetValue(WardrobeProfessions.NormalizeCharacterId(characterId), out int stars) ? stars : null;

    private static Dictionary<string, int> ReadRarities()
    {
        // ArknightsGameResource character_table.json at 74bff017962d60be0f711dae8bd97b2e14fbd807.
        using Stream source = typeof(WardrobeRarities).Assembly
            .GetManifestResourceStream("ArkPet.CharacterRarities.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, int>>(source)!;
    }

    internal sealed record RarityOption(int Stars, string Name);
}
