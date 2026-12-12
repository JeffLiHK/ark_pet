using System;

namespace ArkPet.Windows.Media;

internal readonly record struct FrameSampling(int FrameCount, int SourceFps, int OutputFps)
{
    private const double PresentationToleranceFrames = 0.125;

    internal FrameSampling(FrameClip clip, int outputFps) : this(clip.Frames.Length, clip.Fps, outputFps)
    {
    }

    private int PlaybackRate => Math.Min(OutputFps, SourceFps);
    internal int DesktopStep => SourceFps / PlaybackRate;

    // A small tolerance absorbs timestamp jitter without advancing at the midpoint on a 120 Hz display.
    internal long DesktopSourceFrame(TimeSpan elapsed) =>
        (long)Math.Floor(elapsed.TotalSeconds * SourceFps + PresentationToleranceFrames);

    // Each desktop loop starts on frame zero, even at half rate with an odd number of frames.
    // A completed interaction hands control back to the live pose.
    internal int? DesktopFrame(long elapsedSourceFrames, bool playOnce)
    {
        if (playOnce && elapsedSourceFrames >= FrameCount)
        {
            return null;
        }
        int phase = (int)(elapsedSourceFrames % FrameCount);
        int displayed = phase * PlaybackRate / SourceFps;
        return displayed * SourceFps / PlaybackRate;
    }

    // Preview follows elapsed time. Encoders already supply an exact output frame number.
    internal int PreviewFrame(double seconds, bool holdLast) =>
        ContinuousFrame(Math.Floor(seconds * OutputFps) / OutputFps * SourceFps, holdLast);

    internal int VideoFrame(int index, bool holdLast) =>
        ContinuousFrame((long)index * SourceFps / OutputFps, holdLast);

    private int ContinuousFrame(double frame, bool holdLast) =>
        (int)(holdLast ? Math.Min(frame, FrameCount - 1) : frame % FrameCount);
}
