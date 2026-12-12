using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using ArkPet.Windows.Desktop;
using ArkPet.Windows.Media;
using DrawingPoint = System.Drawing.Point;
using Screen = System.Windows.Forms.Screen;

namespace ArkPet.Windows;

internal sealed record DesktopFurniture(
    string FurnitureId,
    DesktopPosition Position,
    int ScalePercent = 100,
    bool Flipped = false,
    Guid InstanceId = default,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    FurnitureKind? Kind = null);

public partial class App
{
    private const double FurnitureRestChance = 0.30;
    private const double FurnitureReactChance = 0.15;
    private readonly List<FurnitureView> _furniture = [];
    private DispatcherTimer? _furnitureTimer;

    private bool CanUseFurniture => CanPlayDesktopGames && _chase is null && _race is null;

    internal bool AddFurniture(string furnitureId, string display, double x, double y = 1.0, int scalePercent = 100)
    {
        if (_settings.Furniture.Length >= PetSettings.MaxFurnitureCount ||
            _furnitureLibrary.Find(furnitureId) is null)
        {
            return false;
        }

        int validScale = PetSettings.FurnitureScales.Contains(scalePercent) ? scalePercent : 100;
        var entry = new DesktopFurniture(
            furnitureId,
            new DesktopPosition(display, Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1)),
            validScale,
            Flipped: false,
            InstanceId: Guid.NewGuid());
        UpdateSettings(_settings with { Furniture = [.. _settings.Furniture, entry] });
        return true;
    }

    internal void RemoveFurniture(DesktopFurniture item) =>
        UpdateSettings(_settings with
        {
            Furniture = _settings.Furniture.Where(existing => existing.InstanceId != item.InstanceId).ToArray()
        });

    internal void ClearAllFurniture()
    {
        if (_settings.Furniture.Length > 0)
        {
            UpdateSettings(_settings with { Furniture = [] });
        }
    }

    internal void ToggleFurnitureFlip(DesktopFurniture item) =>
        UpdateFurnitureItem(item.InstanceId, existing => existing with { Flipped = !existing.Flipped });

    internal void SetFurnitureScale(DesktopFurniture item, int scalePercent)
    {
        if (!PetSettings.FurnitureScales.Contains(scalePercent))
        {
            return;
        }
        UpdateFurnitureItem(item.InstanceId, existing => existing with { ScalePercent = scalePercent });
    }

    private void UpdateFurnitureItem(Guid instanceId, Func<DesktopFurniture, DesktopFurniture> update)
    {
        bool changed = false;
        DesktopFurniture[] next = new DesktopFurniture[_settings.Furniture.Length];
        for (int index = 0; index < _settings.Furniture.Length; index++)
        {
            DesktopFurniture existing = _settings.Furniture[index];
            if (existing.InstanceId == instanceId)
            {
                DesktopFurniture updated = update(existing);
                next[index] = updated;
                changed |= updated != existing;
            }
            else
            {
                next[index] = existing;
            }
        }
        if (changed)
        {
            UpdateSettings(_settings with { Furniture = next });
        }
    }

    private void ConfigureFurniture()
    {
        if (_exiting || !_desktopReady || _settings.Furniture.Length == 0)
        {
            foreach (FurnitureView item in _furniture)
            {
                ReleaseFurnitureClaim(item);
                item.Window.Dismiss();
            }
            _furniture.Clear();
            _furnitureTimer?.Stop();
            return;
        }

        var existingById = _furniture.ToDictionary(view => view.Item.InstanceId);
        var desiredIds = _settings.Furniture.Select(item => item.InstanceId).ToHashSet();

        for (int index = _furniture.Count - 1; index >= 0; index--)
        {
            FurnitureView view = _furniture[index];
            if (!desiredIds.Contains(view.Item.InstanceId))
            {
                ReleaseFurnitureClaim(view);
                view.Window.Dismiss();
                _furniture.RemoveAt(index);
            }
        }

        var ordered = new List<FurnitureView>(_settings.Furniture.Length);
        foreach (DesktopFurniture item in _settings.Furniture)
        {
            FurnitureDefinition definition = _furnitureLibrary.Find(item.FurnitureId)
                ?? _furnitureLibrary.Find(FurnitureCatalog.LegacyBoxId)!;
            string themeName = _furnitureLibrary.ThemeName(definition);
            var sprite = _furnitureLibrary.LoadDesktopSprite(definition);

            if (existingById.TryGetValue(item.InstanceId, out FurnitureView? view))
            {
                bool appearanceChanged = view.Item.ScalePercent != item.ScalePercent ||
                    view.Item.Flipped != item.Flipped ||
                    view.Item.FurnitureId != item.FurnitureId ||
                    view.PetSizePercent != _settings.SizePercent;
                view.Item = item;
                view.Definition = definition;
                if (appearanceChanged)
                {
                    view.PetSizePercent = _settings.SizePercent;
                    view.Window.ApplyFurnitureAppearance(sprite, definition, themeName,
                        _settings.SizePercent, item.ScalePercent, item.Flipped);
                    view.RestHeightDip = definition.ComputeRestHeightDip(view.Window.Height);
                    if (view.Location != default)
                    {
                        view.Window.Place(view.Location);
                    }
                }
                ordered.Add(view);
            }
            else
            {
                var window = new DesktopPropWindow(definition, themeName, sprite,
                    _settings.SizePercent, item.ScalePercent, item.Flipped);
                var created = new FurnitureView(item, definition, window, _settings.SizePercent);
                window.FurnitureDropped += (location, screen) => MoveFurniture(created, location, screen);
                window.FurnitureClicked += () => UseFurnitureRest(created);
                window.FurnitureFlipRequested += () => ToggleFurnitureFlip(created.Item);
                window.FurnitureScaleRequested += scale => SetFurnitureScale(created.Item, scale);
                window.FurniturePickerRequested += OpenFurniturePicker;
                window.FurnitureRemoveRequested += () => RemoveFurniture(created.Item);
                ordered.Add(created);
            }
        }

        _furniture.Clear();
        _furniture.AddRange(ordered);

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
            Math.Clamp((double)(location.X - work.Left) / work.Width, 0, 1),
            Math.Clamp((double)(location.Y - work.Top) / work.Height, 0, 1));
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
            Furniture = _settings.Furniture.Select(item => item.InstanceId == view.Item.InstanceId ? updated : item).ToArray()
        };
        view.Item = updated;
        SaveSettings();
        _mainInterface?.RefreshFurnitureControls();
        _furniturePicker?.RefreshPlacementState();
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

            if (item.Definition.Interaction == FurnitureInteractionMode.None)
            {
                ReleaseFurnitureClaim(item);
                continue;
            }
            if (!CanUseFurniture || (!_settings.FreeModeEnabled && item.Purpose != WalkPurpose.FurnitureInvitation))
            {
                ReleaseFurnitureClaim(item);
                continue;
            }

            item.SeatEncounters.RemoveWhere(pet => !pet.IsNearFurniture(item.Location, item.Display));
            if (item.Pet is { } occupant)
            {
                if (!_pets.Any(pet => pet.Window == occupant) ||
                    !occupant.CanContinueFurniture(item.Purpose) ||
                    (item.Arrived is { } arrived && Stopwatch.GetElapsedTime(arrived, now).TotalSeconds >= item.StaySeconds))
                {
                    ReleaseFurnitureClaim(item);
                }
                continue;
            }
            TryClaimFurniture(item, now);
        }

        UpdateFurnitureLayers();
    }

    private void UseFurnitureRest(FurnitureView item)
    {
        if (item.Definition.Interaction is not (FurnitureInteractionMode.Sit or FurnitureInteractionMode.Sleep))
        {
            return;
        }
        if (_settings.InteractionEnabled && CanUseFurniture && item.Pet is null && item.Window.IsVisible)
        {
            TryClaimFurniture(item, Stopwatch.GetTimestamp(), manual: true);
        }
    }

    private void TryClaimFurniture(FurnitureView item, long now, bool manual = false)
    {
        FurnitureInteractionMode mode = item.Definition.Interaction;
        if (mode == FurnitureInteractionMode.None)
        {
            return;
        }
        if (!manual && now < item.NextClaim)
        {
            return;
        }

        bool isRest = mode is FurnitureInteractionMode.Sit or FurnitureInteractionMode.Sleep;
        WalkPurpose purpose = manual ? WalkPurpose.FurnitureInvitation : WalkPurpose.Automatic;
        double? restHeight = isRest ? item.RestHeightDip : null;
        foreach (var candidate in _pets.Select(pet => (pet.Window, Feet: pet.Window.DesktopFeet))
            .Where(candidate => candidate.Feet is not null && !candidate.Window.HasDesktopActivity &&
                (manual || !candidate.Window.FollowLeader) && !candidate.Window.IsGoalWalking && !candidate.Window.IsYielding)
            .OrderBy(candidate => (candidate.Feet!.Value - new Point(item.Location.X, item.Location.Y)).LengthSquared))
        {
            PetWindow pet = candidate.Window;
            if (isRest)
            {
                bool canRest = mode == FurnitureInteractionMode.Sleep
                    ? pet.HasFurnitureSleepAnimation
                    : pet.HasFurnitureSitAnimation;
                if (!canRest || (!manual && (!pet.IsWalkingFreely || item.SeatEncounters.Contains(pet) ||
                    !pet.IsNearFurniture(item.Location, item.Display))))
                {
                    continue;
                }
            }
            else if (!manual && (!pet.IsWalkingFreely || item.SeatEncounters.Contains(pet) ||
                !pet.IsNearFurniture(item.Location, item.Display)))
            {
                continue;
            }

            if (pet.FurnitureTarget(item.Location, item.Display, candidate.Feet!.Value, restHeight, purpose) is not { } target)
            {
                continue;
            }

            item.SeatEncounters.Add(pet);
            if (!manual)
            {
                double chance = isRest ? FurnitureRestChance : FurnitureReactChance;
                if (Random.Shared.NextDouble() >= chance)
                {
                    continue;
                }
            }

            if (!pet.BeginDesktopActivity(DesktopActivity.Furniture, purpose))
            {
                continue;
            }
            item.Pet = pet;
            item.Purpose = purpose;
            item.StaySeconds = mode switch
            {
                FurnitureInteractionMode.Sleep => Random.Shared.Next(8, 13),
                FurnitureInteractionMode.Sit => Random.Shared.Next(6, 11),
                _ => 4
            };
            if (pet.TryWalkTo(DesktopActivity.Furniture, target, result =>
                {
                    if (result != WalkResult.Arrived)
                    {
                        ReleaseFurnitureClaim(item);
                        return;
                    }
                    if (restHeight is { } height)
                    {
                        RoamingAction action = mode == FurnitureInteractionMode.Sleep
                            ? RoamingAction.Sleep
                            : RoamingAction.Sit;
                        if (!pet.TryRestAtFurniture(action, height, item.Location.Y))
                        {
                            ReleaseFurnitureClaim(item);
                            return;
                        }
                    }
                    else
                    {
                        pet.ReactToTreat();
                    }
                    item.Arrived = Stopwatch.GetTimestamp();
                }, purpose))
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
        item.Purpose = WalkPurpose.Automatic;
        item.Arrived = null;
        int cooldownSeconds = item.Definition.Interaction == FurnitureInteractionMode.React ? 25 : 12;
        item.NextClaim = Stopwatch.GetTimestamp() + cooldownSeconds * Stopwatch.Frequency;
        pet.EndDesktopActivity(DesktopActivity.Furniture);
    }

    private void ReleaseFurnitureClaims()
    {
        foreach (FurnitureView item in _furniture)
        {
            ReleaseFurnitureClaim(item);
        }
    }

    private sealed class FurnitureView(
        DesktopFurniture item,
        FurnitureDefinition definition,
        DesktopPropWindow window,
        int petSizePercent)
    {
        internal DesktopFurniture Item { get; set; } = item;
        internal FurnitureDefinition Definition { get; set; } = definition;
        internal DesktopPropWindow Window { get; } = window;
        internal int PetSizePercent { get; set; } = petSizePercent;
        internal double? RestHeightDip { get; set; } = definition.ComputeRestHeightDip(window.Height);
        internal HashSet<PetWindow> SeatEncounters { get; } = [];
        internal DrawingPoint Location { get; set; }
        internal System.Drawing.Rectangle Display { get; set; }
        internal PetWindow? Pet { get; set; }
        internal WalkPurpose Purpose { get; set; }
        internal long? Arrived { get; set; }
        internal long NextClaim { get; set; }
        internal double StaySeconds { get; set; } = 6;
    }
}
