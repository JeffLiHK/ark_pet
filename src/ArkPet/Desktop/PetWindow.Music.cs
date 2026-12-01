using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ArkPet.Windows.Desktop;

public partial class PetWindow
{
    private static readonly DoubleAnimationUsingKeyFrames MusicNod = CreateMusicNod();
    private static readonly TimeSpan SparkleInterval = TimeSpan.FromMilliseconds(420);
    private TimeSpan _nextMusicSparkle;
    private bool _musicFadingOut;
    private Point _placedMusicHead;

    internal bool IsVoicePlaying => _voice.IsPlaying;

    internal void UpdateMusicRhythm(double level, bool beat, bool animate, TimeSpan now)
    {
        if (!IsVisible || !HasOutfit || _scenario != DesktopScenario.Daily || _press is not null ||
            HasScreenEdgeActivity || ContextMenu.IsOpen || _activityBubbleText is not null)
        {
            ClearMusicRhythm();
            return;
        }

        bool opening = !MusicPopup.IsOpen;
        MusicEffect.Observe(level, animate);
        if (opening || _musicFadingOut)
        {
            _musicFadingOut = false;
            MusicPopup.IsOpen = true;
            MusicEffect.BeginAnimation(OpacityProperty, CreateMusicFade(1));
        }
        else if (_placedMusicHead != GetMusicHead())
        {
            RepositionMusicPopup();
        }

        if (!animate)
        {
            ResetMusicNod();
            return;
        }

        if ((opening || beat) && now >= _nextMusicSparkle)
        {
            _nextMusicSparkle = now + SparkleInterval;
            MusicEffect.Burst();
        }
        if (beat && !IsStacked)
        {
            MusicOffset.BeginAnimation(TranslateTransform.YProperty, MusicNod);
        }
    }

    internal void FadeMusicRhythm()
    {
        if (!MusicPopup.IsOpen || _musicFadingOut)
        {
            return;
        }

        _musicFadingOut = true;
        var fade = CreateMusicFade(0);
        fade.Completed += (_, _) =>
        {
            if (_musicFadingOut)
            {
                ClearMusicRhythm();
            }
        };
        MusicEffect.BeginAnimation(OpacityProperty, fade);
    }

    internal void ClearMusicRhythm()
    {
        if (!MusicPopup.IsOpen)
        {
            return;
        }

        _musicFadingOut = false;
        _nextMusicSparkle = TimeSpan.Zero;
        MusicPopup.IsOpen = false;
        MusicEffect.BeginAnimation(OpacityProperty, null);
        MusicEffect.Reset();
        ResetMusicNod();
    }

    private void ResetMusicNod()
    {
        if (MusicOffset.HasAnimatedProperties)
        {
            MusicOffset.BeginAnimation(TranslateTransform.YProperty, null);
        }
    }

    private void RepositionMusicPopup()
    {
        if (MusicPopup.IsOpen)
        {
            // Changing an offset tells WPF to run the custom placement again as the pet moves.
            MusicPopup.HorizontalOffset = 1;
            MusicPopup.HorizontalOffset = 0;
        }
    }

    private void ConfigureMusicPopup(object? sender, EventArgs e)
    {
        if (PresentationSource.FromVisual(MusicEffect) is HwndSource source)
        {
            NativeMethods.SetPassivePopup(source.Handle, Topmost);
        }
    }

    private CustomPopupPlacement[] PlaceMusicPopup(Size effectSize, Size targetSize, Point offset)
    {
        const double gap = 5;
        _placedMusicHead = GetMusicHead();
        double center = _placedMusicHead.X * targetSize.Width;
        double head = _placedMusicHead.Y * targetSize.Height;
        double artworkLeft = IsFlipped ? 1 - _artworkBounds.Right : _artworkBounds.Left;
        double sideY = head + 24 - effectSize.Height;
        return
        [
            new(new Point(center - effectSize.Width / 2, head - effectSize.Height - gap), PopupPrimaryAxis.Horizontal),
            new(new Point((artworkLeft + _artworkBounds.Width) * targetSize.Width + gap, sideY), PopupPrimaryAxis.Vertical),
            new(new Point(artworkLeft * targetSize.Width - effectSize.Width - gap, sideY), PopupPrimaryAxis.Vertical)
        ];
    }

    private Point GetMusicHead()
    {
        Point head = _player.HeadTop ??
            new Point(_artworkBounds.Left + _artworkBounds.Width / 2, _artworkBounds.Top);
        return IsFlipped ? new Point(1 - head.X, head.Y) : head;
    }

    private static DoubleAnimationUsingKeyFrames CreateMusicFade(double opacity) => new()
    {
        KeyFrames = { MusicKeyFrame(opacity, 200) }
    };

    private static DoubleAnimationUsingKeyFrames CreateMusicNod()
    {
        var nod = new DoubleAnimationUsingKeyFrames
        {
            FillBehavior = FillBehavior.Stop,
            KeyFrames = { MusicKeyFrame(-2, 65), MusicKeyFrame(0, 220) }
        };
        nod.Freeze();
        return nod;
    }

    private static SplineDoubleKeyFrame MusicKeyFrame(double value, int milliseconds) =>
        new(value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(milliseconds)), new KeySpline(0.23, 1, 0.32, 1));
}
