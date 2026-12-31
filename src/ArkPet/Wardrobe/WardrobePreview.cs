using System.Windows;
using System.Windows.Media.Imaging;
using ArkPet.Windows.Desktop;

namespace ArkPet.Windows.Wardrobe;

internal static class WardrobePreview
{
    internal static BitmapSource? CropToVisiblePixels(BitmapSource? preview)
    {
        if (preview is null)
        {
            return null;
        }

        Int32Rect bounds = ArtworkBounds.VisiblePixels(preview);
        if (bounds.IsEmpty)
        {
            return null;
        }

        BitmapSource result = bounds.Width == preview.PixelWidth && bounds.Height == preview.PixelHeight
            ? preview
            : new CroppedBitmap(preview, bounds);
        result.Freeze();
        return result;
    }
}
