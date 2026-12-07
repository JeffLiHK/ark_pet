using System;
using System.Collections.Generic;
using System.IO;
using ArkPet.Windows.Prts;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ArkPet.Tests;

[TestClass]
public sealed class ConnectionMemoryStoreTests
{
    [TestMethod]
    public void Load_WhenMissing_ReturnsDefaultMemory()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string path = Path.Combine(directory, "prts-memory.json");
            var store = new ConnectionMemoryStore(path);

            ConnectionMemory memory = store.Load();

            Assert.AreEqual(ConnectionMemoryStore.SchemaVersion, memory.SchemaVersion);
            Assert.IsNull(memory.FirstContactUtc);
            Assert.AreEqual(0, memory.InteractionCount);
            Assert.AreEqual(0, memory.UnlockedNodeIds.Count);
            Assert.AreEqual(0, memory.SelectedChoices.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void TrySave_ThenLoad_RoundTripsMemoryAtomically()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string path = Path.Combine(directory, "prts-memory.json");
            var store = new ConnectionMemoryStore(path);
            var firstContact = new DateTimeOffset(2026, 12, 7, 8, 30, 0, TimeSpan.Zero);
            var expected = new ConnectionMemory(
                ConnectionMemoryStore.SchemaVersion,
                firstContact,
                InteractionCount: 3,
                UnlockedNodeIds: ["first_contact"],
                SelectedChoices: new Dictionary<string, string> { ["intro"] = "oracle" });

            bool saved = store.TrySave(expected);
            ConnectionMemory reloaded = new ConnectionMemoryStore(path).Load();

            Assert.IsTrue(saved);
            Assert.AreEqual(expected.SchemaVersion, reloaded.SchemaVersion);
            Assert.AreEqual(firstContact, reloaded.FirstContactUtc);
            Assert.AreEqual(3, reloaded.InteractionCount);
            CollectionAssert.AreEqual(new[] { "first_contact" }, new List<string>(reloaded.UnlockedNodeIds));
            Assert.AreEqual("oracle", reloaded.SelectedChoices["intro"]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void Load_WhenCorruptJson_ReturnsDefaultAndPreservesOriginalOnNextSave()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string path = Path.Combine(directory, "prts-memory.json");
            const string corruptContent = "{ not valid json";
            File.WriteAllText(path, corruptContent);
            var store = new ConnectionMemoryStore(path);

            ConnectionMemory loaded = store.Load();

            Assert.AreEqual(0, loaded.InteractionCount);
            Assert.IsTrue(store.TrySave(loaded with { InteractionCount = 1 }));

            string[] backups = Directory.GetFiles(directory, "prts-memory.json.*.bak");
            Assert.AreEqual(1, backups.Length);
            Assert.AreEqual(corruptContent, File.ReadAllText(backups[0]));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void Load_WhenIncompatibleSchemaVersion_ReturnsDefaultAndPreservesOriginalOnNextSave()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string path = Path.Combine(directory, "prts-memory.json");
            const string futureContent = "{\"schemaVersion\":99,\"interactionCount\":42,\"addressing\":\"博士\"}";
            File.WriteAllText(path, futureContent);
            var store = new ConnectionMemoryStore(path);

            ConnectionMemory loaded = store.Load();

            Assert.AreEqual(ConnectionMemoryStore.SchemaVersion, loaded.SchemaVersion);
            Assert.AreEqual(0, loaded.InteractionCount);
            Assert.AreEqual(PrtsAddressing.Oracle, loaded.Addressing);
            Assert.AreEqual(futureContent, File.ReadAllText(path));

            Assert.IsTrue(store.TrySave(loaded with { InteractionCount = 1 }));

            string[] backups = Directory.GetFiles(directory, "prts-memory.json.*.bak");
            Assert.AreEqual(1, backups.Length);
            Assert.AreEqual(futureContent, File.ReadAllText(backups[0]));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void TrySave_ThenLoad_PersistsAddressingState()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string path = Path.Combine(directory, "prts-memory.json");
            var store = new ConnectionMemoryStore(path);
            ConnectionMemory expected = ConnectionMemory.CreateEmpty() with
            {
                Addressing = PrtsAddressing.Doctor,
                InteractionCount = 2
            };

            Assert.IsTrue(store.TrySave(expected));
            ConnectionMemory reloaded = new ConnectionMemoryStore(path).Load();

            Assert.AreEqual(PrtsAddressing.Doctor, reloaded.Addressing);
            Assert.AreEqual(2, reloaded.InteractionCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void TrySave_ThenLoad_PersistsIntrusionTimestampsAndDailyCount()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string path = Path.Combine(directory, "prts-memory.json");
            var store = new ConnectionMemoryStore(path);
            var lastIntrusion = new DateTimeOffset(2026, 12, 7, 1, 30, 0, TimeSpan.FromHours(8));
            ConnectionMemory expected = ConnectionMemory.CreateEmpty() with
            {
                LastIntrusionUtc = lastIntrusion,
                LastIntrusionByKindUtc = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal)
                {
                    ["late_night"] = lastIntrusion
                },
                DailyIntrusionDate = "2026-12-07",
                DailyIntrusionCount = 2
            };

            Assert.IsTrue(store.TrySave(expected));
            ConnectionMemory reloaded = new ConnectionMemoryStore(path).Load();

            Assert.AreEqual(lastIntrusion, reloaded.LastIntrusionUtc);
            Assert.IsNotNull(reloaded.LastIntrusionByKindUtc);
            Assert.AreEqual(lastIntrusion, reloaded.LastIntrusionByKindUtc["late_night"]);
            Assert.AreEqual("2026-12-07", reloaded.DailyIntrusionDate);
            Assert.AreEqual(2, reloaded.DailyIntrusionCount);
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
