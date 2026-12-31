using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArkPet.Windows.Desktop;
using ArkPet.Windows.Wardrobe;

namespace ArkPet.Windows.Tests;

[TestClass]
public sealed class WardrobePreviewTests
{
    [STATestMethod]
    public void CroppingKeepsFaintEdgesAndIgnoresPreviousImagePixels()
    {
        byte[] pixels = new byte[6 * 5 * 4];
        pixels[(1 * 6 + 2) * 4 + 3] = 1;
        pixels[(3 * 6 + 4) * 4 + 3] = 255;
        var image = BitmapSource.Create(6, 5, 96, 96, PixelFormats.Pbgra32, null, pixels, 24);
        Assert.AreEqual(new Int32Rect(2, 1, 3, 3), ArtworkBounds.VisiblePixels(image));
        var cropped = WardrobePreview.CropToVisiblePixels(image);
        Assert.IsNotNull(cropped);
        Assert.IsTrue(cropped.IsFrozen);
        Assert.AreEqual(3, cropped.PixelWidth);
        Assert.AreEqual(3, cropped.PixelHeight);
        Assert.AreSame(cropped, WardrobePreview.CropToVisiblePixels(cropped));

        var empty = BitmapSource.Create(5, 4, 96, 96, PixelFormats.Bgra32, null, new byte[80], 20);
        Assert.IsNull(WardrobePreview.CropToVisiblePixels(empty));
        Assert.IsNull(ArtworkBounds.HeadTop(empty));
    }

    [STATestMethod]
    public void OpaqueImagesKeepTheirOriginalPixelFormatAndDimensions()
    {
        var opaque = BitmapSource.Create(5, 4, 96, 96, PixelFormats.Bgr24, null, new byte[60], 15);
        Assert.AreSame(opaque, WardrobePreview.CropToVisiblePixels(opaque));
        Assert.IsTrue(opaque.IsFrozen);
        Assert.IsNotNull(ArtworkBounds.HeadTop(opaque));
    }
}
