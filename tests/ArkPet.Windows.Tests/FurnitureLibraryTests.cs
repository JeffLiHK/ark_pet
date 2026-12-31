using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArkPet.Windows.Media;

namespace ArkPet.Windows.Tests;

[TestClass]
public sealed class FurnitureLibraryTests
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ArkPet-furniture-");

    [TestCleanup]
    public void Cleanup() => _directory.Delete(recursive: true);

    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CanceledPreviewReturnsNullAndCanBeRetriedWithoutLosingCachedImages(bool themeCover)
    {
        FurnitureCatalog catalog = FurnitureCatalog.LoadEmbedded();
        var library = new FurnitureLibrary(catalog, _directory.FullName);
        FurnitureDefinition item = catalog.Items[0];
        DirectoryInfo folder = _directory.CreateSubdirectory(themeCover ? "themes" : "items");
        string id = themeCover ? item.ThemeId : item.IconId;
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32,
            null, new byte[] { 10, 20, 30, 255 }, 4)));
        using (FileStream file = File.Create(Path.Combine(folder.FullName, id + ".png")))
        {
            encoder.Save(file);
        }

        Task<BitmapSource?> Load(CancellationToken token = default) => themeCover
            ? library.LoadThemeCoverAsync(item.ThemeId, token)
            : library.LoadItemThumbnailAsync(item, token: token);

        var canceled = new CancellationToken(canceled: true);
        Assert.IsNull(await Load(canceled));
        BitmapSource? preview = await Load();
        Assert.IsNotNull(preview);
        Assert.IsTrue(preview.IsFrozen);
        Assert.AreEqual(themeCover ? 240 : 128, preview.PixelWidth);
        Assert.IsNull(await Load(canceled));
        Assert.AreSame(preview, await Load());
    }
}
