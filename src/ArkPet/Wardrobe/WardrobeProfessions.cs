using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using ArkPet.Windows.Media;

namespace ArkPet.Windows.Wardrobe;

internal static class WardrobeProfessions
{
    internal static readonly ProfessionOption[] Options =
    [
        new("", "全部", HasIcon: false),
        new("pioneer", "先鋒"),
        new("warrior", "近衛"),
        new("tank", "重裝"),
        new("sniper", "狙擊"),
        new("caster", "術師"),
        new("medic", "醫療"),
        new("support", "輔助"),
        new("special", "特種"),
        new(CharacterPack.EnemyBoss, "敵方領袖單位", HasIcon: false),
        new(CharacterPack.EnemyOther, "敵方非領袖單位", HasIcon: false)
    ];

    private static readonly Dictionary<string, string> ByCharacter = ReadProfessions();

    internal static string? Find(string characterId) =>
        ByCharacter.GetValueOrDefault(NormalizeCharacterId(characterId));

    internal static string NormalizeCharacterId(string characterId)
    {
        string key = characterId.ToLowerInvariant();
        if (key.StartsWith("char_", StringComparison.Ordinal))
        {
            key = key[5..];
        }
        return key.Replace('_', '-');
    }

    private static Dictionary<string, string> ReadProfessions()
    {
        // ArknightsGameResource character_table.json at 74bff017962d60be0f711dae8bd97b2e14fbd807.
        using Stream source = typeof(WardrobeProfessions).Assembly
            .GetManifestResourceStream("ArkPet.CharacterProfessions.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(source)!;
    }

    internal sealed record ProfessionOption(string Id, string Name, bool HasIcon = true)
    {
        // In-game icons from MooncellWiki/prts-design at 38b02e40eee09d92e2314e234020f825eda75e2b.
        public Uri? Icon => !HasIcon ? null : new Uri(
            $"pack://application:,,,/ArkPet;component/Wardrobe/ProfessionIcons/{Id}.png");
    }
}
