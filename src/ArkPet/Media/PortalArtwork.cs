using System;
using System.IO;
using System.Windows.Media.Imaging;

namespace ArkPet.Windows.Media;

internal sealed record PortalArtwork(PortalTile Departure, PortalTile Arrival)
{
    internal static PortalArtwork? Load(AssetInstallation? installation)
    {
        string local = Path.Combine(ProjectStorage.DataDirectory, "release-images", "portals");
        return TryLoad(local) ?? (installation is null
            ? null
            : TryLoad(Path.Combine(ManagedCharacterAssets.GetDirectory(installation), "images", "portals")));
    }

    private static PortalArtwork? TryLoad(string directory)
    {
        try
        {
            return new(
                new(LoadTexture(directory, "blue.png"), LoadTexture(directory, "T_starting_Mask2.png")),
                new(LoadTexture(directory, "red.png"), LoadTexture(directory, "T_starting_Mask.png")));
        }
        catch (Exception error) when (CharacterPack.IsAssetError(error))
        {
            return null;
        }
    }

    private static BitmapSource LoadTexture(string directory, string fileName) =>
        CharacterPack.DecodeThumbnail(Path.Combine(directory, fileName), 256, 256);
}

internal sealed record PortalTile(BitmapSource Model, BitmapSource Light);
