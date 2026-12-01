using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ArkPet.Windows.Media;

namespace ArkPet.Windows.Desktop;

public partial class PortalEffect : UserControl
{
    private const double OpeningSeconds = 0.16;
    private const double HoldSeconds = 0.70;
    private const double ClosingSeconds = 0.20;
    internal const double PhaseSeconds = OpeningSeconds + HoldSeconds + ClosingSeconds;
    private const double PetFadeSeconds = 0.22;
    private static readonly KeySpline Fade = new(0.23, 1, 0.32, 1);

    public PortalEffect() => InitializeComponent();

    internal void SetArtwork(PortalArtwork? artwork, bool arriving)
    {
        PortalTile? tile = arriving ? artwork?.Arrival : artwork?.Departure;
        Model.Source = tile?.Model;
        Light.Source = tile?.Light;
        FallbackFrame.Stroke = (Brush)Resources[arriving ? "RedEdge" : "BlueEdge"];
        FallbackFrame.Visibility = tile is null ? Visibility.Visible : Visibility.Collapsed;
    }

    internal static (double Door, double Pet) Sample(double seconds, bool arriving)
    {
        double door = seconds < OpeningSeconds
            ? FadeProgress(seconds, OpeningSeconds)
            : 1 - FadeProgress(seconds - (OpeningSeconds + HoldSeconds), ClosingSeconds);
        double petFade = FadeProgress(seconds - 0.30, PetFadeSeconds);
        return (door, arriving ? petFade : 1 - petFade);
    }

    private static double FadeProgress(double seconds, double duration) =>
        Fade.GetSplineProgress(Math.Clamp(seconds / duration, 0, 1));
}
