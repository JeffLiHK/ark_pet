using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArkPet.Windows.Media;

namespace ArkPet.Windows.Tests;

[TestClass]
public sealed class CharacterPackTests
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ArkPet-clips-");

    [TestCleanup]
    public void Cleanup() => _directory.Delete(recursive: true);

    [STATestMethod]
    public void OutfitsShareOnlyMatchingAnimationClipsAndKeepTheirOwnImages()
    {
        var pack = CreatePack(_directory.FullName);
        var first = pack.LoadOutfit(pack.DefaultOutfit, CancellationToken.None);
        var second = pack.LoadOutfit(pack.Outfits[1], CancellationToken.None);

        Assert.AreSame(first.Idle.Frames, second.Idle.Frames);
        Assert.AreEqual(first.Idle.HeadTop, second.Idle.HeadTop);
        Assert.AreEqual(first.Idle.FirstVisibleBounds, second.Idle.FirstVisibleBounds);
        Assert.AreEqual(first.Idle.PreviewOffset, second.Idle.PreviewOffset);
        Assert.IsTrue(second.Idle.Frames[0].IsFrozen);
        Assert.IsNotNull(first.Touch);
        Assert.AreSame(first.Touch.Frames, second.Touch!.Frames);
        Assert.IsNotNull(first.Attack);
        Assert.AreSame(first.Attack.Frames, second.Attack!.Frames);
        Assert.AreEqual(first.Anchor, second.Anchor);
        Assert.AreEqual(first.RestingBounds, second.RestingBounds);
        Assert.AreEqual(60, first.Move!.Fps);
        Assert.AreEqual(30, second.Move!.Fps);
        Assert.AreEqual("alternate", second.Definition.Id);
        Assert.AreEqual(10, ReadBlue(first.Preview!));
        Assert.AreEqual(20, ReadBlue(second.Preview!));
        Assert.AreEqual(20, ReadBlue(second.Icon!));
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            pack.LoadOutfit(pack.DefaultOutfit, new CancellationToken(canceled: true)));
    }

    [STATestMethod]
    public void IdenticalFrameFilesDoNotMergeDistinctActions()
    {
        var pack = CreatePack(_directory.FullName);
        var definition = pack.DefaultOutfit;
        var outfit = pack.LoadOutfit(definition with { Touch = definition.Idle, Attack = definition.Idle },
            CancellationToken.None);
        Assert.AreSame(outfit.Idle.Frames, outfit.Touch!.Frames);
        Assert.AreSame(outfit.Idle.Frames, outfit.Attack!.Frames);
        Assert.AreNotSame(outfit.Idle, outfit.Touch);
        Assert.AreNotSame(outfit.Touch, outfit.Attack);
    }

    [STATestMethod]
    public void ReplacedOrMissingFramesCannotBeMaskedByAnActiveOutfit()
    {
        var pack = CreatePack(_directory.FullName);
        var first = pack.LoadOutfit(pack.DefaultOutfit, CancellationToken.None);
        string idle = Path.Combine(_directory.FullName, "idle", "0001.png");
        string touch = Path.Combine(_directory.FullName, "touch", "0000.png");
        WritePixel(idle, 80);
        File.SetLastWriteTimeUtc(idle, DateTime.UtcNow.AddMinutes(-5));
        File.Delete(touch);
        var second = pack.LoadOutfit(pack.Outfits[1], CancellationToken.None);
        Assert.AreEqual(2, ReadBlue(first.Idle.Frames[1]));
        Assert.AreEqual(80, ReadBlue(second.Idle.Frames[1]));
        Assert.IsNull(second.Touch);
        Assert.ThrowsExactly<FileNotFoundException>(() =>
            pack.LoadOutfit(pack.DefaultOutfit, CancellationToken.None, requireAllClips: true));

        WritePixel(touch, 40);
        var repaired = pack.LoadOutfit(pack.DefaultOutfit, CancellationToken.None);
        Assert.AreEqual(40, ReadBlue(repaired.Touch!.Frames[0]));
        File.Delete(idle);
        Assert.ThrowsExactly<FileNotFoundException>(() => pack.LoadOutfit(pack.Outfits[1], CancellationToken.None));
        GC.KeepAlive(repaired);
    }

    [STATestMethod]
    public async Task SpineOutfitsReuseClipsOnlyWithinTheSameCacheGeneration()
    {
        string model = _directory.CreateSubdirectory("model").FullName;
        var pack = CreatePack(model);
        var source = new SpineFrameCache.SourcePack(1, "test", "Test", "base",
            [new("base", "Base", "model"), new("alternate", "Alternate", "model")]);
        var library = new SpineModelLibrary(_directory.FullName, _directory.FullName, source);
        string stamp = Path.Combine(model, ".cache-id");
        File.WriteAllBytes(stamp, Guid.NewGuid().ToByteArray());
        Task<LoadedOutfit> Load(int index) => library.LoadAsync(pack.Outfits[index], false, CancellationToken.None,
            buildMissing: false);

        var first = await Load(0);
        var second = await Load(1);
        Assert.AreSame(first.Idle.Frames, second.Idle.Frames);
        File.WriteAllBytes(stamp, Guid.NewGuid().ToByteArray());
        var rebuilt = await Load(0);
        Assert.AreNotSame(second.Idle.Frames, rebuilt.Idle.Frames);
        File.WriteAllBytes(stamp, []);
        Assert.AreNotSame(rebuilt.Idle.Frames, (await Load(1)).Idle.Frames);
    }

    private static CharacterPack CreatePack(string root)
    {
        var idle = new ClipDefinition("idle", 60, 2);
        var touch = new ClipDefinition("touch", 60, 1);
        var move = new ClipDefinition("move", 60, 1);
        var attack = new ClipDefinition("attack", 60, 1);
        var first = new OutfitDefinition("base", "Base", "a.png", idle, touch, move, null, null,
            Icon: "a.png", Attack: attack);
        var second = first with { Id = "alternate", Move = move with { Fps = 30 }, Preview = "b.png", Icon = "b.png" };
        File.WriteAllText(Path.Combine(root, "character.json"), JsonSerializer.Serialize(new
        {
            schemaVersion = 1, id = "test", displayName = "Test", defaultOutfitId = first.Id,
            canvas = new { width = 1, height = 1, anchorX = 0, anchorY = 0 }, outfits = new[] { first, second }
        }));
        foreach (var clip in new[] { idle, touch, move, attack })
        {
            Directory.CreateDirectory(Path.Combine(root, clip.Directory));
            WritePixel(Path.Combine(root, clip.Directory, "0000.png"), 1);
        }
        WritePixel(Path.Combine(root, "idle", "0001.png"), 2);
        WritePixel(Path.Combine(root, "a.png"), 10);
        WritePixel(Path.Combine(root, "b.png"), 20);
        return CharacterPack.TryOpen(root)!;
    }

    private static void WritePixel(string path, byte blue)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32,
            null, new byte[] { blue, 0, 0, 255 }, 4)));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static int ReadBlue(BitmapSource source)
    {
        var pixels = new byte[4];
        source.CopyPixels(pixels, 4, 0);
        return pixels[0];
    }
}
