using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ArkPet.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ArkPet.Tests;

[TestClass]
public sealed class PetSettingsTests
{
    [TestMethod]
    public void NewPetSettings_DefaultsPrtsProactiveIntrusionToTrue()
    {
        var settings = new PetSettings();

        Assert.IsTrue(settings.PrtsProactiveIntrusion);
    }

    [TestMethod]
    public void PetSettingsStore_RoundTrip_PreservesPrtsProactiveIntrusion()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string path = Path.Combine(directory, "settings.json");
            var store = new PetSettingsStore(path);
            var saved = new PetSettings { PrtsProactiveIntrusion = false };

            bool wrote = store.TrySave(saved);
            PetSettings loaded = store.Load();

            Assert.IsTrue(wrote);
            Assert.IsFalse(loaded.PrtsProactiveIntrusion);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void PetSettingsStore_LoadLegacyJsonWithoutPrtsProactiveIntrusion_DefaultsToTrue()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string path = Path.Combine(directory, "settings.json");
            File.WriteAllText(path, """{"schemaVersion":1,"sizePercent":100}""");
            var store = new PetSettingsStore(path);

            PetSettings loaded = store.Load();

            Assert.IsTrue(loaded.PrtsProactiveIntrusion);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task PersonalBackups_ExportAndRestore_PreservesPrtsProactiveIntrusionFalse()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string backupPath = Path.Combine(directory, "backup.arkpet-backup.json");
            string settingsPath = Path.Combine(directory, "settings.json");
            var store = new PetSettingsStore(settingsPath);
            var profile = new PetSettings { PrtsProactiveIntrusion = false };

            await PersonalBackups.ExportAsync(backupPath, profile, CancellationToken.None);
            PersonalBackup readBackup = await PersonalBackups.ReadAsync(backupPath, CancellationToken.None);
            await PersonalBackups.ScheduleAsync(store, readBackup, CancellationToken.None);
            PersonalBackupStartup startup = await PersonalBackups.LoadAtStartupAsync(store, CancellationToken.None);

            Assert.IsFalse(readBackup.Settings.PrtsProactiveIntrusion);
            Assert.IsFalse(startup.Settings.PrtsProactiveIntrusion);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "ArkPet.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
