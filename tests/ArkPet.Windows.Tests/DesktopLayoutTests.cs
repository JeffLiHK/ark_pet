using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ArkPet.Core;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace ArkPet.Windows.Tests;

[TestClass]
public sealed class DesktopLayoutTests
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ArkPet-layout-");

    [TestCleanup]
    public void Cleanup()
    {
        _directory.Delete(recursive: true);
    }

    [TestMethod]
    public async Task ImportRejectsTheSlotThatCannotBeBackedUp()
    {
        string path = Path.Combine(_directory.FullName, "layout.json");
        await File.WriteAllTextAsync(path, ShareWithSecondSlot(int.MaxValue));

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => DesktopLayoutSharing.ReadAsync(path, CancellationToken.None));
    }

    [TestMethod]
    public async Task InvalidSlotDoesNotReplaceAnExistingShare()
    {
        string path = Path.Combine(_directory.FullName, "share.json");
        var main = new SavedPet(0, new OutfitKey("a", "base"), null, true, true, new ActivityArea());
        var valid = new DesktopConfiguration("Current", [main]);
        await DesktopLayoutSharing.WriteAsync(path, valid, ["primary"], CancellationToken.None);

        var invalid = valid with { Pets = [main, main with { Slot = int.MaxValue }] };
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            DesktopLayoutSharing.WriteAsync(path, invalid, ["primary"], CancellationToken.None));
        var original = await DesktopLayoutSharing.ReadAsync(path, CancellationToken.None);
        Assert.HasCount(1, original.Pets);
        Assert.AreEqual(0, original.Pets[0].Slot);
    }

    [TestMethod]
    public async Task SixteenPetLimitAppliesOnlyToSharing()
    {
        string path = Path.Combine(_directory.FullName, "share.json");
        string backup = Path.Combine(_directory.FullName, "backup.json");
        var pets = Enumerable.Range(0, 17).Select(slot =>
            new SavedPet(slot, new OutfitKey("a", "base"), null, true, true, new ActivityArea())).ToArray();
        var layout = new DesktopConfiguration("Large", pets);
        await DesktopLayoutSharing.WriteAsync(path, layout with { Pets = pets[..16] }, ["primary"], CancellationToken.None);
        var share = await DesktopLayoutSharing.ReadAsync(path, CancellationToken.None);
        Assert.HasCount(16, share.Pets);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            DesktopLayoutSharing.WriteAsync(path, layout, ["primary"], CancellationToken.None));

        var settings = new PetSettings { DesktopConfigurations = [layout] };
        await PersonalBackups.ExportAsync(backup, settings, CancellationToken.None);
        var restored = await PersonalBackups.ReadAsync(backup, CancellationToken.None);
        Assert.HasCount(17, restored.Settings.DesktopConfigurations[0].Pets);
    }

    private static string ShareWithSecondSlot(int slot) => $$$"""
        {"schemaVersion":1,"name":"My pets","pets":[
          {"slot":0,"outfit":{"characterId":"a","outfitId":"base"},"topmost":true,"visible":true,
           "activity":{"scope":"currentDisplay","corner":"bottomRight"}},
          {"slot":{{{slot}}},"outfit":{"characterId":"b","outfitId":"base"},"topmost":false,"visible":true,
           "activity":{"scope":"selectedDisplay","display":2,"corner":"topLeft"}}
        ]}
        """;

    [TestMethod]
    public void LocalRecoveryKeepsTheFirstValidPetPerSlotAndDropsInvalidNamedLayouts()
    {
        var main = new SavedPet(0, new OutfitKey("a", "base"), null, true, true, new ActivityArea());
        var invalid = main with { Slot = int.MaxValue };
        var emptyId = main with { Slot = 1, Outfit = new OutfitKey(" ", "base") };
        var settings = PetSettingsStore.Normalize(new PetSettings
        {
            DesktopLayout = [invalid, emptyId, main, main with { Visible = false }],
            DesktopConfigurations = [new("invalid", [main, invalid]), new("no main", [main with { Slot = 1 }])]
        });

        CollectionAssert.AreEqual(new[] { main }, settings.DesktopLayout);
        Assert.IsEmpty(settings.DesktopConfigurations);
    }

    [TestMethod]
    public async Task LegacyShareSurvivesSaveReloadAndBackupWithTheLastUsableSlot()
    {
        string share = Path.Combine(_directory.FullName, "share.json");
        string backup = Path.Combine(_directory.FullName, "backup.json");
        var store = new PetSettingsStore(Path.Combine(_directory.FullName, "settings.json"));
        await File.WriteAllTextAsync(share, ShareWithSecondSlot(int.MaxValue - 1));
        SharedDesktopLayout imported = await DesktopLayoutSharing.ReadAsync(share, CancellationToken.None);
        DesktopConfiguration layout = DesktopLayoutSharing.ToLocal(imported, imported.Name, ["primary"]);
        Assert.IsTrue(store.TrySave(new PetSettings { DesktopConfigurations = [layout] }));

        await PersonalBackups.ExportAsync(backup, store.Load(), CancellationToken.None);
        PersonalBackup restored = await PersonalBackups.ReadAsync(backup, CancellationToken.None);
        SavedPet pet = restored.Settings.DesktopConfigurations[0].Pets[1];
        Assert.AreEqual(int.MaxValue - 1, pet.Slot);
        Assert.IsTrue(pet.AllowPetInteraction);
        Assert.AreEqual("primary", pet.Activity.Display);
    }

    [TestMethod]
    public void LocalRecoveryDropsNamesThatWouldPreventBackup()
    {
        var pet = new SavedPet(0, new OutfitKey("a", "base"), null, true, true, new ActivityArea());
        var settings = PetSettingsStore.Normalize(new PetSettings
        {
            DesktopConfigurations = [new("bad\nname", [pet]), new("  Good  ", [pet])]
        });

        Assert.HasCount(1, settings.DesktopConfigurations);
        Assert.AreEqual("Good", settings.DesktopConfigurations[0].Name);
    }
}
