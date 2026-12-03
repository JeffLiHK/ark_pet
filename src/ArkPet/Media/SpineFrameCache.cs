using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace ArkPet.Windows.Media;

internal static class SpineFrameCache
{
    internal const int SchemaVersion = 2;
    internal const long MaximumSourceFileSize = 8L * 1024 * 1024;
    internal const int Fps = 60;
    private const int CanvasSize = 320;
    private const int MaximumFramesPerModel = 4096;
    internal const int MaximumBattleFrames = 180;
    private static readonly IReadOnlyDictionary<string, string> Animations = new Dictionary<string, string>
    {
        ["idle"] = "Relax",
        ["move"] = "Move",
        ["sit"] = "Sit",
        ["sleep"] = "Sleep",
        ["touch"] = "Interact"
    };

    internal static async Task GenerateAsync(string source, string destination, string characterId, bool hardwareAcceleration, CancellationToken token,
        string? modelId = null)
    {
        SourcePack pack = ReadSourcePack(source, characterId);
        await RunOnRendererThreadAsync(async () =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(10));
            try
            {
                await RenderWithFallbackAsync(pack, source, destination, modelId, hardwareAcceleration, deadline.Token);
            }
            catch (OperationCanceledException error) when (!token.IsCancellationRequested)
            {
                throw new InvalidDataException("產生動畫影格逾時。", error);
            }
        }, token);
    }

    internal static Task RunOnRendererThreadAsync(Func<Task> renderAsync, CancellationToken token)
    {
        // WebView2 needs an STA with a message pump. Keep rendering and disk I/O off the pet's dispatcher.
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            _ = dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await renderAsync();
                    completion.SetResult();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    completion.SetCanceled(token);
                }
                catch (Exception error)
                {
                    completion.SetException(error);
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Spine renderer" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    internal static SourcePack ReadSourcePack(string source, string characterId)
    {
        try
        {
            return ReadDefinition(source, characterId);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("無法讀取 Spine 美術資源清單。", error);
        }
    }

    private static SourcePack ReadDefinition(string source, string characterId)
    {
        using FileStream manifest = File.OpenRead(Path.Combine(source, "character.json"));
        if (manifest.Length > 16 * 1024 ||
            JsonSerializer.Deserialize<SourcePack>(manifest, ManagedCharacterAssets.JsonOptions) is not
                { SchemaVersion: SchemaVersion, Outfits: { Length: > 0 and <= 16 } outfits } pack ||
            pack.Id != characterId ||
            string.IsNullOrWhiteSpace(pack.DisplayName) ||
            pack.UnitType is not (null or CharacterPack.EnemyBoss or CharacterPack.EnemyOther) ||
            pack.Rarity is < 1 or > 6 ||
            outfits.Any(outfit => outfit is null || !IsIdentifier(outfit.Id) || !IsIdentifier(outfit.ModelId) ||
                string.IsNullOrWhiteSpace(outfit.DisplayName) || !IsValidMapping(outfit.BattleAnimations)) ||
            outfits.GroupBy(outfit => outfit.ModelId).Any(group => group.Select(outfit => outfit.BattleAnimations)
                .OfType<BattleAnimations>().Distinct().Skip(1).Any()) ||
            outfits.Select(outfit => outfit.Id).Distinct(StringComparer.Ordinal).Count() != outfits.Length ||
            !outfits.Any(outfit => outfit.Id == pack.DefaultOutfitId))
        {
            throw new InvalidDataException("Spine 美術資源清單無效。");
        }

        return pack;
    }

    internal static bool IsIdentifier(string? value) =>
        value is not null && Regex.IsMatch(value, @"\A[a-z0-9][a-z0-9-]{0,39}\z");

    private static bool IsValidMapping(BattleAnimations? mapping) => mapping is null ||
        IsAnimationName(mapping.Attack) && IsAnimationName(mapping.Skill);

    private static bool IsAnimationName(string? name) => name is null ||
        name.Length is > 0 and <= 100 && name.All(character => !char.IsControl(character));

    private static async Task RenderWithFallbackAsync(SourcePack pack, string source, string destination, string? modelId,
        bool hardwareAcceleration, CancellationToken token)
    {
        if (hardwareAcceleration)
        {
            string hardwareOutput = $"{destination}.gpu-{Guid.NewGuid():N}";
            try
            {
                await RenderAsync(pack, source, hardwareOutput, modelId, useGpu: true, token);
                token.ThrowIfCancellationRequested();
                Directory.Move(hardwareOutput, destination);
                return;
            }
            catch (RendererUnavailableException error) when (!token.IsCancellationRequested)
            {
                Trace.TraceWarning("Spine hardware rendering failed. Retrying in software: {0}", error.Message);
            }
            finally
            {
                ManagedCharacterAssets.TryDeleteDirectory(hardwareOutput);
            }
        }

        token.ThrowIfCancellationRequested();
        try
        {
            await RenderAsync(pack, source, destination, modelId, useGpu: false, token);
        }
        catch (RendererUnavailableException error)
        {
            throw new InvalidDataException(error.Message, error);
        }
    }

    private static Task RenderAsync(SourcePack pack, string source, string destination, string? modelId, bool useGpu,
        CancellationToken token) =>
        WithRendererAsync(useGpu, (_, webView, renderToken) =>
            ExportPackAsync(webView, pack, source, destination, modelId, renderToken), token);

    internal static async Task WithRendererAsync(bool useGpu,
        Func<CoreWebView2Environment, CoreWebView2, CancellationToken, Task> renderAsync, CancellationToken token,
        bool pixelReadback = false)
    {
        try
        {
            // WebView2 environments sharing a profile must use the same browser arguments.
            string profile = useGpu ? "renderer-gpu" : "renderer";
            var options = new CoreWebView2EnvironmentOptions(useGpu
                ? "--disable-background-timer-throttling"
                : "--use-angle=swiftshader --enable-unsafe-swiftshader --disable-background-timer-throttling");
            CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null, Path.Combine(ManagedCharacterAssets.RootDirectory, profile), options)
                .WaitAsync(token);
            using var window = new HwndSource(new HwndSourceParameters("ArkPet Spine renderer", 1, 1)
            {
                WindowStyle = 0
            });
            CoreWebView2Controller controller = await environment.CreateCoreWebView2ControllerAsync(window.Handle)
                .WaitAsync(token);

            try
            {
                controller.IsVisible = false;
                CoreWebView2 webView = controller.CoreWebView2;
                using var render = CancellationTokenSource.CreateLinkedTokenSource(token);
                void ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs args)
                {
                    if (args.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                        CoreWebView2ProcessFailedKind.RenderProcessExited or
                        CoreWebView2ProcessFailedKind.RenderProcessUnresponsive or
                        CoreWebView2ProcessFailedKind.GpuProcessExited)
                    {
                        render.Cancel();
                    }
                }

                webView.ProcessFailed += ProcessFailed;
                try
                {
                    var navigation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    webView.NavigationCompleted += (_, args) => navigation.TrySetResult(args.IsSuccess);
                    webView.NavigateToString("<!doctype html><meta charset=utf-8>");
                    if (!await navigation.Task.WaitAsync(render.Token))
                    {
                        throw new RendererUnavailableException("無法開啟本機 Spine 轉檔頁面。");
                    }

                    await EvaluateAsync(webView, ReadScript("ArkPet.SpineWebGL.js") + "\nvoid 0", render.Token);
                    await EvaluateAsync(webView, ReadScript("ArkPet.SpineFrameRenderer.js") + "\nvoid 0", render.Token);
                    JsonElement ready;
                    try
                    {
                        ready = await EvaluateAsync(webView,
                            $"window.startRenderer({Json(new { size = CanvasSize, fps = Fps, Animations, MaximumBattleFrames, pixelReadback })})",
                            render.Token);
                    }
                    catch (InvalidDataException error)
                    {
                        throw new RendererUnavailableException("WebGL 無法初始化 Spine 繪圖環境。", error);
                    }

                    if (ready.ValueKind != JsonValueKind.True)
                    {
                        throw new RendererUnavailableException("WebGL 無法啟動，未能產生動畫影格。");
                    }

                    await renderAsync(environment, webView, render.Token);
                }
                catch (OperationCanceledException error) when (render.IsCancellationRequested && !token.IsCancellationRequested)
                {
                    throw new RendererUnavailableException("WebView2 的繪圖程序停止回應。", error);
                }
                finally
                {
                    webView.ProcessFailed -= ProcessFailed;
                }
            }
            finally
            {
                controller.Close();
            }
        }
        catch (WebView2RuntimeNotFoundException error)
        {
            throw new InvalidDataException("需要 Microsoft Edge WebView2 Runtime 才能產生動畫影格。", error);
        }
        catch (COMException error)
        {
            throw new RendererUnavailableException("WebView2 無法繼續產生動畫影格。", error);
        }
        catch (Exception error) when (error is InvalidOperationException or JsonException or FormatException)
        {
            throw new InvalidDataException("無法產生 Spine 動畫影格。", error);
        }
    }

    internal static async Task<Dictionary<string, Dictionary<string, int>>> LoadModelsAsync(CoreWebView2 webView,
        SourcePack pack, string source, string? modelId, CancellationToken token)
    {
        var models = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        foreach (IGrouping<string, SourceOutfit> group in pack.Outfits.GroupBy(outfit => outfit.ModelId, StringComparer.Ordinal))
        {
            string id = group.Key;
            try
            {
                BattleAnimations? mapping = group.Select(outfit => outfit.BattleAnimations).OfType<BattleAnimations>().FirstOrDefault();
                models.Add(id, await LoadModelAsync(webView, source, id, mapping, pack.IsEnemy, token));
            }
            catch (Exception error) when (modelId is not null && modelId != id &&
                (CharacterPack.IsAssetError(error) || error is JsonException))
            {
                // Valid outfits share a canvas even when another outfit cannot be decoded.
            }
        }

        return models;
    }

    private static async Task ExportPackAsync(CoreWebView2 webView, SourcePack pack, string source,
        string destination, string? modelId, CancellationToken token)
    {
        var models = await LoadModelsAsync(webView, pack, source, modelId, token);
        JsonElement canvas = await EvaluateAsync(webView, "window.renderer.frame()", token);
        if (canvas.ValueKind == JsonValueKind.Null)
        {
            throw new RendererUnavailableException("產生動畫影格時失去 WebGL 繪圖環境。");
        }

        long remaining = 1024L * 1024 * 1024;
        var clipsByModel = new Dictionary<string, Dictionary<string, ClipDefinition>>(StringComparer.Ordinal);
        foreach ((string id, Dictionary<string, int> counts) in models.Where(model => modelId is null || model.Key == modelId))
        {
            var clips = new Dictionary<string, ClipDefinition>(StringComparer.Ordinal);
            foreach ((string clip, int frameCount) in counts)
            {
                string relative = $"frames/{id}/{clip}";
                string directory = Path.Combine(destination, relative);
                Directory.CreateDirectory(directory);
                clips.Add(clip, new(relative, Fps, frameCount));
                const int batchSize = 8;
                for (int start = 0; start < frameCount; start += batchSize)
                {
                    token.ThrowIfCancellationRequested();
                    int end = Math.Min(start + batchSize, frameCount);
                    JsonElement frames = await EvaluateAsync(webView,
                        $"window.renderer.render({Json(new { id, clip, start, end })})", token);
                    if (frames.ValueKind == JsonValueKind.Null)
                    {
                        throw new RendererUnavailableException("產生動畫影格時失去 WebGL 繪圖環境。");
                    }

                    if (frames.ValueKind != JsonValueKind.Array || frames.GetArrayLength() != end - start)
                    {
                        throw new InvalidDataException("產生的動畫影格數量不符。");
                    }
                    int index = start;
                    foreach (JsonElement frame in frames.EnumerateArray())
                    {
                        byte[] png = Convert.FromBase64String(frame.GetString() ?? "");
                        remaining -= png.Length;
                        if (remaining < 0)
                        {
                            throw new InvalidDataException("產生的動畫影格超出儲存上限。");
                        }
                        await File.WriteAllBytesAsync(Path.Combine(directory, $"{index++:D4}.png"), png, token);
                    }
                }
            }
            clipsByModel.Add(id, clips);
        }

        var outfits = new List<OutfitDefinition>();
        foreach (SourceOutfit outfit in pack.Outfits.Where(outfit => clipsByModel.ContainsKey(outfit.ModelId)))
        {
            token.ThrowIfCancellationRequested();
            string? portrait = CopyOptionalImage(source, destination, $"portraits/{outfit.Id}.png");
            if (portrait is null && !pack.IsEnemy)
            {
                throw new InvalidDataException("造型缺少立繪。");
            }
            string? icon = CopyOptionalImage(source, destination, $"icons/{outfit.Id}.ico");
            string? preview = CopyOptionalImage(source, destination, $"previews/{outfit.Id}.png");
            Dictionary<string, ClipDefinition> clips = clipsByModel[outfit.ModelId];
            outfits.Add(new(outfit.Id, outfit.DisplayName, preview ?? $"{clips["idle"].Directory}/0000.png",
                clips["idle"], clips.GetValueOrDefault("touch"), clips.GetValueOrDefault("move"),
                clips.GetValueOrDefault("sit"), clips.GetValueOrDefault("sleep"), portrait, outfit.MoveFacesLeft,
                icon, clips.GetValueOrDefault("attack"), clips.GetValueOrDefault("skill")));
        }

        await File.WriteAllTextAsync(Path.Combine(destination, "character.json"), Json(new
        {
            schemaVersion = CharacterPack.SupportedSchemaVersion, pack.Id, pack.DisplayName,
            defaultOutfitId = outfits.Any(outfit => outfit.Id == pack.DefaultOutfitId) ? pack.DefaultOutfitId : outfits[0].Id,
            canvas, outfits
        }), token);
    }

    private static async Task<Dictionary<string, int>> LoadModelAsync(CoreWebView2 webView, string source, string id,
        BattleAnimations? battleAnimations, bool isEnemy, CancellationToken token)
    {
        string directory = Path.Combine(source, "models", id);
        string atlas = await File.ReadAllTextAsync(BoundedSourceFile(directory, "model.atlas"), token);
        var textures = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string texture in TextureNames(atlas))
        {
            textures.Add(texture, Convert.ToBase64String(await File.ReadAllBytesAsync(BoundedSourceFile(directory, texture), token)));
        }
        string skeletonData = Convert.ToBase64String(await File.ReadAllBytesAsync(BoundedSourceFile(directory, "model.skel"), token));
        JsonElement result = await EvaluateAsync(webView,
            $"window.renderer.load({Json(new { id, atlas, textures, skeletonData, battleAnimations, isEnemy })})", token);
        if (result.ValueKind == JsonValueKind.Null)
        {
            throw new RendererUnavailableException("載入模型時失去 WebGL 繪圖環境。");
        }

        var counts = result.Deserialize<Dictionary<string, int>>(ManagedCharacterAssets.JsonOptions);
        if (counts is null || !counts.ContainsKey("idle") ||
            counts.Any(clip => Animations.ContainsKey(clip.Key)
                ? clip.Value is < 1 or > MaximumFramesPerModel
                : clip.Key switch
                {
                    "attack" => (!isEnemy && battleAnimations?.Attack is null) || clip.Value is < 1 or > MaximumBattleFrames,
                    "skill" => (!isEnemy && battleAnimations?.Skill is null) || clip.Value is < 1 or > MaximumBattleFrames,
                    _ => true
                }) ||
            counts.Values.Sum() > MaximumFramesPerModel)
        {
            throw new InvalidDataException("Spine 模型的動畫影格數量無效。");
        }
        return counts;
    }

    internal static void ValidateSource(string source, SourcePack pack, CancellationToken token, string? modelId = null)
    {
        IEnumerable<SourceOutfit> outfits = modelId is null
            ? pack.Outfits : pack.Outfits.Where(outfit => outfit.ModelId == modelId);
        foreach (string id in outfits.Select(outfit => outfit.ModelId).Distinct(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            string directory = Path.Combine(source, "models", id);
            BoundedSourceFile(directory, "model.skel");
            foreach (string texture in TextureNames(File.ReadAllText(BoundedSourceFile(directory, "model.atlas"))))
            {
                CharacterPack.DecodeThumbnail(BoundedSourceFile(directory, texture), 256, 256);
            }
        }
        foreach (SourceOutfit outfit in outfits)
        {
            token.ThrowIfCancellationRequested();
            string portrait = Path.Combine(source, "portraits", outfit.Id + ".png");
            if (!pack.IsEnemy || File.Exists(portrait))
            {
                CharacterPack.DecodeThumbnail(portrait, 360, 720);
            }
        }
    }

    internal static byte[] SourceFingerprint(string source, string modelId, CancellationToken token)
    {
        string directory = Path.Combine(source, "models", modelId);
        string atlas = BoundedSourceFile(directory, "model.atlas");
        var textures = TextureNames(File.ReadAllText(atlas)).Select(name => BoundedSourceFile(directory, name));
        using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string path in new[]
        {
            Path.Combine(source, "character.json"), BoundedSourceFile(directory, "model.skel"), atlas
        }.Concat(textures))
        {
            token.ThrowIfCancellationRequested();
            using var stream = File.OpenRead(path);
            fingerprint.AppendData(SHA256.HashData(stream));
        }
        return fingerprint.GetHashAndReset();
    }

    private static string[] TextureNames(string atlas)
    {
        using var reader = new StringReader(atlas);
        var pages = new List<string>();
        bool startsPage = true;
        while (reader.ReadLine() is { } line)
        {
            string name = line.Trim();
            if (name.Length == 0)
            {
                startsPage = true;
            }
            else if (startsPage)
            {
                if (name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    !name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                    pages.Contains(name, StringComparer.OrdinalIgnoreCase) || pages.Count >= 16)
                {
                    throw new InvalidDataException("Spine 圖集的貼圖路徑無效。");
                }
                pages.Add(name);
                startsPage = false;
            }
        }
        return pages.Count > 0 ? pages.ToArray() : throw new InvalidDataException("Spine 圖集缺少貼圖。");
    }

    private static string BoundedSourceFile(string directory, string name)
    {
        string path = Path.Combine(directory, name);
        if (new FileInfo(path).Length is 0 or > MaximumSourceFileSize)
        {
            throw new InvalidDataException("Spine 檔案的大小無效。");
        }
        return path;
    }

    private static string? CopyOptionalImage(string source, string destination, string relative)
    {
        string input = Path.Combine(source, relative);
        if (!File.Exists(input))
        {
            return null;
        }
        string output = Path.Combine(destination, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.Copy(input, output);
        return relative;
    }

    internal static async Task<JsonElement> EvaluateAsync(CoreWebView2 webView, string expression, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string response = await webView.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
            Json(new { expression, returnByValue = true, awaitPromise = true })).WaitAsync(token);
        using JsonDocument document = JsonDocument.Parse(response);
        JsonElement root = document.RootElement;
        if (root.TryGetProperty("exceptionDetails", out JsonElement error))
        {
            string? message = error.TryGetProperty("exception", out JsonElement exception) &&
                exception.TryGetProperty("description", out JsonElement detail) ? detail.GetString()?.Split('\n', 2)[0] : null;
            throw new InvalidDataException($"Spine 轉檔失敗。{message}");
        }
        if (!root.TryGetProperty("result", out JsonElement result))
        {
            throw new InvalidDataException("Spine 轉檔未收到瀏覽器回應。");
        }
        return result.TryGetProperty("value", out JsonElement value) ? value.Clone() : default;
    }

    internal static string Json<T>(T value) => JsonSerializer.Serialize(value, ManagedCharacterAssets.JsonOptions);

    private static string ReadScript(string name)
    {
        using var stream = typeof(SpineFrameCache).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing renderer resource {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal sealed class RendererUnavailableException(string message, Exception? inner = null)
        : Exception(message, inner);

    internal sealed record SourcePack(int SchemaVersion, string Id, string DisplayName, string DefaultOutfitId, SourceOutfit[] Outfits,
        string? UnitType = null, int? Rarity = null)
    {
        internal bool IsEnemy => UnitType is CharacterPack.EnemyBoss or CharacterPack.EnemyOther;
    }
    internal sealed record SourceOutfit(string Id, string DisplayName, string ModelId, bool MoveFacesLeft = false,
        BattleAnimations? BattleAnimations = null);
    internal sealed record BattleAnimations(string? Attack, string? Skill);
}
