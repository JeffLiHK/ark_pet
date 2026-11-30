using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Threading;
using ArkPet.Windows.Desktop;
using Screen = System.Windows.Forms.Screen;

namespace ArkPet.Windows;

public partial class App
{
    private Treat? _treat;
    private DispatcherTimer? _treatTimer;

    private void DropTreat(TreatKind kind)
    {
        if (EffectiveScenario != DesktopScenario.Daily || !NativeMethods.GetCursorPos(out Point cursor))
        {
            return;
        }

        RemoveTreat();
        Screen screen = Screen.FromPoint(cursor);
        Rectangle workArea = screen.WorkingArea;
        int x = workArea.Width > 40 ? Math.Clamp(cursor.X, workArea.Left + 20, workArea.Right - 20)
            : workArea.Left + workArea.Width / 2;
        int y = Math.Clamp(cursor.Y - 36, Math.Min(workArea.Bottom, workArea.Top + 36), workArea.Bottom);
        var window = new DesktopPropWindow(kind);
        _treat = new Treat(window, screen, x, y, Stopwatch.GetTimestamp());
        window.Place(new Point(x, y));
        window.Show();
        window.Place(new Point(x, y));

        if (_treatTimer is null)
        {
            _treatTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(30)
            };
            _treatTimer.Tick += UpdateTreat;
        }
        _treatTimer.Start();
    }

    private void UpdateTreat(object? sender, EventArgs args)
    {
        if (_treat is not { } treat)
        {
            return;
        }

        long now = Stopwatch.GetTimestamp();
        if (EffectiveScenario != DesktopScenario.Daily || Stopwatch.GetElapsedTime(treat.Created, now).TotalSeconds >= 20 ||
            !Screen.AllScreens.Any(screen => screen.DeviceName == treat.Screen.DeviceName && screen.Bounds == treat.Screen.Bounds))
        {
            RemoveTreat();
            return;
        }

        double elapsed = Math.Min(0.06, Stopwatch.GetElapsedTime(treat.LastTick, now).TotalSeconds);
        treat.LastTick = now;
        double nextY = treat.Y;
        if (treat.Support is null)
        {
            treat.FallSpeed = Math.Min(1000, treat.FallSpeed + 1450 * elapsed);
            nextY += treat.FallSpeed * elapsed;
        }

        DesktopSurface? support = DesktopSurface.FindSupport(treat.Screen.Bounds, treat.X, treat.Y, nextY,
            treat.Screen.Bounds.Top + 32, treat.Support, now);
        if (support != treat.Support && treat.Pet is { } claimant)
        {
            claimant.Window.CancelGoalWalk(treat);
        }
        treat.Support = support;
        treat.Y = support?.Top ?? nextY;
        treat.View.Place(new Point(treat.X, (int)Math.Round(treat.Y)));
        if (support is null || treat.Pet is not null)
        {
            return;
        }

        var eligible = _pets.Select(pet => (Pet: pet, Feet: pet.Window.DesktopFeet,
                Destination: pet.Window.TreatDestination(treat.X, support.Value, treat.Screen.Bounds)))
            .Where(candidate => candidate.Feet.HasValue && candidate.Destination.HasValue)
            .OrderBy(candidate => (candidate.Feet!.Value - candidate.Destination!.Value).LengthSquared)
            .ThenBy(candidate => candidate.Pet.Slot);
        foreach (var candidate in eligible)
        {
            if (candidate.Pet.Window.TryWalkTo(treat, candidate.Destination!.Value,
                result => FinishTreatClaim(treat, candidate.Pet, result)))
            {
                treat.Pet = candidate.Pet;
                return;
            }
        }
    }

    private void FinishTreatClaim(Treat treat, PetEntry pet, WalkResult result)
    {
        if (!ReferenceEquals(treat, _treat))
        {
            return;
        }
        treat.Pet = null;
        if (result == WalkResult.Arrived)
        {
            RemoveTreat();
            pet.Window.ReactToTreat();
        }
    }

    private void RemoveTreat()
    {
        _treatTimer?.Stop();
        if (_treat is { } treat)
        {
            _treat = null;
            treat.Pet?.Window.CancelGoalWalk(treat);
            treat.View.Dismiss();
        }
    }

    private sealed record Treat(DesktopPropWindow View, Screen Screen, int X, double StartY, long Created)
    {
        internal double Y { get; set; } = StartY;
        internal double FallSpeed { get; set; }
        internal long LastTick { get; set; } = Created;
        internal DesktopSurface? Support { get; set; }
        internal PetEntry? Pet { get; set; }
    }
}
