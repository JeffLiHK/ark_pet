using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Screen = System.Windows.Forms.Screen;

namespace ArkPet.Windows.Desktop;

public partial class PetWindow
{
    private static readonly Dictionary<PetWindow, string> BottomSubtitles = new();
    private static long _newestSubtitleOrder;

    private string? _currentVoiceSubtitle;
    private long _voiceSubtitleOrder;
    private string? _activityBubbleText;
    private long _activityBubbleToken;
    private DispatcherTimer? _activityBubbleTimer;
    private bool _subtitleAtBottom;
    private bool _subtitleRefreshQueued;

    internal long ShowActivityBubble(string text, TimeSpan duration)
    {
        if (!IsVisible || _scenario != DesktopScenario.Daily || string.IsNullOrWhiteSpace(text) || duration <= TimeSpan.Zero)
        {
            return 0;
        }

        if (_activityBubbleTimer is null)
        {
            _activityBubbleTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            _activityBubbleTimer.Tick += (_, _) => ClearActivityBubble(_activityBubbleToken);
        }

        _activityBubbleText = text;
        long token = ++_activityBubbleToken;
        _activityBubbleTimer.Stop();
        _activityBubbleTimer.Interval = duration;
        _activityBubbleTimer.Start();
        RefreshSubtitleRouting();
        return token;
    }

    internal void ClearActivityBubble(long token)
    {
        if (_activityBubbleText is null || token != _activityBubbleToken)
        {
            return;
        }

        _activityBubbleTimer?.Stop();
        _activityBubbleText = null;
        RefreshSubtitleRouting();
    }

    private void ApplySubtitleAppearance()
    {
        VoiceSubtitle.ApplyAppearance(Settings.SubtitleTheme, Settings.SubtitleFontFamily, Settings.SubtitleSize, Settings.SubtitleLanguage);
        RefreshSubtitleRouting();
    }

    private void SetVoiceSubtitle(string? subtitle)
    {
        _currentVoiceSubtitle = IsVisible && Settings.SubtitleLanguage != PetSettings.SubtitlesOff &&
            !string.IsNullOrWhiteSpace(subtitle) ? subtitle : null;
        if (_currentVoiceSubtitle is not null)
        {
            _voiceSubtitleOrder = ++_newestSubtitleOrder;
        }

        RefreshSubtitleRouting();
    }

    private void RefreshSubtitleRouting()
    {
        string? currentScreen = IsVisible && _currentVoiceSubtitle is not null &&
            Settings.SubtitlePosition == PetSettings.BottomSubtitlePosition && _handle != IntPtr.Zero
            ? Screen.FromHandle(_handle).DeviceName
            : null;

        BottomSubtitles.Remove(this, out string? previousScreen);
        if (currentScreen is not null)
        {
            BottomSubtitles.Add(this, currentScreen);
        }

        if (previousScreen is not null && previousScreen != currentScreen)
        {
            RefreshScreenSubtitles(previousScreen);
        }

        if (currentScreen is not null)
        {
            RefreshScreenSubtitles(currentScreen);
        }
        else
        {
            ShowCurrentBubble(useBottom: false, showVoice: true);
        }
    }

    private static void RefreshScreenSubtitles(string screen)
    {
        PetWindow? newest = null;
        foreach ((PetWindow pet, string target) in BottomSubtitles)
        {
            if (target == screen && (newest is null || pet._voiceSubtitleOrder > newest._voiceSubtitleOrder))
            {
                newest = pet;
            }
        }

        foreach ((PetWindow pet, string target) in BottomSubtitles)
        {
            if (target == screen && pet != newest)
            {
                pet.ShowCurrentBubble(useBottom: true, showVoice: false);
            }
        }
        newest?.ShowCurrentBubble(useBottom: true, showVoice: true);
    }

    private void ShowCurrentBubble(bool useBottom, bool showVoice)
    {
        string? text = _currentVoiceSubtitle is not null
            ? showVoice ? _currentVoiceSubtitle : null
            : _activityBubbleText;
        _subtitleAtBottom = useBottom && _currentVoiceSubtitle is not null;
        VoiceSubtitle.Text = text ?? string.Empty;
        if (!IsVisible || text is null)
        {
            VoiceBubble.IsOpen = false;
            return;
        }

        if (VoiceBubble.IsOpen)
        {
            // Changes to the offset prompt WPF to recalculate the popup's position.
            VoiceBubble.HorizontalOffset = 1;
            VoiceBubble.HorizontalOffset = 0;
        }
        else
        {
            VoiceBubble.IsOpen = true;
        }
    }

    private void RepositionVoiceBubble()
    {
        if (_subtitleRefreshQueued || (_currentVoiceSubtitle is null && _activityBubbleText is null))
        {
            return;
        }

        _subtitleRefreshQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            _subtitleRefreshQueued = false;
            RefreshSubtitleRouting();
        }, DispatcherPriority.Loaded);
    }

    private void ConfigureVoiceBubble(object? sender, EventArgs e)
    {
        if (PresentationSource.FromVisual(VoiceSubtitle) is HwndSource source)
        {
            NativeMethods.SetPassivePopup(source.Handle, Topmost);
        }
    }

    private CustomPopupPlacement[] PlaceVoiceBubble(Size bubbleSize, Size targetSize, Point offset)
    {
        if (_subtitleAtBottom && _handle != IntPtr.Zero && PresentationSource.FromVisual(ArtworkCanvas) is not null)
        {
            Screen screen = Screen.FromHandle(_handle);
            var area = NativeMethods.GetWorkingArea(screen.Bounds.Location) ?? screen.WorkingArea;
            DpiScale dpi = VisualTreeHelper.GetDpi(ArtworkCanvas);
            Point origin = ArtworkCanvas.PointToScreen(new Point());
            double x = (area.Left + (area.Width - bubbleSize.Width * dpi.DpiScaleX) / 2 - origin.X) / dpi.DpiScaleX;
            double y = (area.Bottom - origin.Y) / dpi.DpiScaleY - bubbleSize.Height - 12;
            return [new(new Point(x, y), PopupPrimaryAxis.Horizontal)];
        }

        const double gap = 6;
        double centeredX = (targetSize.Width - bubbleSize.Width) / 2;
        return
        [
            new(new Point(centeredX, -bubbleSize.Height - gap), PopupPrimaryAxis.Horizontal),
            new(new Point(centeredX, targetSize.Height + gap), PopupPrimaryAxis.Horizontal)
        ];
    }
}
