using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using ArkPet.Windows.Desktop;

namespace ArkPet.Windows;

public partial class App
{
    private static readonly TimeSpan AvoidancePollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan RhythmPollInterval = TimeSpan.FromMilliseconds(40);
    private readonly Stopwatch _automationClock = Stopwatch.StartNew();
    private readonly AvoidanceSignal _fullScreenSignal = new();
    private readonly AvoidanceSignal _microphoneSignal = new();
    private readonly AudioRhythmFilter _rhythm = new();
    private DesktopAvoidance _effectiveAvoidance;
    private DesktopAudioMonitor? _desktopAudio;
    private DispatcherTimer? _desktopAutomation;
    private TimeSpan _nextAvoidancePoll;
    private TimeSpan _nextMusicNote;
    private bool _musicShowing;

    internal DesktopScenario EffectiveScenario => _effectiveAvoidance.Scenario;

    private void ConfigureDesktopAutomation()
    {
        if (!_desktopReady || _exiting)
        {
            return;
        }

        bool watchCapture = _settings.MicrophoneAvoidance != AvoidanceAction.Off;
        bool watchPlayback = _settings.MusicRhythmEnabled;
        bool watchFullScreen = _settings.FullScreenAvoidance != AvoidanceAction.Off;
        bool watchCursor = _settings.AutoYieldEnabled;
        bool watchRoaming = _settings.FreeModeEnabled;
        bool watchBattles = _pets.Any(pet => pet.Window.HasBattleAnimation && pet.Window.BattleEasterEggEnabled);
        if (!watchRoaming)
        {
            UpdateRoamingActivities(_automationClock.Elapsed);
        }
        if (!watchCursor)
        {
            foreach (PetEntry pet in _pets)
            {
                pet.Window.EndAutoYield(restore: true);
            }
        }
        if (_desktopAudio?.WatchCapture != watchCapture || _desktopAudio?.WatchPlayback != watchPlayback)
        {
            _desktopAudio?.Dispose();
            _desktopAudio = watchCapture || watchPlayback ? new DesktopAudioMonitor(watchCapture, watchPlayback) : null;
        }

        if (!watchFullScreen)
        {
            _fullScreenSignal.Reset();
        }
        if (!watchCapture)
        {
            _microphoneSignal.Reset();
        }
        if (!watchPlayback)
        {
            ResetRhythm();
        }

        if (watchCapture || watchPlayback || watchFullScreen || watchCursor || watchRoaming || watchBattles)
        {
            if (_desktopAutomation is null)
            {
                _desktopAutomation = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
                _desktopAutomation.Tick += PollDesktopAutomation;
            }
            _desktopAutomation.Interval = watchPlayback ? RhythmPollInterval :
                watchCursor ? TimeSpan.FromMilliseconds(50) :
                watchRoaming ? TimeSpan.FromMilliseconds(200) : AvoidancePollInterval;
            _desktopAutomation.Start();
        }
        else
        {
            _desktopAutomation?.Stop();
        }

        ApplyDesktopAvoidance();
    }

    private void PollDesktopAutomation(object? sender, EventArgs args)
    {
        TimeSpan now = _automationClock.Elapsed;
        if (now >= _nextAvoidancePoll)
        {
            _nextAvoidancePoll = now + AvoidancePollInterval;
            _fullScreenSignal.Observe(_settings.FullScreenAvoidance != AvoidanceAction.Off &&
                NativeMethods.IsForegroundFullScreen(), now);
            _microphoneSignal.Observe(_settings.MicrophoneAvoidance != AvoidanceAction.Off &&
                _desktopAudio?.CaptureActive == true, now);
            ApplyDesktopAvoidance();
        }

        if (_settings.MusicRhythmEnabled && EffectiveScenario == DesktopScenario.Daily &&
            SystemParameters.ClientAreaAnimation && _pets.Any(pet => pet.Window.IsVisible) &&
            !_pets.Any(pet => pet.Window.IsVoicePlaying) && _mainInterface?.IsVoicePlaying != true)
        {
            UpdateRhythm(now);
        }
        else if (_settings.MusicRhythmEnabled)
        {
            ResetRhythm();
        }
        if (_settings.AutoYieldEnabled && NativeMethods.GetCursorPos(out var cursor))
        {
            long timestamp = Stopwatch.GetTimestamp();
            bool pressed = NativeMethods.GetAsyncKeyState(NativeMethods.LeftButton) < 0 ||
                NativeMethods.GetAsyncKeyState(NativeMethods.RightButton) < 0;
            foreach (PetEntry pet in _pets)
            {
                pet.Window.UpdateAutoYield(new System.Windows.Point(cursor.X, cursor.Y), pressed, timestamp);
            }
        }
        if (_settings.FreeModeEnabled)
        {
            UpdateRoamingActivities(now);
        }
        if (!_sessionLocked)
        {
            foreach (PetEntry pet in _pets)
            {
                pet.Window.UpdateCursorBattle(now);
            }
        }
    }

    private bool ApplyDesktopAvoidance()
    {
        DesktopAvoidance next = DesktopAvoidance.Combine(Scenario,
            _fullScreenSignal.Active ? _settings.FullScreenAvoidance : AvoidanceAction.Off,
            _microphoneSignal.Active ? _settings.MicrophoneAvoidance : AvoidanceAction.Off);
        if (_effectiveAvoidance == next)
        {
            return false;
        }

        _effectiveAvoidance = next;
        if (next.Scenario != DesktopScenario.Daily)
        {
            ResetRhythm();
        }
        foreach (PetEntry pet in _pets)
        {
            pet.Window.SetScenario(next.Scenario, next.PassThrough);
        }
        _mainInterface?.Refresh();
        return true;
    }

    private void UpdateRhythm(TimeSpan now)
    {
        bool beat = _rhythm.Observe(_desktopAudio?.PlaybackPeak ?? 0, now);
        if (!_rhythm.Active)
        {
            if (_musicShowing)
            {
                ResetRhythm();
            }
            return;
        }

        bool showNote = !_musicShowing || now >= _nextMusicNote;
        _musicShowing = true;
        if (showNote)
        {
            _nextMusicNote = now + TimeSpan.FromMilliseconds(1200);
        }
        if (showNote || beat)
        {
            foreach (PetEntry pet in _pets)
            {
                pet.Window.ShowMusicRhythm(showNote, beat);
            }
        }
    }

    private void ResetRhythm()
    {
        _rhythm.Reset();
        if (!_musicShowing)
        {
            return;
        }

        _musicShowing = false;
        foreach (PetEntry pet in _pets)
        {
            pet.Window.ClearMusicRhythm();
        }
    }

    private void StopDesktopAutomation()
    {
        if (_desktopAutomation is { } timer)
        {
            timer.Stop();
            timer.Tick -= PollDesktopAutomation;
            _desktopAutomation = null;
        }

        _desktopAudio?.Dispose();
        _desktopAudio = null;
    }
}
