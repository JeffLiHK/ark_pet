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

    [TestMethod]
    public void SelectChoice_AdvancesBranchAndShiftsAddressingBetweenOracleAndDoctor()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string memoryPath = Path.Combine(directory, "prts-memory.json");
            PrtsScript script = PrtsScriptLoader.LoadEmbedded();
            var now = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);
            var engine = new PrtsTerminalEngine(script, new ConnectionMemoryStore(memoryPath), () => now);

            PrtsDialogueSession initial = engine.OpenManualSession();
            Assert.AreEqual(PrtsAddressing.Oracle, initial.Addressing);
            Assert.IsTrue(initial.Lines[0].Contains("預言家", StringComparison.Ordinal));

            PrtsDialogueSession? doctorBranch = engine.SelectChoice("first_contact", "shift_doctor");
            Assert.IsNotNull(doctorBranch);
            Assert.AreEqual("doctor_shift", doctorBranch.NodeId);
            Assert.AreEqual(PrtsAddressing.Doctor, doctorBranch.Addressing);
            Assert.IsTrue(doctorBranch.Lines[0].Contains("博士", StringComparison.Ordinal));
            Assert.AreEqual(PrtsAddressing.Doctor, engine.Memory.Addressing);
            Assert.AreEqual("shift_doctor", engine.Memory.SelectedChoices["first_contact"]);
            Assert.AreEqual("doctor", engine.Memory.SelectedChoices["stance"]);
            CollectionAssert.Contains(new List<string>(engine.Memory.UnlockedNodeIds), "doctor_shift");

            PrtsDialogueSession? oracleReturn = engine.SelectChoice("doctor_shift", "return_oracle");
            Assert.IsNotNull(oracleReturn);
            Assert.AreEqual("oracle_anchor", oracleReturn.NodeId);
            Assert.AreEqual(PrtsAddressing.Oracle, oracleReturn.Addressing);
            Assert.IsTrue(oracleReturn.Lines[0].Contains("預言家", StringComparison.Ordinal));
            Assert.AreEqual(PrtsAddressing.Oracle, engine.Memory.Addressing);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void OpenManualSession_AfterRestartWithSavedChoice_ResumesWithPersistedState()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string memoryPath = Path.Combine(directory, "prts-memory.json");
            PrtsScript script = PrtsScriptLoader.LoadEmbedded();
            var firstContact = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);
            var firstEngine = new PrtsTerminalEngine(script, new ConnectionMemoryStore(memoryPath), () => firstContact);

            firstEngine.OpenManualSession();
            firstEngine.SelectChoice("first_contact", "shift_doctor");

            DateTimeOffset later = firstContact.AddDays(1);
            var restartedEngine = new PrtsTerminalEngine(script, new ConnectionMemoryStore(memoryPath), () => later);
            PrtsDialogueSession resumed = restartedEngine.OpenManualSession();

            Assert.AreEqual("resume_doctor", resumed.NodeId);
            Assert.AreEqual(PrtsAddressing.Doctor, resumed.Addressing);
            Assert.IsTrue(resumed.Lines[0].Contains("博士", StringComparison.Ordinal));
            Assert.AreEqual(firstContact, restartedEngine.Memory.FirstContactUtc);
            Assert.AreEqual(2, restartedEngine.Memory.InteractionCount);
            CollectionAssert.Contains(new List<string>(restartedEngine.Memory.UnlockedNodeIds), "doctor_shift");
            CollectionAssert.Contains(new List<string>(restartedEngine.Memory.UnlockedNodeIds), "resume_doctor");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void OpenManualSession_WhenMemoryFileIsCorrupt_DoesNotCrashAndPreservesBackup()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string memoryPath = Path.Combine(directory, "prts-memory.json");
            const string corruptJson = "{ broken-memory";
            File.WriteAllText(memoryPath, corruptJson);
            PrtsScript script = PrtsScriptLoader.LoadEmbedded();
            var now = new DateTimeOffset(2026, 12, 7, 11, 0, 0, TimeSpan.Zero);

            var engine = new PrtsTerminalEngine(script, new ConnectionMemoryStore(memoryPath), () => now);
            PrtsDialogueSession session = engine.OpenManualSession();

            Assert.AreEqual("first_contact", session.NodeId);
            Assert.AreEqual(PrtsAddressing.Oracle, engine.Memory.Addressing);
            Assert.AreEqual(1, engine.Memory.InteractionCount);
            string[] backups = Directory.GetFiles(directory, "prts-memory.json.*.bak");
            Assert.AreEqual(1, backups.Length);
            Assert.AreEqual(corruptJson, File.ReadAllText(backups[0]));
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
