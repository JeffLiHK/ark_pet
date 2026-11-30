using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ArkPet.Windows.Media;

internal enum PhotoFormat { Png, Gif, WebM, Mp4 }

internal static class PhotoExport
{
    private const int VideoFps = 30;
    private const int GifFps = 15;
    private const int PixelStride = PhotoComposition.Width * 4;
    private static string FfmpegPath => Path.Combine(ProjectStorage.InstallDirectory, "resource", "ffmpeg", "ffmpeg.exe");

    internal static Task ExportAsync(string path, PhotoComposition composition, PhotoFormat format,
        int seconds, Color background, IProgress<int>? progress, CancellationToken token) => RunInSta(() =>
    {
        WriteAtomically(path, format, temporary => Encode(temporary, composition, format, seconds, background,
            progress, token), token);
        progress?.Report(100);
        return true;
    });

    internal static Task<string?> CheckAvailabilityAsync(PhotoFormat format) => RunInSta<string?>(() =>
    {
        if (format == PhotoFormat.Png)
        {
            return null;
        }
        if ((format is PhotoFormat.Gif or PhotoFormat.WebM) && !File.Exists(FfmpegPath))
        {
            return "缺少隨 Windows x64 安裝包提供的 FFmpeg。";
        }

        string path = Path.Combine(Path.GetTempPath(), $"ArkPet-{Guid.NewGuid():N}.{Extension(format)}");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Encode(path, new PhotoComposition([]), format, 0, Colors.White, null, timeout.Token);
            return null;
        }
        catch (Exception error) when (IsExportError(error) || error is OperationCanceledException)
        {
            Trace.TraceWarning("ArkPet photo encoder check: {0}", error);
            return format == PhotoFormat.Mp4
                ? "Windows Media Foundation 的 H.264 編碼器無法使用。"
                : $"FFmpeg 的 {format} 編碼器無法使用。";
        }
        finally
        {
            DeleteTemporary(path);
        }
    });

    internal static string Extension(PhotoFormat format) => format.ToString().ToLowerInvariant();

    internal static bool IsExportError(Exception error) => error is
        IOException or UnauthorizedAccessException or Win32Exception or COMException or
        DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or NotSupportedException;

    private static Task<T> RunInSta<T>(Func<T> action)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.SetResult(action());
            }
            catch (OperationCanceledException error)
            {
                completion.SetCanceled(error.CancellationToken);
            }
            catch (Exception error)
            {
                completion.SetException(error);
            }
        }) { IsBackground = true, Name = "ArkPet photo export" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static void WriteAtomically(string path, PhotoFormat format, Action<string> encode, CancellationToken token)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string temporary = Path.Combine(folder, $".arkpet-{Guid.NewGuid():N}.{Extension(format)}");
        // Reserve the name and catch an unwritable destination before starting the encoder.
        using (File.Open(temporary, FileMode.CreateNew, FileAccess.Write)) { }
        try
        {
            token.ThrowIfCancellationRequested();
            encode(temporary);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            DeleteTemporary(temporary);
        }
    }

    private static void DeleteTemporary(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("ArkPet photo export cleanup: {0}", error);
        }
    }

    private static void Encode(string path, PhotoComposition composition, PhotoFormat format, int seconds,
        Color background, IProgress<int>? progress, CancellationToken token)
    {
        var renderer = new PhotoComposition.Renderer();
        if (format == PhotoFormat.Png)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(renderer.Render(composition)));
            using FileStream stream = File.Create(path);
            encoder.Save(stream);
            return;
        }

        int fps = format == PhotoFormat.Gif ? GifFps : VideoFps;
        int frameCount = Math.Max(1, seconds * fps);
        byte[] pixels = new byte[PhotoComposition.Height * PixelStride];
        byte[] Render(int frame)
        {
            token.ThrowIfCancellationRequested();
            BitmapSource bitmap = renderer.Render(composition, frame, fps, format == PhotoFormat.Mp4 ? background : null);
            if (format is PhotoFormat.Gif or PhotoFormat.WebM)
            {
                // WPF stores premultiplied BGRA. The encoder expects straight alpha.
                bitmap = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            }
            bitmap.CopyPixels(pixels, PixelStride, 0);
            return pixels;
        }

        switch (format)
        {
            case PhotoFormat.Gif:
                EncodeGif(path, Render, frameCount, progress, token);
                break;
            case PhotoFormat.WebM:
                RunFfmpeg([], ["-an", "-c:v", "libvpx", "-pix_fmt", "yuva420p", "-auto-alt-ref", "0",
                    "-threads", "2", "-deadline", "good", "-cpu-used", "4", "-crf", "12", "-b:v", "0",
                    "-f", "webm", path], fps, stream => WriteFrames(stream, Render, frameCount, 0, 1, progress, token), token);
                break;
            case PhotoFormat.Mp4:
                PhotoMp4Encoder.Encode(path, Render, fps, frameCount, progress, token);
                break;
        }
    }

    private static void EncodeGif(string path, Func<int, byte[]> render, int frameCount, IProgress<int>? progress,
        CancellationToken token)
    {
        string palette = Path.Combine(Path.GetDirectoryName(path)!, $".arkpet-palette-{Guid.NewGuid():N}.png");
        try
        {
            byte[] RenderGif(int frame) => LimitGifPalette(render(frame));
            RunFfmpeg([], ["-vf", "palettegen=reserve_transparent=1", "-frames:v", "1", "-threads", "1",
                "-update", "1", palette], GifFps,
                stream => WriteFrames(stream, RenderGif, frameCount, 0, 2, progress, token), token);
            // Read the single-frame palette first so paletteuse can stream the second input.
            RunFfmpeg(["-i", palette], ["-lavfi", "[1:v][0:v]paletteuse=alpha_threshold=128:dither=none",
                "-an", "-loop", "0", "-final_delay", "7", "-f", "gif", path], GifFps,
                stream => WriteFrames(stream, RenderGif, frameCount, 1, 2, progress, token), token);
        }
        finally
        {
            DeleteTemporary(palette);
        }
    }

    private static byte[] LimitGifPalette(byte[] pixels)
    {
        // Bound the palette histogram to 64³ colors and one transparent entry across both passes.
        for (int index = 0; index < pixels.Length; index += 4)
        {
            if (pixels[index + 3] < 128)
            {
                pixels[index] = pixels[index + 1] = pixels[index + 2] = pixels[index + 3] = 0;
            }
            else
            {
                pixels[index] = SixBit(pixels[index]);
                pixels[index + 1] = SixBit(pixels[index + 1]);
                pixels[index + 2] = SixBit(pixels[index + 2]);
                pixels[index + 3] = 255;
            }
        }
        return pixels;
    }

    private static byte SixBit(byte value) => (byte)((value & 0xfc) | (value >> 6));

    private static void WriteFrames(Stream stream, Func<int, byte[]> render, int frameCount, int pass, int passes,
        IProgress<int>? progress, CancellationToken token)
    {
        for (int frame = 0; frame < frameCount; frame++)
        {
            token.ThrowIfCancellationRequested();
            stream.Write(render(frame));
            progress?.Report(99 * (pass * frameCount + frame + 1) / (passes * frameCount));
        }
    }

    private static void RunFfmpeg(string[] beforeInput, string[] output, int fps, Action<Stream> writeFrames,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(FfmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            WorkingDirectory = Path.GetDirectoryName(FfmpegPath)!
        };
        string[] arguments = ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-filter_threads", "1",
            "-filter_complex_threads", "1", .. beforeInput, "-f", "rawvideo", "-pixel_format", "bgra",
            "-video_size", $"{PhotoComposition.Width}x{PhotoComposition.Height}",
            "-framerate", fps.ToString(CultureInfo.InvariantCulture), "-i", "pipe:0", .. output];
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("FFmpeg did not start.");
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        using CancellationTokenRegistration registration = token.Register(() => StopProcess(process));
        try
        {
            try
            {
                using Stream input = process.StandardInput.BaseStream;
                writeFrames(input);
            }
            catch (IOException error)
            {
                token.ThrowIfCancellationRequested();
                // A failed encoder closes the input pipe. Include its diagnostic when available.
                string detail = process.WaitForExit(1000) ? stderr.GetAwaiter().GetResult() : string.Empty;
                throw new IOException($"FFmpeg stopped receiving frames. {detail}", error);
            }
            process.WaitForExit();
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
            {
                throw new IOException($"FFmpeg failed: {stderr.GetAwaiter().GetResult()}");
            }
        }
        finally
        {
            StopProcess(process);
            process.WaitForExit();
        }
    }

    private static void StopProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            Trace.TraceWarning("ArkPet photo encoder termination: {0}", error);
        }
    }
}
