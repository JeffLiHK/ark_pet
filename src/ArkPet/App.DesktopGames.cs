using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using ArkPet.Windows.Desktop;
using Screen = System.Windows.Forms.Screen;

namespace ArkPet.Windows;

public partial class App
{
    private Chase? _chase;
    private Race? _race;
    private DispatcherTimer? _gamesTimer;
    internal bool IsChasing => _chase is not null;
    internal bool IsRacing => _race is not null;

    internal void ToggleChase(TreatKind kind)
    {
        if (_chase is not null)
        {
            StopChase();
            return;
        }
        if (_race is not null || !CanPlayDesktopGames || !_settings.FreeModeEnabled ||
            !NativeMethods.GetCursorPos(out _))
        {
            _mainInterface?.SetChaseStatus("請先開啟自由模式並切換到日常情境。");
            return;
        }
        var view = new DesktopPropWindow(kind);
        long now = Stopwatch.GetTimestamp();
        var chase = new Chase(view, now) { EscapeDown = NativeMethods.GetAsyncKeyState(0x1B) < 0 };
        _chase = chase;
        ReleaseFurnitureClaims();
        UpdateRoamingActivities(_automationClock.Elapsed);
        _mainInterface?.SetChaseStatus("逗貓棒追逐中，按 Esc 或再次點選以結束。");
        UpdateChase(chase, now);
        if (_chase == chase)
        {
            view.Show();
            UpdateChase(chase, now);
            StartGamesTimer();
        }
    }

    internal bool CanPlayDesktopGames => !_exiting && !_sessionLocked &&
        EffectiveScenario == DesktopScenario.Daily && !_effectiveAvoidance.PassThrough &&
        SystemParameters.ClientAreaAnimation;

    private void UpdateChase(Chase chase, long now)
    {
        bool escape = NativeMethods.GetAsyncKeyState(0x1B) < 0;
        if (!CanPlayDesktopGames || !_settings.FreeModeEnabled || (escape && !chase.EscapeDown) ||
            Stopwatch.GetElapsedTime(chase.Started, now).TotalSeconds >= 60 ||
            !NativeMethods.GetCursorPos(out var cursor))
        {
            StopChase();
            return;
        }
        chase.EscapeDown = escape;
        var screen = Screen.FromPoint(cursor).Bounds;
        chase.View.PlaceBeside(cursor, screen);
        var point = new Point(cursor.X, cursor.Y);
        double seconds = Stopwatch.GetElapsedTime(chase.Started, now).TotalSeconds;
        var current = Pets.ToArray();
        foreach (PetEntry removed in chase.LastReaction.Keys.Where(pet => !current.Contains(pet)).ToArray())
        {
            chase.LastReaction.Remove(removed);
        }
        double chaseSpacing = 0;
        Point? previousTarget = null;
        foreach (PetEntry pet in current)
        {
            PetWindow window = pet.Window;
            if (window.DesktopFeet is not { } feet || !window.IsOnDisplay(screen))
            {
                window.EndDesktopActivity(DesktopActivity.Chase);
                continue;
            }
            if (!window.OwnsActivity(DesktopActivity.Chase) && !window.BeginDesktopActivity(DesktopActivity.Chase))
            {
                continue;
            }
            double halfWidth = window.DesktopArtworkWidth / 2;
            double gap = 12 * window.DesktopDpiScale;
            double distance = chaseSpacing + halfWidth + gap;
            WalkDecision decision = window.ChaseDecision;
            if (decision == WalkDecision.Pause)
            {
                chaseSpacing = distance + halfWidth;
                previousTarget = feet;
                continue;
            }
            if (decision == WalkDecision.Cancel ||
                window.ChaseTarget(point, feet, distance, previousTarget) is not { } target)
            {
                window.EndDesktopActivity(DesktopActivity.Chase);
                continue;
            }
            chaseSpacing = distance + halfWidth;
            previousTarget = target;
            if ((feet - target).Length < 9 * window.DesktopDpiScale)
            {
                window.CancelGoalWalk(DesktopActivity.Chase);
                bool react = seconds >= chase.LastReaction.GetValueOrDefault(pet);
                window.WatchChaseTarget(point, react);
                if (react)
                {
                    chase.LastReaction[pet] = seconds + Random.Shared.Next(3, 7);
                }
            }
            else
            {
                window.RetargetWalk(DesktopActivity.Chase, target);
            }
        }
    }

    internal void StopChase()
    {
        if (_chase is not { } chase)
        {
            return;
        }
        _chase = null;
        foreach (PetEntry pet in _pets)
        {
            pet.Window.EndDesktopActivity(DesktopActivity.Chase);
        }
        chase.View.Dismiss();
        _mainInterface?.SetChaseStatus(string.Empty);
    }

    internal Dictionary<PetEntry, RaceCandidate> MeasureRacePets(string display)
    {
        var candidates = new Dictionary<PetEntry, RaceCandidate>();
        if (IsRacing || !CanPlayDesktopGames)
        {
            return candidates;
        }
        foreach (PetEntry pet in _pets)
        {
            PetWindow window = pet.Window;
            if (window.CanRaceOn(display))
            {
                double scale = window.DesktopDpiScale;
                candidates.Add(pet, new RaceCandidate(window.DesktopArtworkWidth / scale, window.DesktopArtworkHeight / scale));
            }
        }
        return candidates;
    }

    internal string? StartRace(Screen selectedScreen, (PetEntry Pet, string Label)[] entrants)
    {
        Screen? screen = Screen.AllScreens.FirstOrDefault(item => item.DeviceName == selectedScreen.DeviceName);
        if (screen is null)
        {
            return "所選螢幕已中斷連線，請重新選擇。";
        }
        var work = screen.WorkingArea;
        double dpi = DesktopRaceTrack.DisplayScale(work);
        var candidates = MeasureRacePets(screen.DeviceName);
        RacePlan plan = RacePlan.Measure(work, dpi, entrants.Select(entry =>
            candidates.GetValueOrDefault(entry.Pet, new RaceCandidate(0, 0, Eligible: false))).ToArray());
        if (plan.Error is { } error)
        {
            return error;
        }

        StopChase();
        ReleaseFurnitureClaims();
        var motion = new DesktopRace(entrants.Length, plan.DistanceDip, Random.Shared.Next());
        var race = new Race(screen, entrants, motion, plan.Left, work.Top + 12,
            (work.Height - 24.0) / entrants.Length, dpi, Stopwatch.GetTimestamp());
        _race = race;
        UpdateRoamingActivities(_automationClock.Elapsed);
        foreach (var entry in entrants)
        {
            if (!entry.Pet.Window.BeginDesktopActivity(DesktopActivity.Race))
            {
                FinishRace("小人的狀態已變更，賽跑取消。");
                return "小人的狀態已變更，請重新選擇。";
            }
        }
        race.Track = new DesktopRaceTrack(entrants.Select(entry => entry.Label), plan.DistanceDip,
            (work.Height - 24.0) / dpi, (int)Math.Round(plan.Left), work.Top + 12);
        race.Track.Show();
        UpdateRace(race, race.Started);
        StartGamesTimer();
        return null;
    }

    private void UpdateRace(Race race, long now)
    {
        if (!CanPlayDesktopGames || !Screen.AllScreens.Any(screen => screen.DeviceName == race.Screen.DeviceName &&
            screen.WorkingArea == race.WorkingArea && screen.Bounds == race.Bounds))
        {
            FinishRace("桌面狀態已變更，賽跑取消。");
            return;
        }
        if (race.Entrants.Any(entry => !_pets.Contains(entry.Pet) ||
            !entry.Pet.Window.OwnsActivity(DesktopActivity.Race)))
        {
            FinishRace("小人的狀態已變更，賽跑取消。");
            return;
        }
        if (race.Entrants.Any(entry => entry.Pet.Window.HasPendingRacePress))
        {
            race.PausedAt ??= now;
            return;
        }
        if (race.PausedAt is { } paused)
        {
            race.PausedTicks += now - paused;
            race.PausedAt = null;
        }
        double elapsed = Stopwatch.GetElapsedTime(race.Started + race.PausedTicks, now).TotalSeconds - 3;
        for (int lane = 0; lane < race.Entrants.Length; lane++)
        {
            PetEntry pet = race.Entrants[lane].Pet;
            var sample = race.Motion.Sample(lane, elapsed);
            var target = new Point(race.Left + sample.Distance * race.Dpi, race.Top + (lane + 1) * race.LaneHeight);
            if (!pet.Window.SetRacePosition(target, sample.Motion) ||
                Math.Abs(pet.Window.DesktopDpiScale - race.Dpi) > 0.001)
            {
                FinishRace("小人的狀態已變更，賽跑取消。");
                return;
            }
        }
        int[] order = race.Order;
        if (elapsed >= race.Motion.FinishTime(order[^1]))
        {
            string result = string.Join(Environment.NewLine, order.Select((lane, place) =>
                $"{place + 1}. {race.Entrants[lane].Label}"));
            FinishRace($"勝出 · {race.Entrants[order[0]].Label}{Environment.NewLine}{result}");
            return;
        }
        string status = elapsed < 0 ? $"倒數 {(int)Math.Ceiling(-elapsed)}" :
            elapsed < race.Motion.FinishTime(order[0]) ? "比賽進行中" : $"率先過線 · {race.Entrants[order[0]].Label}";
        race.Track?.SetCountdown(status);
        _mainInterface?.SetRaceStatus(status);
    }

    internal void FinishRace(string status = "已取消賽跑。")
    {
        if (_race is not { } race)
        {
            return;
        }
        _race = null;
        race.Track?.Dismiss();
        foreach (var entry in race.Entrants)
        {
            if (_pets.Contains(entry.Pet))
            {
                entry.Pet.Window.EndDesktopActivity(DesktopActivity.Race);
            }
        }
        _mainInterface?.SetRaceStatus(status);
    }

    private void StartGamesTimer()
    {
        if (_gamesTimer is null)
        {
            _gamesTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(33)
            };
            _gamesTimer.Tick += (_, _) =>
            {
                long now = Stopwatch.GetTimestamp();
                if (_chase is { } chase)
                {
                    UpdateChase(chase, now);
                }
                if (_race is { } race)
                {
                    UpdateRace(race, now);
                }
                if (_chase is null && _race is null)
                {
                    _gamesTimer.Stop();
                }
            };
        }
        _gamesTimer.Start();
    }

    private sealed record Chase(DesktopPropWindow View, long Started)
    {
        internal bool EscapeDown { get; set; }
        internal Dictionary<PetEntry, double> LastReaction { get; } = [];
    }

    private sealed record Race(Screen Screen, (PetEntry Pet, string Label)[] Entrants, DesktopRace Motion,
        double Left, double Top, double LaneHeight, double Dpi, long Started)
    {
        internal System.Drawing.Rectangle Bounds { get; } = Screen.Bounds;
        internal System.Drawing.Rectangle WorkingArea { get; } = Screen.WorkingArea;
        internal int[] Order { get; } = Motion.Ranking();
        internal DesktopRaceTrack? Track { get; set; }
        internal long? PausedAt { get; set; }
        internal long PausedTicks { get; set; }
    }
}
