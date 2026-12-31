using System;
using System.Diagnostics;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Int32Rect = System.Windows.Int32Rect;

namespace ArkPet.Windows.Media;

internal sealed class FrameTransition
{
    private readonly WriteableBitmap _bitmap;
    private readonly Int32Rect _bounds;
    private readonly int _stride;
    private readonly byte[] _incomingPixels;
    private readonly byte[] _outgoingPixels;
    private readonly byte[] _blendedPixels;
    private BitmapSource? _incomingFrame;
    private long _started;
    private double _durationSeconds;

    internal FrameTransition(BitmapSource frame)
    {
        // CharacterPack decodes every clip in an outfit at the same canvas size.
        _bounds = new Int32Rect(0, 0, frame.PixelWidth, frame.PixelHeight);
        _stride = frame.PixelWidth * 4;
        int byteCount = _stride * frame.PixelHeight;
        _outgoingPixels = new byte[byteCount];
        _incomingPixels = new byte[byteCount];
        _blendedPixels = new byte[byteCount];
        _bitmap = new WriteableBitmap(frame.PixelWidth, frame.PixelHeight, frame.DpiX, frame.DpiY,
            PixelFormats.Pbgra32, null);
    }

    internal bool IsActive => _durationSeconds > 0;

    internal void Begin(BitmapSource outgoing, long now, double durationSeconds)
    {
        if (ReferenceEquals(outgoing, _bitmap))
        {
            // An interruption starts from the last blended pose on screen.
            Array.Copy(_blendedPixels, _outgoingPixels, _blendedPixels.Length);
        }
        else
        {
            CopyPixels(outgoing, _outgoingPixels);
        }

        _incomingFrame = null;
        _started = now;
        _durationSeconds = durationSeconds;
    }

    internal BitmapSource Blend(BitmapSource incoming, long now)
    {
        double progress = Stopwatch.GetElapsedTime(_started, now).TotalSeconds / _durationSeconds;
        if (progress >= 1)
        {
            _durationSeconds = 0;
            _incomingFrame = null;
            return incoming;
        }

        if (!ReferenceEquals(incoming, _incomingFrame))
        {
            CopyPixels(incoming, _incomingPixels);
            _incomingFrame = incoming;
        }

        double eased = progress * progress * (3 - 2 * progress);
        int incomingWeight = (int)Math.Round(eased * 256);
        BlendPixels(_outgoingPixels, _incomingPixels, _blendedPixels, incomingWeight);

        _bitmap.WritePixels(_bounds, _blendedPixels, _stride, 0);
        return _bitmap;
    }

    internal static void BlendPixels(ReadOnlySpan<byte> outgoing, ReadOnlySpan<byte> incoming,
        Span<byte> destination, int incomingWeight)
    {
        int outgoingWeight = 256 - incomingWeight;
        int index = 0;
        if (Vector.IsHardwareAccelerated)
        {
            // Weights sum to 256, so each premultiplied channel including alpha fits in 16 bits after rounding.
            var fromWeight = new Vector<ushort>((ushort)outgoingWeight);
            var toWeight = new Vector<ushort>((ushort)incomingWeight);
            var rounding = new Vector<ushort>(128);
            for (; index <= destination.Length - Vector<byte>.Count; index += Vector<byte>.Count)
            {
                Vector.Widen(new Vector<byte>(outgoing[index..]), out var fromLow, out var fromHigh);
                Vector.Widen(new Vector<byte>(incoming[index..]), out var toLow, out var toHigh);
                var low = (fromLow * fromWeight + toLow * toWeight + rounding) >> 8;
                var high = (fromHigh * fromWeight + toHigh * toWeight + rounding) >> 8;
                Vector.Narrow(low, high).CopyTo(destination[index..]);
            }
        }

        for (; index < destination.Length; index++)
        {
            int sum = outgoing[index] * outgoingWeight + incoming[index] * incomingWeight;
            destination[index] = (byte)((sum + 128) >> 8);
        }
    }

    private void CopyPixels(BitmapSource frame, byte[] destination)
    {
        if (frame.Format != PixelFormats.Pbgra32)
        {
            frame = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
        }

        frame.CopyPixels(destination, _stride, 0);
    }
}
