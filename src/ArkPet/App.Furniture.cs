using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using ArkPet.Windows.Desktop;
using DrawingPoint = System.Drawing.Point;
using Screen = System.Windows.Forms.Screen;

namespace ArkPet.Windows;

internal sealed record DesktopFurniture(FurnitureKind Kind, DesktopPosition Position);

public partial class App
{
    private const double FurnitureSitChance = 0.30;
    private readonly List<FurnitureView> _furniture = [];
    private DispatcherTimer? _furnitureTimer;

    internal static string FurnitureName(FurnitureKind kind) => kind switch
    {
        FurnitureKind.Chair => "紙箱小凳",
        FurnitureKind.Toilet => "單人坐便器",
        _ => "一個紙箱"
    };

    private bool CanUseFurniture => CanPlayDesktopGames && _chase is null && _race is null;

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
            var view = new FurnitureView(item, new DesktopPropWindow(item.Kind));
            view.Window.FurnitureDropped += (location, screen) => MoveFurniture(view, location, screen);
            if (view.SeatHeightDip.HasValue)
            {
                view.Window.FurnitureClicked += () => UseFurnitureSeat(view);
            }
            _furniture.Add(view);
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

    private void MoveFurniture(FurnitureView view, DrawingPoint location, Screen screen)
    {
        var work = screen.WorkingArea;
        var position = new DesktopPosition(screen.DeviceName,
            (double)(location.X - work.Left) / work.Width, (double)(location.Y - work.Top) / work.Height);
        view.Window.Place(location);
        if (view.Item.Position == position)
        {
            return;
        }

        ReleaseFurnitureClaim(view);
        view.SeatEncounters.Clear();
        view.Location = location;
        view.Display = screen.Bounds;
        var updated = view.Item with { Position = position };
        _settings = _settings with
        {
            Furniture = _settings.Furniture.Select(item => ReferenceEquals(item, view.Item) ? updated : item).ToArray()
        };
        view.Item = updated;
        SaveSettings();
        _mainInterface?.RefreshFurnitureControls();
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
                item.Window.SetFurnitureDragEnabled(false);
                item.Window.Hide();
            }
            return;
        }

        Screen[] screens = Screen.AllScreens;
        long now = Stopwatch.GetTimestamp();
        foreach (FurnitureView item in _furniture)
        {
            item.Window.SetFurnitureDragEnabled(_settings.InteractionEnabled && !_effectiveAvoidance.PassThrough);
            if (item.Window.IsDraggingFurniture)
            {
                ReleaseFurnitureClaim(item);
                continue;
            }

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
                item.SeatEncounters.Clear();
                item.Location = location;
                item.Display = screen.Bounds;
            }
            item.Window.Place(location);
            if (!item.Window.IsVisible)
            {
                item.Window.Show();
                item.Window.Place(location);
            }
            if (!CanUseFurniture || (!_settings.FreeModeEnabled && !item.ManualUse))
            {
                ReleaseFurnitureClaim(item);
                continue;
            }

            item.SeatEncounters.RemoveWhere(pet => !pet.IsNearFurniture(item.Location, item.Display));
            if (item.Pet is { } occupant)
            {
                if (!_pets.Any(pet => pet.Window == occupant) ||
                    !occupant.CanContinueDesktopWalk(DesktopActivity.Furniture, allowStationary: item.ManualUse) ||
                    (item.Arrived is { } arrived && Stopwatch.GetElapsedTime(arrived, now).TotalSeconds >= 6))
                {
                    ReleaseFurnitureClaim(item);
                }
                continue;
            }
            TryClaimFurniture(item, now);
        }

        UpdateFurnitureLayers();
    }

    private void UseFurnitureSeat(FurnitureView item)
    {
        if (_settings.InteractionEnabled && CanUseFurniture && item.Pet is null && item.Window.IsVisible)
        {
            TryClaimFurniture(item, Stopwatch.GetTimestamp(), manual: true);
        }
    }

    private void TryClaimFurniture(FurnitureView item, long now, bool manual = false)
    {
        if (!manual && now < item.NextClaim)
        {
            return;
        }

        double? seatHeight = item.SeatHeightDip;
        foreach (var candidate in _pets.Select(pet => (pet.Window, Feet: pet.Window.DesktopFeet))
            .Where(candidate => candidate.Feet is not null && !candidate.Window.HasDesktopActivity &&
                (manual || !candidate.Window.FollowLeader) && !candidate.Window.IsGoalWalking && !candidate.Window.IsYielding)
            .OrderBy(candidate => (candidate.Feet!.Value - new Point(item.Location.X, item.Location.Y)).LengthSquared))
        {
            PetWindow pet = candidate.Window;
            if (seatHeight.HasValue && (!pet.HasFurnitureSitAnimation ||
                (!manual && (!pet.IsWalkingFreely || item.SeatEncounters.Contains(pet) ||
                    !pet.IsNearFurniture(item.Location, item.Display)))))
            {
                continue;
            }
            if (pet.FurnitureTarget(item.Location, item.Display, candidate.Feet!.Value, seatHeight, manual) is not { } target)
            {
                continue;
            }
            if (seatHeight.HasValue)
            {
                item.SeatEncounters.Add(pet);
                if (!manual && Random.Shared.NextDouble() >= FurnitureSitChance)
                {
                    continue;
                }
            }
            if (!pet.BeginDesktopActivity(DesktopActivity.Furniture, allowStationary: manual))
            {
                continue;
            }
            item.Pet = pet;
            item.ManualUse = manual;
            if (pet.TryWalkTo(DesktopActivity.Furniture, target, result =>
                {
                    if (result != WalkResult.Arrived ||
                        (seatHeight is { } height && !pet.TrySitAtFurniture(height, item.Location.Y)))
                    {
                        ReleaseFurnitureClaim(item);
                    }
                    else
                    {
                        item.Arrived = Stopwatch.GetTimestamp();
                        if (!seatHeight.HasValue)
                        {
                            pet.ReactToTreat();
                        }
                    }
                }, allowStationary: manual))
            {
                return;
            }
            ReleaseFurnitureClaim(item);
        }
    }

    private void UpdateFurnitureLayers()
    {
        var furniture = _furniture.Where(item => item.Window.IsVisible)
            .ToDictionary(item => new WindowInteropHelper(item.Window).Handle, item => item.Window);
        if (furniture.Count == 0)
        {
            return;
        }

        var pets = _pets.Where(pet => pet.Window.IsVisible)
            .Select(pet => new WindowInteropHelper(pet.Window).Handle).ToHashSet();
        if (pets.Count == 0)
        {
            foreach (DesktopPropWindow window in furniture.Values)
            {
                window.Topmost = true;
            }
            return;
        }

        var handles = new HashSet<IntPtr>(pets);
        handles.UnionWith(furniture.Keys);
        List<IntPtr> order = NativeMethods.GetWindowZOrder(handles);
        if (order.Count != handles.Count)
        {
            return;
        }

        int backmostPet = order.FindLastIndex(pets.Contains);
        IntPtr petHandle = order[backmostPet];
        bool topmost = NativeMethods.IsTopmost(petHandle);
        // Keep the pets where Windows put them. Only move furniture across or within the Z-order bands.
        for (int index = order.Count - 1; index >= 0; index--)
        {
            IntPtr handle = order[index];
            if (furniture.TryGetValue(handle, out DesktopPropWindow? window) &&
                (index < backmostPet || window.Topmost != topmost || NativeMethods.IsTopmost(handle) != topmost))
            {
                window.Topmost = topmost;
                NativeMethods.EnsureTopmost(handle, topmost);
                NativeMethods.PlaceBehind(handle, petHandle);
            }
        }
    }

    private static void ReleaseFurnitureClaim(FurnitureView item)
    {
        if (item.Pet is not { } pet)
        {
            return;
        }
        item.Pet = null;
        item.ManualUse = false;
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

    private sealed class FurnitureView(DesktopFurniture item, DesktopPropWindow window)
    {
        internal DesktopFurniture Item { get; set; } = item;
        internal DesktopPropWindow Window { get; } = window;
        // Seat surfaces in the displayed furniture sprites, measured from the bottom edge.
        internal double? SeatHeightDip { get; } = item.Kind switch
        {
            FurnitureKind.Chair => 18,
            FurnitureKind.Toilet => 21,
            _ => null
        };
        internal HashSet<PetWindow> SeatEncounters { get; } = [];
        internal DrawingPoint Location { get; set; }
        internal System.Drawing.Rectangle Display { get; set; }
        internal PetWindow? Pet { get; set; }
        internal bool ManualUse { get; set; }
        internal long? Arrived { get; set; }
        internal long NextClaim { get; set; }
    }
}
