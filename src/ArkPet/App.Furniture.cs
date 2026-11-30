using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using ArkPet.Windows.Desktop;
using DrawingPoint = System.Drawing.Point;
using Screen = System.Windows.Forms.Screen;

namespace ArkPet.Windows;

internal sealed record DesktopFurniture(FurnitureKind Kind, DesktopPosition Position);

public partial class App
{
    private readonly List<FurnitureView> _furniture = [];
    private DispatcherTimer? _furnitureTimer;

    internal static string FurnitureName(FurnitureKind kind) => kind == FurnitureKind.Chair ? "小椅子" : "紙箱";

    internal void AddFurniture(FurnitureKind kind, string display, double x)
    {
        if (_settings.Furniture.Length < 2)
        {
            UpdateSettings(_settings with { Furniture = [.. _settings.Furniture, new(kind, new(display, x, 1))] });
        }
    }

    internal void RemoveFurniture(DesktopFurniture item) =>
        UpdateSettings(_settings with { Furniture = _settings.Furniture.Where(existing => !ReferenceEquals(existing, item)).ToArray() });

    private void ConfigureFurniture()
    {
        foreach (FurnitureView item in _furniture)
        {
            ReleaseFurnitureClaim(item);
            item.Window.Dismiss();
        }
        _furniture.Clear();
        _furnitureTimer?.Stop();
        if (_exiting || !_desktopReady || _settings.Furniture.Length == 0)
        {
            return;
        }

        foreach (DesktopFurniture item in _settings.Furniture)
        {
            _furniture.Add(new FurnitureView(item, new DesktopPropWindow(item.Kind)));
        }
        if (_furnitureTimer is null)
        {
            _furnitureTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _furnitureTimer.Tick += (_, _) => UpdateFurniture();
        }
        UpdateFurniture();
        _furnitureTimer.Start();
    }

    private void UpdateFurniture()
    {
        if (_exiting)
        {
            return;
        }
        if (_sessionLocked || EffectiveScenario == DesktopScenario.Hidden)
        {
            foreach (FurnitureView item in _furniture)
            {
                ReleaseFurnitureClaim(item);
                item.Window.Hide();
            }
            return;
        }

        Screen[] screens = Screen.AllScreens;
        long now = Stopwatch.GetTimestamp();
        foreach (FurnitureView item in _furniture)
        {
            DesktopPosition placement = item.Item.Position;
            Screen screen = screens.FirstOrDefault(candidate => candidate.DeviceName == placement.Display) ??
                Screen.PrimaryScreen ?? screens[0];
            var work = screen.WorkingArea;
            int x = work.Left + (int)Math.Round(placement.X * work.Width);
            int y = work.Top + (int)Math.Round(placement.Y * work.Height);
            var location = new DrawingPoint(x, y);
            if (item.Location != location || item.Display != screen.Bounds)
            {
                ReleaseFurnitureClaim(item);
                item.Location = location;
                item.Display = screen.Bounds;
            }
            item.Window.Place(location);
            if (!item.Window.IsVisible)
            {
                item.Window.Show();
                item.Window.Place(location);
            }
            if (!CanPlayDesktopGames || _chase is not null || _race is not null || !_settings.FreeModeEnabled)
            {
                ReleaseFurnitureClaim(item);
                continue;
            }

            if (item.Pet is { } occupant)
            {
                if (!_pets.Any(pet => pet.Window == occupant) ||
                    !occupant.CanContinueDesktopWalk(DesktopActivity.Furniture) ||
                    (item.Arrived is { } arrived && Stopwatch.GetElapsedTime(arrived, now).TotalSeconds >= 6))
                {
                    ReleaseFurnitureClaim(item);
                }
                continue;
            }
            TryClaimFurniture(item, now);
        }
    }

    private void TryClaimFurniture(FurnitureView item, long now)
    {
        if (now < item.NextClaim)
        {
            return;
        }

        foreach (var candidate in _pets.Select(pet => (pet.Window, Feet: pet.Window.DesktopFeet))
            .Where(candidate => candidate.Feet is not null && !candidate.Window.FollowLeader &&
                !candidate.Window.IsGoalWalking && !candidate.Window.IsYielding)
            .OrderBy(candidate => Math.Abs(candidate.Feet!.Value.X - item.Location.X)))
        {
            PetWindow pet = candidate.Window;
            if (pet.FurnitureTarget(item.Location, item.Display, candidate.Feet!.Value) is not { } target ||
                !pet.BeginDesktopActivity(DesktopActivity.Furniture))
            {
                continue;
            }
            item.Pet = pet;
            if (pet.TryWalkTo(DesktopActivity.Furniture, target, result =>
                {
                    if (result == WalkResult.Arrived)
                    {
                        item.Arrived = Stopwatch.GetTimestamp();
                        pet.RestAtFurniture(item.Item.Kind == FurnitureKind.Chair, item.Location.Y);
                    }
                    else
                    {
                        ReleaseFurnitureClaim(item);
                    }
                }))
            {
                return;
            }
            ReleaseFurnitureClaim(item);
        }
    }

    private static void ReleaseFurnitureClaim(FurnitureView item)
    {
        if (item.Pet is not { } pet)
        {
            return;
        }
        item.Pet = null;
        item.Arrived = null;
        item.NextClaim = Stopwatch.GetTimestamp() + 12 * Stopwatch.Frequency;
        pet.EndDesktopActivity(DesktopActivity.Furniture);
    }

    private void ReleaseFurnitureClaims()
    {
        foreach (FurnitureView item in _furniture)
        {
            ReleaseFurnitureClaim(item);
        }
    }

    private sealed record FurnitureView(DesktopFurniture Item, DesktopPropWindow Window)
    {
        internal DrawingPoint Location { get; set; }
        internal System.Drawing.Rectangle Display { get; set; }
        internal PetWindow? Pet { get; set; }
        internal long? Arrived { get; set; }
        internal long NextClaim { get; set; }
    }
}
