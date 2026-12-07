using System;
using System.Collections.Generic;
using System.IO;
using ArkPet.Windows.Prts;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ArkPet.Tests;

[TestClass]
public sealed class PrtsTerminalEngineTests
{
    [TestMethod]
    public void OpenManualSession_FirstContact_OutputsEntryDialogueAndPersistsMemory()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string memoryPath = Path.Combine(directory, "prts-memory.json");
            PrtsScript script = PrtsScriptLoader.LoadEmbedded();
            var firstContact = new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
            var engine = new PrtsTerminalEngine(script, new ConnectionMemoryStore(memoryPath), () => firstContact);

            PrtsDialogueSession session = engine.OpenManualSession();

            Assert.AreEqual(script.EntryNodeId, session.NodeId);
            Assert.IsTrue(session.Lines.Count > 0);
            Assert.AreEqual("priestess_default", session.PortraitSlot);
            Assert.AreEqual("prts_connect_01", session.AudioSlot);
            Assert.AreEqual(firstContact, engine.Memory.FirstContactUtc);
            Assert.AreEqual(1, engine.Memory.InteractionCount);
            CollectionAssert.AreEqual(new[] { script.EntryNodeId }, new List<string>(engine.Memory.UnlockedNodeIds));

            ConnectionMemory persisted = new ConnectionMemoryStore(memoryPath).Load();
            Assert.AreEqual(firstContact, persisted.FirstContactUtc);
            Assert.AreEqual(1, persisted.InteractionCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void OpenManualSession_SubsequentContact_IncrementsCountAndPreservesFirstContact()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string memoryPath = Path.Combine(directory, "prts-memory.json");
            PrtsScript script = PrtsScriptLoader.LoadEmbedded();
            var firstContact = new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
            DateTimeOffset current = firstContact;
            var engine = new PrtsTerminalEngine(script, new ConnectionMemoryStore(memoryPath), () => current);

            engine.OpenManualSession();
            current = firstContact.AddHours(2);
            engine.OpenManualSession();

            Assert.AreEqual(firstContact, engine.Memory.FirstContactUtc);
            Assert.AreEqual(2, engine.Memory.InteractionCount);
            Assert.AreEqual(1, engine.Memory.UnlockedNodeIds.Count);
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
