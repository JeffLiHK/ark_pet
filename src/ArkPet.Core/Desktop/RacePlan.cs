using System;
using System.Drawing;
using System.Linq;

namespace ArkPet.Core;

internal readonly record struct RaceCandidate(double WidthDip, double HeightDip, bool Selected = true, bool Eligible = true);

internal sealed record RacePlan(int Capacity, int SelectedCount, double Left, int Top, int Height, double DistanceDip, string? Error)
{
    private const int VerticalMargin = 12;

    internal bool CanStart => Error is null;

    internal static RacePlan Measure(Rectangle work, double scale, RaceCandidate[] candidates)
    {
        RaceCandidate[] selected = candidates.Where(pet => pet.Selected).ToArray();
        RaceCandidate[] measured = selected.Length == 0 ? candidates : selected;
        double tallest = measured.Length == 0 ? 0 : scale * (16 + measured.Max(pet => pet.HeightDip));
        int height = work.Height - 2 * VerticalMargin;
        int capacity = tallest > 0 ? Math.Max(0, (int)(height / tallest)) : 0;
        double margin = measured.Length == 0 ? 0 : scale * (24 + measured.Max(pet => pet.WidthDip));
        double distance = (work.Width - 2 * margin) / scale;
        string? error = selected.Length switch
        {
            < 2 => "日常情境下至少需要兩隻可見且能走路的小人。",
            _ when selected.Any(pet => !pet.Eligible) => "參賽小人需能在所選螢幕全區活動。",
            _ when selected.Length > capacity => "所選小人超出這個螢幕的跑道容量。",
            _ when distance < 100 => "螢幕寬度不足以使用目前的小人尺寸。",
            _ => null
        };
        return new RacePlan(capacity, selected.Length, work.Left + margin, work.Top + VerticalMargin, height, distance, error);
    }
}
