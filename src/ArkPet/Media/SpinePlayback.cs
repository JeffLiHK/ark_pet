using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace ArkPet.Windows.Media;

internal sealed record SpinePlaybackSource(string Directory, SpineFrameCache.SourcePack Definition, string ModelId,
    int Width, int Height, int AnchorX, int AnchorY);

internal sealed class SpinePlayback : IDisposable
{
    private const int BatchSize = 5;
    private const int RefillThreshold = 2 * BatchSize;
    private const int MaximumBufferedFrames = 4 * BatchSize;
    private const int MaximumSlowBatches = 3;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<RenderRequest> _requests = Channel.CreateBounded<RenderRequest>(1);
    private readonly Dictionary<int, BitmapSource> _frames = [];
    private readonly Queue<int> _frameOrder = new();
    private readonly Dictionary<FrameClip, string> _clipNames = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<int> _unavailableSteps = [];
    private readonly Dispatcher _presentation = Dispatcher.CurrentDispatcher;
    private readonly Task _worker;
    private FrameClip? _clip;
    private int _step;
    private volatile bool _ready;
    private bool _pending;
    private bool _playingLive;
    private bool _disposed;
    private int _slowBatches;

    internal SpinePlayback(LoadedOutfit outfit, SpinePlaybackSource source, int size)
    {
        Size = size;
        _clipNames.Add(outfit.Idle, "idle");
        AddClip(outfit.Move, "move");
        AddClip(outfit.Sit, "sit");
        AddClip(outfit.Sleep, "sleep");
        AddClip(outfit.Touch, "touch");
        AddClip(outfit.Attack, "attack");
        AddClip(outfit.Skill, "skill");
        _worker = RunAsync(source, _stop.Token);
    }

    internal int Size { get; }

    internal BitmapSource? GetFrame(FrameClip clip, int index, int step)
    {
        if (_disposed || !_ready || _worker.IsCompleted || clip.Fps != SpineFrameCache.Fps || _unavailableSteps.Contains(step) ||
            !_clipNames.TryGetValue(clip, out string? name))
        {
            return null;
        }

        if (!ReferenceEquals(clip, _clip) || step != _step)
        {
            _clip = clip;
            _step = step;
            _playingLive = false;
            _slowBatches = 0;
            _frames.Clear();
            _frameOrder.Clear();
        }

        int count = clip.Frames.Length;
        int available = 0;
        int candidate = index;
        while (_frames.ContainsKey(candidate))
        {
            available++;
            candidate = NextFrame(candidate, count, step);
            if (available >= RefillThreshold || candidate == index)
            {
                break;
            }
        }

        if (!_pending && available < RefillThreshold && (available == 0 || candidate != index))
        {
            RequestFrames(clip, name, index, candidate, step);
        }

        _playingLive = available > 0 && (_playingLive || available >= BatchSize || candidate == index);
        return _playingLive ? _frames[index] : null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _frames.Clear();
        _frameOrder.Clear();
        _stop.Cancel();
        _requests.Writer.TryComplete();
        _ = DisposeWorkerAsync();
    }

    private async Task DisposeWorkerAsync()
    {
        await _worker.ConfigureAwait(false);
        _stop.Dispose();
    }

    private void AddClip(FrameClip? clip, string name)
    {
        if (clip is not null)
        {
            _clipNames.TryAdd(clip, name);
        }
    }

    private static int NextFrame(int index, int count, int step) =>
        index + step < count ? index + step : 0;

    private void RequestFrames(FrameClip clip, string name, int index, int candidate, int step)
    {
        int count = clip.Frames.Length;
        if (candidate == index)
        {
            // Give a cold renderer a few display intervals to prepare the first usable batch.
            for (int offset = 0; offset < RefillThreshold; offset++)
            {
                candidate = NextFrame(candidate, count, step);
            }
        }

        var indices = new List<int>(BatchSize);
        int first = candidate;
        for (int offset = 0; offset < BatchSize; offset++)
        {
            if (!_frames.ContainsKey(candidate))
            {
                indices.Add(candidate);
            }
            candidate = NextFrame(candidate, count, step);
            if (candidate == first)
            {
                break;
            }
        }

        if (indices.Count > 0)
        {
            _pending = _requests.Writer.TryWrite(new RenderRequest(clip, name, step, indices, Stopwatch.GetTimestamp()));
        }
    }

    private async Task RunAsync(SpinePlaybackSource source, CancellationToken token)
    {
        try
        {
            await SpineFrameCache.RunOnRendererThreadAsync(async () =>
            {
                using var startup = CancellationTokenSource.CreateLinkedTokenSource(token);
                startup.CancelAfter(TimeSpan.FromSeconds(20));
                await SpineFrameCache.WithRendererAsync(useGpu: true, async (environment, webView, renderToken) =>
                {
                    Dictionary<string, int> counts = await LoadAsync(source, webView, renderToken);
                    using CoreWebView2SharedBuffer buffer = environment.CreateSharedBuffer((ulong)Size * (ulong)Size * 4 * BatchSize);
                    webView.PostSharedBufferToScript(buffer, CoreWebView2SharedBufferAccess.ReadWrite, "{}");
                    startup.CancelAfter(Timeout.InfiniteTimeSpan);
                    _ready = true;

                    await foreach (RenderRequest request in _requests.Reader.ReadAllAsync(renderToken))
                    {
                        BitmapSource[] frames = await RenderAsync(webView, buffer, source.ModelId, counts, request, renderToken);
                        await _presentation.InvokeAsync(() => Receive(request, frames), DispatcherPriority.DataBind, renderToken);
                    }
                }, startup.Token, pixelReadback: true);
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (CharacterPack.IsAssetError(error) ||
            error is SpineFrameCache.RendererUnavailableException or OperationCanceledException)
        {
            Trace.TraceWarning("Spine playback fell back to cached frames: {0}", error.Message);
        }
    }

    private async Task<Dictionary<string, int>> LoadAsync(SpinePlaybackSource source, CoreWebView2 webView, CancellationToken token)
    {
        using (ResourceUsageLeases.TryUse(source.Directory) ??
            throw new IOException("The Spine source is being removed."))
        {
            var models = await SpineFrameCache.LoadModelsAsync(webView, source.Definition, source.Directory, source.ModelId, token);
            JsonElement canvas = await SpineFrameCache.EvaluateAsync(webView, "window.renderer.frame()", token);
            if (canvas.ValueKind != JsonValueKind.Object ||
                canvas.GetProperty("width").GetInt32() != source.Width ||
                canvas.GetProperty("height").GetInt32() != source.Height ||
                canvas.GetProperty("anchorX").GetInt32() != source.AnchorX ||
                canvas.GetProperty("anchorY").GetInt32() != source.AnchorY)
            {
                throw new InvalidDataException("The Spine source camera differs from the cached animation.");
            }

            await SpineFrameCache.EvaluateAsync(webView, $"window.renderer.preparePixels({Size}, {BatchSize})", token);
            return models[source.ModelId];
        }
    }

    private async Task<BitmapSource[]> RenderAsync(CoreWebView2 webView, CoreWebView2SharedBuffer buffer, string id,
        Dictionary<string, int> counts, RenderRequest request, CancellationToken token)
    {
        if (counts.GetValueOrDefault(request.Name) != request.Clip.Frames.Length)
        {
            throw new InvalidDataException("The Spine source timing differs from the cached animation.");
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        string args = SpineFrameCache.Json(new { id, clip = request.Name, request.Indices });
        if ((await SpineFrameCache.EvaluateAsync(webView, $"window.renderer.renderPixels({args})", deadline.Token))
            .ValueKind != JsonValueKind.True)
        {
            throw new InvalidDataException("WebGL could not draw the requested Spine poses.");
        }

        int stride = Size * 4;
        int frameBytes = Size * stride;
        var frames = new BitmapSource[request.Indices.Count];
        IntPtr pixels = buffer.Buffer;
        for (int index = 0; index < frames.Length; index++)
        {
            BitmapSource frame = BitmapSource.Create(Size, Size, 96, 96, PixelFormats.Pbgra32, null,
                pixels + index * frameBytes, frameBytes, stride);
            frame.Freeze();
            frames[index] = frame;
        }
        return frames;
    }

    private void Receive(RenderRequest request, BitmapSource[] frames)
    {
        _pending = false;
        if (_disposed || !ReferenceEquals(_clip, request.Clip) || _step != request.Step)
        {
            return;
        }

        if (frames.Length == BatchSize)
        {
            double budget = (double)frames.Length * request.Step / request.Clip.Fps;
            _slowBatches = Stopwatch.GetElapsedTime(request.QueuedAt).TotalSeconds > budget ? _slowBatches + 1 : 0;
            if (_slowBatches >= MaximumSlowBatches)
            {
                // Stop spending render time at a cadence the current renderer cannot sustain.
                _unavailableSteps.Add(request.Step);
                _frames.Clear();
                _frameOrder.Clear();
                return;
            }
        }

        for (int index = 0; index < frames.Length; index++)
        {
            int frameIndex = request.Indices[index];
            while (_frameOrder.Count >= MaximumBufferedFrames)
            {
                _frames.Remove(_frameOrder.Dequeue());
            }
            _frames.Add(frameIndex, frames[index]);
            _frameOrder.Enqueue(frameIndex);
        }
    }

    private sealed record RenderRequest(FrameClip Clip, string Name, int Step, List<int> Indices, long QueuedAt);
}
