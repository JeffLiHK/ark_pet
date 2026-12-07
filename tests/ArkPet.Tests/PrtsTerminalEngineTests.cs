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

    [TestMethod]
    public void EvaluateProactiveIntrusion_FirstContact_TriggersOnceAndPersistsMemory()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string memoryPath = Path.Combine(directory, "prts-memory.json");
            PrtsScript script = PrtsScriptLoader.LoadEmbedded();
            var now = new DateTimeOffset(2026, 12, 7, 14, 0, 0, TimeSpan.FromHours(8));
            var engine = new PrtsTerminalEngine(script, new ConnectionMemoryStore(memoryPath), () => now);

            PrtsDialogueSession? session = engine.EvaluateProactiveIntrusion(
                new PrtsAppStateSnapshot(ActiveCharacterIds: [], ProactiveEnabled: true));

            Assert.IsNotNull(session);
            Assert.AreEqual("first_contact", session.NodeId);
            Assert.AreEqual(now, engine.Memory.FirstContactUtc);
            Assert.AreEqual(now, engine.Memory.LastIntrusionUtc);
            Assert.AreEqual("2026-12-07", engine.Memory.DailyIntrusionDate);
            Assert.AreEqual(1, engine.Memory.DailyIntrusionCount);
            Assert.AreEqual(1, engine.Memory.InteractionCount);

            now = now.AddHours(2);
            PrtsDialogueSession? secondAttempt = engine.EvaluateProactiveIntrusion(
                new PrtsAppStateSnapshot(ActiveCharacterIds: [], ProactiveEnabled: true));
            Assert.IsNull(secondAttempt);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void EvaluateProactiveIntrusion_WhenProactiveDisabled_ReturnsNullWhileManualSessionStillWorks()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string memoryPath = Path.Combine(directory, "prts-memory.json");
            PrtsScript script = PrtsScriptLoader.LoadEmbedded();
            var now = new DateTimeOffset(2026, 12, 7, 1, 30, 0, TimeSpan.FromHours(8));
            var engine = new PrtsTerminalEngine(script, new ConnectionMemoryStore(memoryPath), () => now);

            PrtsDialogueSession? suppressed = engine.EvaluateProactiveIntrusion(
                new PrtsAppStateSnapshot(ActiveCharacterIds: ["002-amiya"], ProactiveEnabled: false));
            Assert.IsNull(suppressed);
            Assert.IsNull(engine.Memory.FirstContactUtc);
            Assert.AreEqual(0, engine.Memory.DailyIntrusionCount);

            PrtsDialogueSession manual = engine.OpenManualSession();
            Assert.AreEqual("first_contact", manual.NodeId);
            Assert.AreEqual(1, engine.Memory.InteractionCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void EvaluateProactiveIntrusion_LateNightHours_TriggersOnlyBetweenMidnightAndFiveAm()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string memoryPath = Path.Combine(directory, "prts-memory.json");
            PrtsScript script = PrtsScriptLoader.LoadEmbedded();
            DateTimeOffset now = new(2026, 12, 7, 14, 0, 0, TimeSpan.FromHours(8));
            var engine = new PrtsTerminalEngine(script, new ConnectionMemoryStore(memoryPath), () => now);
            engine.OpenManualSession();

            PrtsDialogueSession? daytime = engine.EvaluateProactiveIntrusion(
                new PrtsAppStateSnapshot(ActiveCharacterIds: [], ProactiveEnabled: true));
            Assert.IsNull(daytime);

            now = new DateTimeOffset(2026, 12, 8, 2, 15, 0, TimeSpan.FromHours(8));
            PrtsDialogueSession? lateNight = engine.EvaluateProactiveIntrusion(
                new PrtsAppStateSnapshot(ActiveCharacterIds: [], ProactiveEnabled: true));
            Assert.IsNotNull(lateNight);
            Assert.AreEqual("intrusion_late_night", lateNight.NodeId);
            Assert.AreEqual(now, engine.Memory.LastIntrusionByKindUtc![PrtsIntrusionKinds.LateNight]);

            now = new DateTimeOffset(2026, 12, 9, 5, 0, 0, TimeSpan.FromHours(8));
            PrtsDialogueSession? fiveAm = engine.EvaluateProactiveIntrusion(
                new PrtsAppStateSnapshot(ActiveCharacterIds: [], ProactiveEnabled: true));
            Assert.IsNull(fiveAm);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void EvaluateProactiveIntrusion_CharacterPresence_TriggersForAmiyaAndKaltsitAndIgnoresOtherCharacters()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string memoryPath = Path.Combine(directory, "prts-memory.json");
            PrtsScript script = PrtsScriptLoader.LoadEmbedded();
            DateTimeOffset now = new(2026, 12, 7, 15, 0, 0, TimeSpan.FromHours(8));
            var engine = new PrtsTerminalEngine(script, new ConnectionMemoryStore(memoryPath), () => now);
            engine.OpenManualSession();

            PrtsDialogueSession? other = engine.EvaluateProactiveIntrusion(
                new PrtsAppStateSnapshot(ActiveCharacterIds: ["101-texas"], ProactiveEnabled: true));
            Assert.IsNull(other);

            PrtsDialogueSession? amiya = engine.EvaluateProactiveIntrusion(
                new PrtsAppStateSnapshot(ActiveCharacterIds: ["002-amiya"], ProactiveEnabled: true));
            Assert.IsNotNull(amiya);
            Assert.AreEqual("intrusion_amiya", amiya.NodeId);

            now = now.AddMinutes(31);
            PrtsDialogueSession? kaltsit = engine.EvaluateProactiveIntrusion(
                new PrtsAppStateSnapshot(ActiveCharacterIds: ["003-kalts"], ProactiveEnabled: true));
            Assert.IsNotNull(kaltsit);
            Assert.AreEqual("intrusion_kaltsit", kaltsit.NodeId);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void EvaluateProactiveIntrusion_EnforcesSharedCooldownBetweenDifferentTriggers()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string memoryPath = Path.Combine(directory, "prts-memory.json");
            PrtsScript script = PrtsScriptLoader.LoadEmbedded();
            DateTimeOffset now = new(2026, 12, 7, 1, 0, 0, TimeSpan.FromHours(8));
            var engine = new PrtsTerminalEngine(script, new ConnectionMemoryStore(memoryPath), () => now);

            PrtsDialogueSession? first = engine.EvaluateProactiveIntrusion(
                new PrtsAppStateSnapshot(ActiveCharacterIds: ["002-amiya"], ProactiveEnabled: true));
            Assert.IsNotNull(first);
            Assert.AreEqual("first_contact", first.NodeId);

            now = now.AddMinutes(10);
            PrtsDialogueSession? duringCooldown = engine.EvaluateProactiveIntrusion(
                new PrtsAppStateSnapshot(ActiveCharacterIds: ["002-amiya"], ProactiveEnabled: true));
            Assert.IsNull(duringCooldown);

            now = now.AddMinutes(25);
            PrtsDialogueSession? afterCooldown = engine.EvaluateProactiveIntrusion(
                new PrtsAppStateSnapshot(ActiveCharacterIds: ["002-amiya"], ProactiveEnabled: true));
            Assert.IsNotNull(afterCooldown);
            Assert.AreEqual("intrusion_late_night", afterCooldown.NodeId);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void EvaluateProactiveIntrusion_EnforcesDailyCapAndResetsOnNextDay()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string memoryPath = Path.Combine(directory, "prts-memory.json");
            PrtsScript script = PrtsScriptLoader.LoadEmbedded();
            DateTimeOffset now = new(2026, 12, 7, 1, 0, 0, TimeSpan.FromHours(8));
            var engine = new PrtsTerminalEngine(script, new ConnectionMemoryStore(memoryPath), () => now);

            Assert.IsNotNull(engine.EvaluateProactiveIntrusion(new PrtsAppStateSnapshot([], ProactiveEnabled: true)));
            now = now.AddMinutes(35);
            Assert.IsNotNull(engine.EvaluateProactiveIntrusion(new PrtsAppStateSnapshot([], ProactiveEnabled: true)));
            now = now.AddMinutes(35);
            Assert.IsNotNull(engine.EvaluateProactiveIntrusion(new PrtsAppStateSnapshot(["002-amiya"], ProactiveEnabled: true)));
            Assert.AreEqual(3, engine.Memory.DailyIntrusionCount);

            now = now.AddHours(1);
            PrtsDialogueSession? capped = engine.EvaluateProactiveIntrusion(
                new PrtsAppStateSnapshot(["003-kalts"], ProactiveEnabled: true));
            Assert.IsNull(capped);
            Assert.AreEqual(3, engine.Memory.DailyIntrusionCount);

            now = new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.FromHours(8));
            PrtsDialogueSession? nextDay = engine.EvaluateProactiveIntrusion(
                new PrtsAppStateSnapshot(["003-kalts"], ProactiveEnabled: true));
            Assert.IsNotNull(nextDay);
            Assert.AreEqual("intrusion_kaltsit", nextDay.NodeId);
            Assert.AreEqual("2026-12-08", engine.Memory.DailyIntrusionDate);
            Assert.AreEqual(1, engine.Memory.DailyIntrusionCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void EvaluateNoticeOverride_WhenRollSucceeds_ReturnsOverrideNoteWithoutConsumingFirstContactOrPopupQuota()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string memoryPath = Path.Combine(directory, "prts-memory.json");
            PrtsScript script = PrtsScriptLoader.LoadEmbedded();
            var now = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.FromHours(8));
            var engine = new PrtsTerminalEngine(
                script,
                new ConnectionMemoryStore(memoryPath),
                () => now,
                randomRoll: () => 0.0);

            string? note = engine.EvaluateNoticeOverride(
                new PrtsAppStateSnapshot(ActiveCharacterIds: [], ProactiveEnabled: true));

            Assert.IsNotNull(note);
            Assert.IsTrue(note.Contains("PRTS", StringComparison.Ordinal));
            Assert.IsTrue(note.Contains("預言家", StringComparison.Ordinal));
            Assert.IsNull(engine.Memory.FirstContactUtc);
            Assert.IsNull(engine.Memory.LastIntrusionUtc);
            Assert.IsNull(engine.Memory.DailyIntrusionDate);
            Assert.AreEqual(0, engine.Memory.DailyIntrusionCount);
            Assert.AreEqual(now, engine.Memory.LastIntrusionByKindUtc![PrtsIntrusionKinds.NoticeOverride]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void EvaluateNoticeOverride_WhenRollExceedsProbability_ReturnsNullWithoutRecordingCooldown()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string memoryPath = Path.Combine(directory, "prts-memory.json");
            PrtsScript script = PrtsScriptLoader.LoadEmbedded();
            var now = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.FromHours(8));
            double roll = 0.25;
            var engine = new PrtsTerminalEngine(
                script,
                new ConnectionMemoryStore(memoryPath),
                () => now,
                randomRoll: () => roll);

            string? skipped = engine.EvaluateNoticeOverride(
                new PrtsAppStateSnapshot(ActiveCharacterIds: [], ProactiveEnabled: true));

            Assert.IsNull(skipped);
            Assert.IsNull(engine.Memory.LastIntrusionUtc);
            Assert.AreEqual(0, engine.Memory.DailyIntrusionCount);

            roll = 0.24;
            string? triggered = engine.EvaluateNoticeOverride(
                new PrtsAppStateSnapshot(ActiveCharacterIds: [], ProactiveEnabled: true));
            Assert.IsNotNull(triggered);
            Assert.AreEqual(0, engine.Memory.DailyIntrusionCount);
            Assert.AreEqual(now, engine.Memory.LastIntrusionByKindUtc![PrtsIntrusionKinds.NoticeOverride]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void EvaluateNoticeOverride_WhenProactiveDisabled_ReturnsNullWithoutConsumingRollOrMemory()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string memoryPath = Path.Combine(directory, "prts-memory.json");
            PrtsScript script = PrtsScriptLoader.LoadEmbedded();
            var now = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.FromHours(8));
            int rollCalls = 0;
            var engine = new PrtsTerminalEngine(
                script,
                new ConnectionMemoryStore(memoryPath),
                () => now,
                randomRoll: () =>
                {
                    rollCalls++;
                    return 0.0;
                });

            string? note = engine.EvaluateNoticeOverride(
                new PrtsAppStateSnapshot(ActiveCharacterIds: [], ProactiveEnabled: false));

            Assert.IsNull(note);
            Assert.AreEqual(0, rollCalls);
            Assert.IsNull(engine.Memory.LastIntrusionUtc);
            Assert.AreEqual(0, engine.Memory.DailyIntrusionCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void EvaluateNoticeOverride_UsesIndependentCooldownAndDoesNotBlockFirstContactOrDailyCap()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string memoryPath = Path.Combine(directory, "prts-memory.json");
            PrtsScript script = PrtsScriptLoader.LoadEmbedded();
            DateTimeOffset now = new(2026, 12, 7, 1, 0, 0, TimeSpan.FromHours(8));
            var engine = new PrtsTerminalEngine(
                script,
                new ConnectionMemoryStore(memoryPath),
                () => now,
                randomRoll: () => 0.0);

            // Startup notice_override triggers without setting FirstContactUtc or consuming popup quota.
            Assert.IsNotNull(engine.EvaluateNoticeOverride(new PrtsAppStateSnapshot([], ProactiveEnabled: true)));
            Assert.IsNull(engine.Memory.FirstContactUtc);
            Assert.IsNull(engine.Memory.LastIntrusionUtc);
            Assert.AreEqual(0, engine.Memory.DailyIntrusionCount);

            // Proactive first_contact still triggers immediately on the same startup.
            PrtsDialogueSession? firstContact = engine.EvaluateProactiveIntrusion(
                new PrtsAppStateSnapshot([], ProactiveEnabled: true));
            Assert.IsNotNull(firstContact);
            Assert.AreEqual("first_contact", firstContact.NodeId);
            Assert.AreEqual(1, engine.Memory.DailyIntrusionCount);

            // Within 12-hour per-event cooldown: notice_override is blocked even though proactive popups can still run.
            now = now.AddMinutes(35);
            Assert.IsNull(engine.EvaluateNoticeOverride(new PrtsAppStateSnapshot([], ProactiveEnabled: true)));
            Assert.IsNotNull(engine.EvaluateProactiveIntrusion(new PrtsAppStateSnapshot([], ProactiveEnabled: true)));
            now = now.AddMinutes(35);
            Assert.IsNotNull(engine.EvaluateProactiveIntrusion(new PrtsAppStateSnapshot(["002-amiya"], ProactiveEnabled: true)));
            Assert.AreEqual(3, engine.Memory.DailyIntrusionCount);

            // After 12+ hours on the same day, notice_override can trigger again even though popup daily cap (3) is reached.
            now = now.AddHours(13);
            Assert.IsNull(engine.EvaluateProactiveIntrusion(new PrtsAppStateSnapshot(["003-kalts"], ProactiveEnabled: true)));
            Assert.IsNotNull(engine.EvaluateNoticeOverride(new PrtsAppStateSnapshot([], ProactiveEnabled: true)));
            Assert.AreEqual(3, engine.Memory.DailyIntrusionCount);
            Assert.AreEqual(now, engine.Memory.LastIntrusionByKindUtc![PrtsIntrusionKinds.NoticeOverride]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void OpenManualSession_ResumeNode_InterpolatesInteractionCountAndConnectionDays()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string memoryPath = Path.Combine(directory, "prts-memory.json");
            PrtsScript script = PrtsScriptLoader.LoadEmbedded();
            DateTimeOffset firstContact = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
            DateTimeOffset now = firstContact;
            var engine = new PrtsTerminalEngine(script, new ConnectionMemoryStore(memoryPath), () => now);

            engine.OpenManualSession();
            engine.SelectChoice("first_contact", "shift_doctor");

            now = firstContact.AddDays(5);
            PrtsDialogueSession resumed = engine.OpenManualSession();

            Assert.AreEqual("resume_doctor", resumed.NodeId);
            Assert.IsTrue(resumed.Lines[0].Contains("博士", StringComparison.Ordinal));
            Assert.IsTrue(resumed.Lines[0].Contains("5", StringComparison.Ordinal));
            Assert.IsTrue(resumed.Lines[0].Contains("2", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void PrtsTerminalEngine_WithInMemoryStateAndSaveCallback_InvokesCallbackWithoutDirectStoreIo()
    {
        PrtsScript script = PrtsScriptLoader.LoadEmbedded();
        DateTimeOffset now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        List<ConnectionMemory> snapshots = [];
        var engine = new PrtsTerminalEngine(
            script,
            ConnectionMemory.CreateEmpty(),
            onMemoryChanged: saved => snapshots.Add(saved),
            clock: () => now);

        engine.OpenManualSession();
        engine.SelectChoice("first_contact", "shift_doctor");

        Assert.AreEqual(2, snapshots.Count);
        Assert.AreEqual(1, snapshots[0].InteractionCount);
        Assert.AreEqual(PrtsAddressing.Doctor, snapshots[1].Addressing);
    }

    private static string CreateTemporaryDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "ArkPet.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
