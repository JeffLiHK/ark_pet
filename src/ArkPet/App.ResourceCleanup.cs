using System;
using ArkPet.Windows.Media;

namespace ArkPet.Windows;

public partial class App
{
    internal AssetSnapshot? ActiveArtwork => _artwork;

    private static void TrackDesktopCache(PetEntry pet)
    {
        string? displayedPath = null;

        void Update()
        {
            string? path = pet.Window.IsVisible &&
                pet.Session is { Pack.Models: { } models, Outfit.Definition: { } outfit }
                ? models.CachePath(outfit) : null;
            if (path is not null && !ResourceUsageLeases.IsInside(ManagedCharacterAssets.RootDirectory, path))
            {
                path = null;
            }

            if (!StringComparer.OrdinalIgnoreCase.Equals(path, displayedPath))
            {
                RecordCacheUse(displayedPath);
                displayedPath = path;
                RecordCacheUse(displayedPath);
            }
        }

        pet.Window.IsVisibleChanged += (_, _) => Update();
        pet.Session.Changed += (_, _) => Update();
        pet.Window.Closed += (_, _) =>
        {
            RecordCacheUse(displayedPath);
            displayedPath = null;
        };
        Update();
    }

    private static void RecordCacheUse(string? cachePath)
    {
        if (cachePath is not null)
        {
            ResourceCleanup.Usage.Record(cachePath, () => SpineModelLibrary.CacheIdentity(cachePath));
        }
    }
}
