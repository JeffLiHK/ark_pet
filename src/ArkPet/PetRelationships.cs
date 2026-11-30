using System;
using System.Collections.Generic;

namespace ArkPet.Windows;

internal static class PetRelationships
{
    private static readonly HashSet<string> PenguinLogistics = new(StringComparer.OrdinalIgnoreCase)
    {
        "101-sora", "102-texas", "1028-texas2", "103-angel"
    };

    internal static PetRelationship? Find(string? first, string? second)
    {
        if (first is null || second is null || StringComparer.OrdinalIgnoreCase.Equals(first, second))
        {
            return null;
        }
        if (Matches(first, second, "1028-texas2", "1038-whitw2") ||
            Matches(second, first, "1028-texas2", "1038-whitw2"))
        {
            return new("！", "1028-texas2", "cn_007");
        }

        return PenguinLogistics.Contains(first) && PenguinLogistics.Contains(second) ? new("♪") : null;
    }

    internal static double? Distance(double x, double y, double dpi) =>
        Math.Abs(x) <= 90 * dpi && Math.Abs(y) <= 30 * dpi ? x * x + y * y : null;

    private static bool Matches(string first, string second, string firstId, string secondId) =>
        StringComparer.OrdinalIgnoreCase.Equals(first, firstId) &&
        StringComparer.OrdinalIgnoreCase.Equals(second, secondId);
}

internal sealed record PetRelationship(string Symbol, string? VoiceCharacter = null, string? VoiceLine = null);
