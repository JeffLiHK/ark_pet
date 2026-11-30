using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace ArkPet.Windows.Media;

internal static class PhotoMp4Encoder
{
    private const int Width = PhotoComposition.Width;
    private const int Height = PhotoComposition.Height;
    private const int LumaLength = Width * Height;
    private const int TicksPerSecond = 10_000_000;
    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid Video = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid H264 = new("34363248-0000-0010-8000-00aa00389b71");
    private static readonly Guid Nv12 = new("3231564e-0000-0010-8000-00aa00389b71");
    private static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid PixelAspectRatio = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    private static readonly Guid InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static readonly Guid AverageBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    private static readonly Guid YuvMatrix = new("3e23d450-2c75-4d25-a00e-b91670d12327");
    private static readonly Guid NominalRange = new("c21b8ee5-b956-4071-8daf-325edf5cab11");
    private static readonly Guid Primaries = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935");
    private static readonly Guid TransferFunction = new("5fb0fce9-be5c-4935-a811-ec838f8eed93");

    internal static void Encode(string path, Func<int, byte[]> render, int fps, int frameCount, IProgress<int>? progress,
        CancellationToken token)
    {
        Check(MFStartup(0x00020070, 0));
        IMFSinkWriter? writer = null;
        IMFMediaType? output = null;
        IMFMediaType? input = null;
        try
        {
            Check(MFCreateSinkWriterFromURL(path, 0, 0, out writer));
            Check(MFCreateMediaType(out output));
            SetVideoType(output, H264, fps);
            Check(((IMFAttributes)output).SetUInt32(AverageBitrate, 6_000_000));
            Check(writer.AddStream(output, out int stream));

            Check(MFCreateMediaType(out input));
            SetVideoType(input, Nv12, fps);
            Check(writer.SetInputMediaType(stream, input, 0));
            Check(writer.BeginWriting());

            byte[] nv12 = new byte[LumaLength * 3 / 2];
            for (int frame = 0; frame < frameCount; frame++)
            {
                token.ThrowIfCancellationRequested();
                ConvertToNv12(render(frame), nv12);
                long time = (long)frame * TicksPerSecond / fps;
                long nextTime = (long)(frame + 1) * TicksPerSecond / fps;
                WriteFrame(writer, stream, nv12, time, nextTime - time);
                progress?.Report(99 * (frame + 1) / frameCount);
            }
            token.ThrowIfCancellationRequested();
            Check(writer.FinalizeWriting());
        }
        finally
        {
            Release(input);
            Release(output);
            Release(writer);
            _ = MFShutdown();
        }
    }

    private static void SetVideoType(IMFMediaType mediaType, Guid subtype, int fps)
    {
        var attributes = (IMFAttributes)mediaType;
        Check(attributes.SetGuid(MajorType, Video));
        Check(attributes.SetGuid(Subtype, subtype));
        Check(attributes.SetUInt64(FrameSize, PackRatio(Width, Height)));
        Check(attributes.SetUInt64(FrameRate, PackRatio(fps, 1)));
        Check(attributes.SetUInt64(PixelAspectRatio, PackRatio(1, 1)));
        Check(attributes.SetUInt32(InterlaceMode, 2)); // Progressive
        Check(attributes.SetUInt32(YuvMatrix, 1)); // BT.709
        Check(attributes.SetUInt32(NominalRange, 2)); // Studio range (16–235)
        Check(attributes.SetUInt32(Primaries, 2)); // BT.709
        Check(attributes.SetUInt32(TransferFunction, 5)); // BT.709
    }

    private static ulong PackRatio(int high, int low) => ((ulong)(uint)high << 32) | (uint)low;

    private static void WriteFrame(IMFSinkWriter writer, int stream, byte[] pixels, long time, long duration)
    {
        IMFMediaBuffer? buffer = null;
        IMFSample? sample = null;
        try
        {
            Check(MFCreateMemoryBuffer(pixels.Length, out buffer));
            Check(buffer.Lock(out nint data, 0, 0));
            try
            {
                Marshal.Copy(pixels, 0, data, pixels.Length);
            }
            finally
            {
                Check(buffer.Unlock());
            }
            Check(buffer.SetCurrentLength(pixels.Length));
            Check(MFCreateSample(out sample));
            Check(sample.AddBuffer(buffer));
            Check(sample.SetSampleTime(time));
            Check(sample.SetSampleDuration(duration));
            Check(writer.WriteSample(stream, sample));
        }
        finally
        {
            Release(sample);
            Release(buffer);
        }
    }

    private static void ConvertToNv12(byte[] source, byte[] target)
    {
        // BT.709 studio-range Y per pixel, then average each 2×2 block for interleaved Cb and Cr.
        int chroma = LumaLength;
        for (int y = 0; y < Height; y += 2)
        {
            for (int x = 0; x < Width; x += 2)
            {
                int pixel = y * Width + x;
                PlainRgb first = CopyLuma(source, target, pixel);
                PlainRgb second = CopyLuma(source, target, pixel + 1);
                PlainRgb third = CopyLuma(source, target, pixel + Width);
                PlainRgb fourth = CopyLuma(source, target, pixel + Width + 1);
                int b = first.B + second.B + third.B + fourth.B;
                int g = first.G + second.G + third.G + fourth.G;
                int r = first.R + second.R + third.R + fourth.R;
                target[chroma++] = (byte)(128 + ((450 * b - 347 * g - 103 * r + 2048) >> 12));
                target[chroma++] = (byte)(128 + ((450 * r - 409 * g - 41 * b + 2048) >> 12));
            }
        }
    }

    private static PlainRgb CopyLuma(byte[] source, byte[] target, int pixel)
    {
        int index = pixel * 4;
        int b = source[index];
        int g = source[index + 1];
        int r = source[index + 2];
        target[pixel] = (byte)(16 + ((63 * b + 629 * g + 187 * r + 512) >> 10));
        return new PlainRgb(r, g, b);
    }

    private readonly record struct PlainRgb(int R, int G, int B);

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    private static void Release(object? item)
    {
        if (item is not null)
        {
            _ = Marshal.ReleaseComObject(item);
        }
    }

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(int version, int flags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFShutdown();

    [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int MFCreateSinkWriterFromURL(string url, nint byteStream, nint attributes, out IMFSinkWriter writer);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMediaType(out IMFMediaType mediaType);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMemoryBuffer(int size, out IMFMediaBuffer buffer);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateSample(out IMFSample sample);

    // Declare the used methods in SDK vtable order. Unused methods precede the slots we call.
    [ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSinkWriter
    {
        [PreserveSig] int AddStream(IMFMediaType mediaType, out int stream);
        [PreserveSig] int SetInputMediaType(int stream, IMFMediaType mediaType, nint parameters);
        [PreserveSig] int BeginWriting();
        [PreserveSig] int WriteSample(int stream, IMFSample sample);
        void SendStreamTick();
        void PlaceMarker();
        void NotifyEndOfSegment();
        void Flush();
        [PreserveSig] int FinalizeWriting();
    }

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaType;

    [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaBuffer
    {
        [PreserveSig] int Lock(out nint data, nint maximumLength, nint currentLength);
        [PreserveSig] int Unlock();
        void GetCurrentLength();
        [PreserveSig] int SetCurrentLength(int length);
    }

    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFAttributes
    {
        void GetItem();
        void GetItemType();
        void CompareItem();
        void Compare();
        void GetUInt32();
        void GetUInt64();
        void GetDouble();
        void GetGuid();
        void GetStringLength();
        void GetString();
        void GetAllocatedString();
        void GetBlobSize();
        void GetBlob();
        void GetAllocatedBlob();
        void GetUnknown();
        void SetItem();
        void DeleteItem();
        void DeleteAllItems();
        [PreserveSig] int SetUInt32(in Guid key, uint value);
        [PreserveSig] int SetUInt64(in Guid key, ulong value);
        void SetDouble();
        [PreserveSig] int SetGuid(in Guid key, in Guid value);
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSample
    {
        void GetItem();
        void GetItemType();
        void CompareItem();
        void Compare();
        void GetUInt32();
        void GetUInt64();
        void GetDouble();
        void GetGuid();
        void GetStringLength();
        void GetString();
        void GetAllocatedString();
        void GetBlobSize();
        void GetBlob();
        void GetAllocatedBlob();
        void GetUnknown();
        void SetItem();
        void DeleteItem();
        void DeleteAllItems();
        void SetUInt32();
        void SetUInt64();
        void SetDouble();
        void SetGuid();
        void SetString();
        void SetBlob();
        void SetUnknown();
        void LockStore();
        void UnlockStore();
        void GetCount();
        void GetItemByIndex();
        void CopyAllItems();
        void GetSampleFlags();
        void SetSampleFlags();
        void GetSampleTime();
        [PreserveSig] int SetSampleTime(long time);
        void GetSampleDuration();
        [PreserveSig] int SetSampleDuration(long duration);
        void GetBufferCount();
        void GetBufferByIndex();
        void ConvertToContiguousBuffer();
        [PreserveSig] int AddBuffer(IMFMediaBuffer buffer);
    }
}
