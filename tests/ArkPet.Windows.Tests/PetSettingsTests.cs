using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ArkPet.Core;

namespace ArkPet.Windows.Tests;

[TestClass]
public sealed class PetSettingsTests
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ArkPet-settings-");
    private string SettingsPath => Path.Combine(_directory.FullName, "settings.json");

    [TestCleanup]
    public void Cleanup()
    {
        _directory.Delete(recursive: true);
    }

    [TestMethod]
    public void MissingSettingsAndInvalidRangesUseDefaultsWithoutResettingValidPreferences()
    {
        var store = new PetSettingsStore(SettingsPath);
        Assert.AreEqual(PetSettings.DefaultSize, store.Load().SizePercent);
        Assert.IsFalse(File.Exists(SettingsPath));
        File.WriteAllText(SettingsPath, """
            {"sizePercent":125,"animationFps":59,"idleLoopsPerAction":0,"voiceVolumePercent":130}
            """);

        PetSettings settings = store.Load();
        Assert.AreEqual(125, settings.SizePercent);
        Assert.AreEqual(PetSettings.DefaultAnimationFps, settings.AnimationFps);
        Assert.AreEqual(PetSettings.DefaultIdleLoopsPerAction, settings.IdleLoopsPerAction);
        Assert.AreEqual(100, settings.VoiceVolumePercent);
    }

    [TestMethod]
    public void InvalidFieldsAndEntriesPreserveOtherPreferencesAndBackUpOriginalOnce()
    {
        const string original = """
            {
              "schemaVersion": 1, "SizePercent": "125", "animationFps": false,
              "dailyOutfit": {"date":"invalid","outfit":{"characterId":"a","outfitId":"b"}},
              "voiceFavorites": [{"characterId":"a","lineId":"hello"},42,null,{"characterId":"b","lineId":"bye"}],
              "desktopConfigurations": [
                {"name":"Team","pets":[{"slot":0,"outfit":{"characterId":"a","outfitId":"base"}}]},
                {"name":"Broken","pets":[{"slot":0,"outfit":{"characterId":"a","outfitId":"base"}},{"slot":"?"}]}
              ],
              "futureSetting": {"enabled":true}
            }
            """;
        File.WriteAllText(SettingsPath, original);
        var store = new PetSettingsStore(SettingsPath);
        PetSettings settings = store.Load();

        Assert.AreEqual(125, settings.SizePercent);
        Assert.AreEqual(PetSettings.DefaultAnimationFps, settings.AnimationFps);
        Assert.IsNull(settings.DailyOutfit);
        CollectionAssert.AreEqual(new[] { "hello", "bye" }, settings.VoiceFavorites.Select(line => line.LineId).ToArray());
        Assert.AreEqual("Team", settings.DesktopConfigurations.Single().Name);
        Assert.AreEqual(original, File.ReadAllText(SettingsPath));
        Assert.IsTrue(store.TrySave(settings));
        Assert.IsTrue(store.TrySave(settings with { AnimationFps = 60 }));
        Assert.AreEqual(original, File.ReadAllText(_directory.GetFiles("*.bak").Single().FullName));

        PetSettings saved = new PetSettingsStore(SettingsPath).Load();
        Assert.AreEqual(60, saved.AnimationFps);
        Assert.IsTrue(saved.OtherSettings!["futureSetting"].GetProperty("enabled").GetBoolean());
        Assert.HasCount(2, saved.VoiceFavorites);
    }

    [TestMethod]
    [DataRow("""{"sizePercent":125,"schemaVersion":2}""")]
    [DataRow("""{"sizePercent":125,"schemaVersion":2,"animationFps":false}""")]
    [DataRow("""{"sizePercent":125,"SCHEMAVERSION":"?"}""")]
    [DataRow("""{"sizePercent":125,""")]
    [DataRow("null")]
    public void UnreadableOrUnsupportedSettingsStayIntactUntilFirstSuccessfulSave(string original)
    {
        File.WriteAllText(SettingsPath, original);
        var store = new PetSettingsStore(SettingsPath);
        PetSettings defaults = store.Load();
        Assert.AreEqual(PetSettings.DefaultSize, defaults.SizePercent);

        using (File.Open(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.IsFalse(store.TrySave(defaults));
        }
        Assert.AreEqual(original, File.ReadAllText(SettingsPath));
        Assert.IsEmpty(_directory.GetFiles("*.tmp"));
        Assert.IsTrue(store.TrySave(defaults));
        Assert.AreEqual(original, File.ReadAllText(_directory.GetFiles("*.bak").Single().FullName));
    }

    [TestMethod]
    public async Task InvalidPositionsAndBlankIdsCannotPreventSavingAndExporting()
    {
        File.WriteAllText(SettingsPath, """
            {
              "desktopLayout": [
                {"slot":0,"outfit":{"characterId":"a","outfitId":"base"},
                 "position":{"display":"main","x":1e400,"y":0.1},"activity":{"scope":100}},
                {"slot":1,"outfit":{"characterId":"b","outfitId":"base"},
                 "position":{"display":"main","x":-0.25,"y":1.1}}
              ],
              "desktopConfigurations": [
                {"name":"Team","pets":[{"slot":0,"outfit":{"characterId":"a","outfitId":"base"},
                 "position":{"x":0.5,"y":0.5},"activity":{"corner":-1}}]}
              ],
              "voiceFavorites":[{"characterId":"a","lineId":" "}],
              "rotationCandidates":[{"characterId":" ","outfitId":"base"}]
            }
            """);
        var store = new PetSettingsStore(SettingsPath);
        PetSettings settings = store.Load();
        Assert.IsNull(settings.DesktopLayout[0].Position);
        Assert.AreEqual(new ActivityArea(), settings.DesktopLayout[0].Activity);
        Assert.AreEqual(-0.25, settings.DesktopLayout[1].Position!.X);
        SavedPet pet = settings.DesktopConfigurations.Single().Pets.Single();
        Assert.IsNull(pet.Position);
        Assert.AreEqual(new ActivityArea(), pet.Activity);
        Assert.IsEmpty(settings.VoiceFavorites);
        Assert.IsEmpty(settings.RotationCandidates);
        Assert.IsTrue(store.TrySave(settings));

        string path = Path.Combine(_directory.FullName, "backup.json");
        await PersonalBackups.ExportAsync(path, store.Load(), CancellationToken.None);
        PersonalBackup backup = await PersonalBackups.ReadAsync(path, CancellationToken.None);
        Assert.AreEqual(new DesktopPosition("main", 0, 1), backup.Settings.DesktopLayout[1].Position);
    }
}
