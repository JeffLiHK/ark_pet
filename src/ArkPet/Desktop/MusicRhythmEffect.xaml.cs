using System;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ArkPet.Windows.Desktop;

internal partial class MusicRhythmEffect : UserControl
{
    private static readonly double[] BarWeights = [0.54, 0.78, 1, 0.84, 0.61];
    private const double RestingBarHeight = 0.22;
    private readonly double[] _recentLevels = new double[BarWeights.Length];
    private readonly ScaleTransform[] _bars;
    private readonly Storyboard _sparkles;
    private TimeSpan? _lastFrame;
    private bool _animate;
    private bool _rendering;
    private bool _hasSparkleClock;

    public MusicRhythmEffect()
    {
        InitializeComponent();
        _bars = [FirstBar, SecondBar, CenterBar, FourthBar, FifthBar];
        _sparkles = (Storyboard)Resources["SparkleBurst"];
        IsVisibleChanged += (_, _) => UpdateRendering();
        SetStillBars();
    }

    internal void Observe(double level, bool animate)
    {
        if (animate)
        {
            Array.Copy(_recentLevels, 0, _recentLevels, 1, _recentLevels.Length - 1);
            _recentLevels[0] = level;
        }
        else if (_animate)
        {
            StopSparkles();
            Array.Clear(_recentLevels);
            SetStillBars();
        }
        _animate = animate;
        UpdateRendering();
    }

    internal void Burst()
    {
        _sparkles.Begin(this, HandoffBehavior.SnapshotAndReplace, isControllable: true);
        _hasSparkleClock = true;
    }

    internal void Reset()
    {
        _animate = false;
        UpdateRendering();
        StopSparkles();
        Array.Clear(_recentLevels);
        SetStillBars();
    }

    private void SetStillBars()
    {
        for (int index = 0; index < _bars.Length; index++)
        {
            _bars[index].ScaleY = 0.68 * BarWeights[index];
        }
    }

    private void StopSparkles()
    {
        if (_hasSparkleClock)
        {
            _sparkles.Remove(this);
            _hasSparkleClock = false;
        }
    }

    private void UpdateRendering()
    {
        bool shouldRender = _animate && IsVisible;
        if (_rendering == shouldRender)
        {
            return;
        }

        _rendering = shouldRender;
        if (shouldRender)
        {
            CompositionTarget.Rendering += RenderWave;
        }
        else
        {
            CompositionTarget.Rendering -= RenderWave;
            _lastFrame = null;
        }
    }

    private void RenderWave(object? sender, EventArgs args)
    {
        TimeSpan now = ((RenderingEventArgs)args).RenderingTime;
        double seconds = _lastFrame is { } last ? (now - last).TotalSeconds : 0;
        _lastFrame = now;
        if (seconds <= 0)
        {
            return;
        }

        // The latest peaks move across the wave as new readings arrive.
        double blend = 1 - Math.Exp(-seconds / 0.075);
        for (int index = 0; index < _bars.Length; index++)
        {
            ScaleTransform bar = _bars[index];
            double target = BarWeights[index] * (RestingBarHeight + (1 - RestingBarHeight) * _recentLevels[index]);
            double difference = target - bar.ScaleY;
            if (Math.Abs(difference) > 0.002)
            {
                bar.ScaleY += difference * blend;
            }
        }
    }
}
