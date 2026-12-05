using System;
using System.Collections.Generic;

namespace ArkPet.Windows.Media;

internal enum ManualPetAction
{
    Free,
    Idle,
    Walk,
    Sit,
    Sleep,
    Interact
}

internal sealed record PetActionOption(ManualPetAction Action, string Name, FrameClip Clip)
{
    internal static IEnumerable<PetActionOption> ForOutfit(LoadedOutfit outfit, bool includeFree)
    {
        foreach (ManualPetAction action in Enum.GetValues<ManualPetAction>())
        {
            if ((includeFree || action != ManualPetAction.Free) && GetClip(outfit, action) is { } clip)
            {
                yield return new PetActionOption(action, GetName(action), clip);
            }
        }
    }

    internal static FrameClip? GetClip(LoadedOutfit outfit, ManualPetAction action) => action switch
    {
        ManualPetAction.Free or ManualPetAction.Idle => outfit.Idle,
        ManualPetAction.Walk => outfit.Move,
        ManualPetAction.Sit => outfit.Sit,
        ManualPetAction.Sleep => outfit.Sleep,
        ManualPetAction.Interact => outfit.Touch,
        _ => null
    };

    private static string GetName(ManualPetAction action) => action switch
    {
        ManualPetAction.Free => "自由",
        ManualPetAction.Idle => "待機",
        ManualPetAction.Walk => "行走",
        ManualPetAction.Sit => "坐下",
        ManualPetAction.Sleep => "睡覺",
        ManualPetAction.Interact => "互動",
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };
}
