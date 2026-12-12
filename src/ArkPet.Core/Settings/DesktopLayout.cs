using System;
using System.Collections.Generic;
using System.Linq;

namespace ArkPet.Core;

internal enum ActivityScope
{
    CurrentDisplay,
    SelectedDisplay,
    Corner
}

internal enum ActivityCorner
{
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight
}

internal sealed record ActivityArea(ActivityScope Scope = ActivityScope.CurrentDisplay,
    string? Display = null, ActivityCorner Corner = ActivityCorner.BottomRight);

internal sealed record OutfitKey(string CharacterId, string OutfitId)
{
    internal static bool IsValid(OutfitKey? key) => key is not null &&
        !string.IsNullOrWhiteSpace(key.CharacterId) && !string.IsNullOrWhiteSpace(key.OutfitId);
}

internal interface ILayoutPet
{
    int Slot { get; }
    OutfitKey Outfit { get; }
}

internal sealed record DesktopPosition(string Display, double X, double Y)
{
    internal static bool IsCoordinate(double value) => value is >= 0 and <= 1;
}

internal sealed record SavedPet(int Slot, OutfitKey Outfit, DesktopPosition? Position,
    bool Topmost, bool Visible, ActivityArea Activity, bool AllowPetInteraction = SavedPet.DefaultInteraction, bool Flipped = false,
    bool FollowLeader = false, bool BattleEasterEggEnabled = false) : ILayoutPet
{
    internal const bool DefaultInteraction = true;
}

internal sealed record DesktopConfiguration(string Name, SavedPet[] Pets)
{
    internal const int MaxNameLength = 40;

    internal static bool IsValidName(string? name) =>
        name is { Length: > 0 and <= MaxNameLength } && name == name.Trim() && !name.Any(char.IsControl);

    // Slot numbers are zero-based. Their one-based labels must still fit in an int.
    internal static bool IsValidPet(ILayoutPet? pet) =>
        pet is { Slot: >= 0 and < int.MaxValue } && OutfitKey.IsValid(pet.Outfit);

    internal static bool HasValidPets(IEnumerable<ILayoutPet> pets, bool requirePrimary = true)
    {
        var slots = new HashSet<int>();
        foreach (ILayoutPet pet in pets)
        {
            if (!IsValidPet(pet) || !slots.Add(pet.Slot))
            {
                return false;
            }
        }
        return !requirePrimary || slots.Contains(0);
    }
}

internal sealed record DailyOutfit(DateOnly Date, OutfitKey Outfit);
