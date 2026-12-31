using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArkPet.Windows.Media;
using ArkPet.Windows.Wardrobe;

namespace ArkPet.Windows.Tests;

[TestClass]
public sealed class WardrobeReadinessTests
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ArkPet-readiness-");

    [TestCleanup]
    public void Cleanup() => _directory.Delete(recursive: true);

    [STATestMethod]
    public async Task SingleOutfitRefreshUpdatesSharedModelWithoutProbingOtherModels()
    {
        var pack = CreatePack();
        int probes = 0;
        var readiness = new WardrobeReadiness((source, outfit) =>
        {
            probes++;
            return source.IsOutfitReady(outfit);
        });
        Assert.IsTrue(await readiness.RefreshCatalogAsync([pack], CancellationToken.None));
        Assert.AreEqual(2, probes);
        Assert.IsFalse(readiness.IsBuilt((pack, pack.Outfits[1])));

        string model = Directory.CreateDirectory(pack.Models!.CachePath(pack.DefaultOutfit)).FullName;
        File.WriteAllText(Path.Combine(model, "character.json"), "{}");
        await readiness.RefreshAsync([(pack, pack.DefaultOutfit)], CancellationToken.None);
        Assert.AreEqual(3, probes);
        Assert.IsTrue(readiness.IsBuilt((pack, pack.DefaultOutfit)));
        Assert.IsTrue(readiness.IsBuilt((pack, pack.Outfits[1])));
        Assert.IsFalse(readiness.IsBuilt((pack, pack.Outfits[2])));
    }

    [STATestMethod]
    public async Task DrawProbesOnlyWinnerWhenAllOutfitsQualifyAndRechecksBuiltOnlyCandidates()
    {
        var pack = CreatePack();
        var choices = pack.Outfits.Select(outfit => (pack, outfit)).ToArray();
        int probes = 0;
        bool built = false;
        var readiness = new WardrobeReadiness((_, outfit) =>
        {
            probes++;
            return built && outfit.Id == "other";
        });
        var random = new Random(42);
        Assert.IsNotNull(await readiness.DrawAsync(choices, true, random, CancellationToken.None));
        Assert.AreEqual(1, probes);
        built = true;
        var draw = await readiness.DrawAsync(choices, false, random, CancellationToken.None);
        Assert.AreEqual("other", draw?.Outfit.Id);
        Assert.AreEqual(3, probes);
        built = false;
        Assert.IsNull(await readiness.DrawAsync(choices, false, random, CancellationToken.None));
        Assert.IsFalse(readiness.IsBuilt((pack, pack.Outfits[2])));
    }

    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task NewerModelResultsSurviveAnOverlappingCatalogScan(bool replaceCatalog)
    {
        var pack = CreatePack();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        int probes = 0;
        var readiness = new WardrobeReadiness((_, _) =>
        {
            if (Interlocked.Increment(ref probes) != 1)
            {
                return true;
            }
            started.SetResult();
            Assert.IsTrue(resume.Wait(TimeSpan.FromSeconds(10)));
            return false;
        });

        var first = readiness.RefreshCatalogAsync([pack], CancellationToken.None);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (replaceCatalog)
            {
                Assert.IsTrue(await readiness.RefreshCatalogAsync([pack], CancellationToken.None));
            }
            else
            {
                await readiness.RefreshAsync([(pack, pack.Outfits[1])], CancellationToken.None);
            }
        }
        finally
        {
            resume.Set();
        }
        Assert.AreEqual(!replaceCatalog, await first);
        Assert.AreEqual(3, probes);
        Assert.IsTrue(readiness.HasCatalog);
        Assert.IsTrue(readiness.IsBuilt((pack, pack.DefaultOutfit)));
        Assert.IsTrue(readiness.IsBuilt((pack, pack.Outfits[1])));
    }

    private CharacterPack CreatePack()
    {
        var source = new SpineFrameCache.SourcePack(SpineFrameCache.SchemaVersion, "test", "Test", "base",
            [new("base", "Base", "shared"), new("alt", "Alt", "shared"), new("other", "Other", "other")]);
        File.WriteAllText(Path.Combine(_directory.FullName, "character.json"), JsonSerializer.Serialize(source));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32,
            null, new byte[] { 0, 0, 0, 255 }, 4)));
        using var image = new MemoryStream();
        encoder.Save(image);
        var portraits = _directory.CreateSubdirectory("portraits");
        foreach (var outfit in source.Outfits)
        {
            File.WriteAllBytes(Path.Combine(portraits.FullName, outfit.Id + ".png"), image.ToArray());
            var model = _directory.CreateSubdirectory(Path.Combine("models", outfit.ModelId));
            File.WriteAllBytes(Path.Combine(model.FullName, "model.skel"), [1]);
            File.WriteAllText(Path.Combine(model.FullName, "model.atlas"), "model.png");
            File.WriteAllBytes(Path.Combine(model.FullName, "model.png"), image.ToArray());
        }
        return CharacterPack.OpenSpineSource(_directory.FullName, Path.Combine(_directory.FullName, "cache"),
            source.Id, CancellationToken.None);
    }
}
