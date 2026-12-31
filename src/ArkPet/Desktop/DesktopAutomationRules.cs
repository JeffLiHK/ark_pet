using System;
using System.Drawing;

namespace ArkPet.Windows.Desktop;

internal enum AvoidanceAction { Off, Hide, Focus, PassThrough }

internal readonly record struct PetVisibility(bool HasOutfit, bool WantsVisible, bool ScenarioHidden, bool PinHidesPet)
{
    internal bool IsShown => HasOutfit && WantsVisible && !ScenarioHidden && !PinHidesPet;
    internal string Status => this switch
    {
        { HasOutfit: false } => "尚未載入造型",
        { WantsVisible: false } => "已隱藏",
        { ScenarioHidden: true } => "情境已隱藏",
        { PinHidesPet: true } => "隨釘選視窗隱藏",
        _ => "顯示中"
    };
}

internal readonly record struct DesktopAvoidance(DesktopScenario Scenario, bool PassThrough)
{
    internal static DesktopAvoidance Combine(DesktopScenario manual, AvoidanceAction fullScreen, AvoidanceAction microphone)
    {
        bool hidden = manual == DesktopScenario.Hidden || fullScreen == AvoidanceAction.Hide || microphone == AvoidanceAction.Hide;
        bool focus = manual == DesktopScenario.Focus || fullScreen == AvoidanceAction.Focus || microphone == AvoidanceAction.Focus;
        return new(hidden ? DesktopScenario.Hidden : focus ? DesktopScenario.Focus : DesktopScenario.Daily,
            fullScreen == AvoidanceAction.PassThrough || microphone == AvoidanceAction.PassThrough);
    }
}

internal static class FullScreenRules
{
    internal static bool CoversDisplay(Rectangle window, Rectangle display, Rectangle workingArea, bool maximizedWithCaption) =>
        Matches(window, display) && !(maximizedWithCaption && Matches(window, workingArea));

    private static bool Matches(Rectangle first, Rectangle second) =>
        first.Width > 0 && first.Height > 0 && second.Width > 0 && second.Height > 0 &&
        Math.Abs((long)first.Left - second.Left) <= 2 && Math.Abs((long)first.Top - second.Top) <= 2 &&
        Math.Abs((long)first.Right - second.Right) <= 2 && Math.Abs((long)first.Bottom - second.Bottom) <= 2;
}

internal sealed class AvoidanceSignal
{
    private TimeSpan? _pendingSince;
    internal bool Active { get; private set; }

    internal void Observe(bool present, TimeSpan now)
    {
        if (present == Active)
        {
            _pendingSince = null;
            return;
        }

        _pendingSince ??= now;
        if (now - _pendingSince.Value >= TimeSpan.FromSeconds(present ? 1 : 3))
        {
            Active = present;
            _pendingSince = null;
        }
    }

    internal void Reset()
    {
        Active = false;
        _pendingSince = null;
    }
}

internal sealed class AudioRhythmFilter
{
    private const float AudiblePeak = 0.025f;
    private const float QuietPeak = 0.012f;
    private const float FullVisualPeak = 0.6f;
    private TimeSpan? _audibleSince;
    private TimeSpan _lastAudible;
    private TimeSpan _lastBeat;
    private float _level;
    private float _average;
    internal bool Active { get; private set; }
    internal double VisualLevel => Math.Sqrt(Math.Clamp((_level - QuietPeak) / (FullVisualPeak - QuietPeak), 0, 1));

    internal bool Observe(float peak, TimeSpan now)
    {
        _level += (Math.Clamp(peak, 0, 1) - _level) * 0.45f;
        _average += (_level - _average) * 0.12f;
        if (_level >= (Active ? QuietPeak : AudiblePeak))
        {
            _audibleSince ??= now;
            _lastAudible = now;
            Active |= now - _audibleSince.Value >= TimeSpan.FromMilliseconds(350);
        }
        else if (!Active || now - _lastAudible >= TimeSpan.FromMilliseconds(900))
        {
            Active = false;
            _audibleSince = null;
        }

        bool beat = Active && _level >= Math.Max(AudiblePeak * 2, _average * 1.4f) &&
            now - _lastBeat >= TimeSpan.FromMilliseconds(250);
        if (beat)
        {
            _lastBeat = now;
        }
        return beat;
    }

    internal void Reset()
    {
        Active = false;
        _audibleSince = null;
        _lastAudible = TimeSpan.Zero;
        _lastBeat = TimeSpan.Zero;
        _level = 0;
        _average = 0;
    }
}
