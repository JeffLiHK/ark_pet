using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ArkPet.Windows.Prts;

internal sealed record PrtsAppStateSnapshot(
    IReadOnlyList<string> ActiveCharacterIds,
    bool ProactiveEnabled = true);

internal sealed record PrtsDialogueSession(
    string NodeId,
    IReadOnlyList<string> Lines,
    string? PortraitSlot,
    string? AudioSlot,
    IReadOnlyList<PrtsDialogueChoice> Choices,
    string Addressing = PrtsAddressing.Oracle);

internal sealed class PrtsTerminalEngine
{
    internal static readonly TimeSpan SharedIntrusionCooldown = TimeSpan.FromMinutes(30);
    internal static readonly TimeSpan PerEventIntrusionCooldown = TimeSpan.FromHours(12);
    internal const int DailyIntrusionCap = 3;
    internal const double DefaultNoticeOverrideProbability = 0.25;

    private readonly PrtsScript _script;
    private readonly Action<ConnectionMemory>? _onMemoryChanged;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<double> _randomRoll;
    private ConnectionMemory _memory;

    internal PrtsTerminalEngine(
        PrtsScript script,
        ConnectionMemoryStore store,
        Func<DateTimeOffset>? clock = null,
        Func<double>? randomRoll = null)
        : this(
            script,
            (store ?? throw new ArgumentNullException(nameof(store))).Load(),
            memory => store.TrySave(memory),
            clock,
            randomRoll)
    {
    }

    internal PrtsTerminalEngine(
        PrtsScript script,
        ConnectionMemory initialMemory,
        Action<ConnectionMemory>? onMemoryChanged = null,
        Func<DateTimeOffset>? clock = null,
        Func<double>? randomRoll = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(initialMemory);
        _script = script;
        _onMemoryChanged = onMemoryChanged;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _randomRoll = randomRoll ?? (() => Random.Shared.NextDouble());
        _memory = initialMemory;
    }

    internal ConnectionMemory Memory => _memory;

    internal PrtsDialogueSession OpenManualSession()
    {
        PrtsDialogueNode node = SelectManualEntryNode();
        DateTimeOffset now = _clock();

        CommitMemory(RecordSessionProgress(_memory, node.Id, now));
        return BuildSession(node);
    }

    internal PrtsDialogueSession? EvaluateProactiveIntrusion(PrtsAppStateSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.ProactiveEnabled)
        {
            return null;
        }

        DateTimeOffset now = _clock();
        if (!CanTriggerProactiveIntrusion(now))
        {
            return null;
        }

        PrtsDialogueNode? node = SelectIntrusionNode(state, now);
        if (node is null)
        {
            return null;
        }

        return RecordIntrusion(node, now);
    }

    internal string? EvaluateNoticeOverride(PrtsAppStateSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.ProactiveEnabled)
        {
            return null;
        }

        DateTimeOffset now = _clock();
        PrtsDialogueNode? node = SelectNoticeOverrideNode(now);
        if (node is null)
        {
            return null;
        }

        double probability = node.Probability ?? DefaultNoticeOverrideProbability;
        if (_randomRoll() >= probability)
        {
            return null;
        }

        PrtsDialogueSession session = RecordNoticeOverride(node, now);
        return string.Join("\n", session.Lines);
    }

    internal PrtsDialogueSession? SelectChoice(string nodeId, string choiceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(choiceId);

        PrtsDialogueNode? node = _script.FindNode(nodeId);
        if (node?.Choices is null)
        {
            return null;
        }

        PrtsDialogueChoice? choice = node.Choices.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, choiceId, StringComparison.Ordinal) &&
            IsChoiceAvailable(candidate, _memory));
        if (choice is null)
        {
            return null;
        }

        var choices = new Dictionary<string, string>(_memory.SelectedChoices, StringComparer.Ordinal)
        {
            [nodeId] = choice.Id
        };

        List<string> unlocked = [.. _memory.UnlockedNodeIds];
        string addressing = _memory.Addressing;

        if (choice.Effects is { } effects)
        {
            if (effects.UnlockNodeIds is not null)
            {
                unlocked = UnlockNodes(unlocked, effects.UnlockNodeIds);
            }

            if (effects.SetFlags is not null)
            {
                foreach (var (key, value) in effects.SetFlags)
                {
                    if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
                    {
                        choices[key] = value;
                    }
                }
            }

            if (effects.SetAddressing is not null && PrtsAddressing.IsValid(effects.SetAddressing))
            {
                addressing = effects.SetAddressing;
            }
        }

        PrtsDialogueNode? nextNode = string.IsNullOrWhiteSpace(choice.NextNodeId)
            ? null
            : _script.FindNode(choice.NextNodeId);

        if (nextNode is not null)
        {
            unlocked = UnlockNodes(unlocked, [nextNode.Id]);
        }

        CommitMemory(_memory with
        {
            Addressing = addressing,
            UnlockedNodeIds = unlocked,
            SelectedChoices = choices
        });

        return nextNode is null ? null : BuildSession(nextNode);
    }

    private bool CanTriggerProactiveIntrusion(DateTimeOffset now)
    {
        if (_memory.LastIntrusionUtc is { } lastUtc && now - lastUtc < SharedIntrusionCooldown)
        {
            return false;
        }

        string todayKey = FormatDateKey(now);
        if (string.Equals(_memory.DailyIntrusionDate, todayKey, StringComparison.Ordinal) &&
            _memory.DailyIntrusionCount >= DailyIntrusionCap)
        {
            return false;
        }

        return true;
    }

    private PrtsDialogueNode? SelectIntrusionNode(PrtsAppStateSnapshot state, DateTimeOffset now)
    {
        if (_memory.FirstContactUtc is null)
        {
            foreach (PrtsDialogueNode node in _script.Nodes)
            {
                if (string.Equals(node.IntrusionKind, PrtsIntrusionKinds.FirstContact, StringComparison.Ordinal) &&
                    IsNodeEligible(node, _memory))
                {
                    return node;
                }
            }
        }

        foreach (PrtsDialogueNode node in _script.Nodes)
        {
            if (string.Equals(node.IntrusionKind, PrtsIntrusionKinds.LateNight, StringComparison.Ordinal) &&
                IsWithinHourWindow(node, now.Hour) &&
                IsEventOffCooldown(node, now) &&
                IsNodeEligible(node, _memory))
            {
                return node;
            }
        }

        if (state.ActiveCharacterIds is { Count: > 0 })
        {
            foreach (PrtsDialogueNode node in _script.Nodes)
            {
                if (string.Equals(node.IntrusionKind, PrtsIntrusionKinds.CharacterPresence, StringComparison.Ordinal) &&
                    MatchesAnyCharacter(node.RequiredCharacterIds, state.ActiveCharacterIds) &&
                    IsEventOffCooldown(node, now) &&
                    IsNodeEligible(node, _memory))
                {
                    return node;
                }
            }
        }

        return null;
    }

    private PrtsDialogueNode? SelectNoticeOverrideNode(DateTimeOffset now)
    {
        foreach (PrtsDialogueNode node in _script.Nodes)
        {
            if (string.Equals(node.IntrusionKind, PrtsIntrusionKinds.NoticeOverride, StringComparison.Ordinal) &&
                IsEventOffCooldown(node, now) &&
                IsNodeEligible(node, _memory))
            {
                return node;
            }
        }

        return null;
    }

    private static bool MatchesAnyCharacter(
        IReadOnlyList<string>? requiredCharacterIds,
        IReadOnlyList<string> activeCharacterIds)
    {
        if (requiredCharacterIds is null || requiredCharacterIds.Count == 0)
        {
            return false;
        }

        foreach (string activeId in activeCharacterIds)
        {
            if (string.IsNullOrWhiteSpace(activeId))
            {
                continue;
            }

            foreach (string requiredId in requiredCharacterIds)
            {
                if (string.Equals(activeId, requiredId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool IsEventOffCooldown(PrtsDialogueNode node, DateTimeOffset now)
    {
        if (_memory.LastIntrusionByKindUtc is null)
        {
            return true;
        }

        string eventKey = GetIntrusionEventKey(node);
        return !_memory.LastIntrusionByKindUtc.TryGetValue(eventKey, out DateTimeOffset lastUtc) ||
               now - lastUtc >= PerEventIntrusionCooldown;
    }

    private static bool IsWithinHourWindow(PrtsDialogueNode node, int hour)
    {
        int start = node.HourStart ?? 0;
        int end = node.HourEnd ?? 5;
        if (start <= end)
        {
            return hour >= start && hour < end;
        }

        return hour >= start || hour < end;
    }

    private PrtsDialogueSession RecordIntrusion(PrtsDialogueNode node, DateTimeOffset now)
    {
        string todayKey = FormatDateKey(now);
        int dailyCount = string.Equals(_memory.DailyIntrusionDate, todayKey, StringComparison.Ordinal)
            ? _memory.DailyIntrusionCount + 1
            : 1;

        ConnectionMemory updated = RecordSessionProgress(_memory, node.Id, now) with
        {
            LastIntrusionUtc = now,
            LastIntrusionByKindUtc = RecordIntrusionKindTimestamp(_memory.LastIntrusionByKindUtc, node, now),
            DailyIntrusionDate = todayKey,
            DailyIntrusionCount = dailyCount
        };
        CommitMemory(updated);

        return BuildSession(node);
    }

    private PrtsDialogueSession RecordNoticeOverride(PrtsDialogueNode node, DateTimeOffset now)
    {
        ConnectionMemory updated = _memory with
        {
            UnlockedNodeIds = UnlockNodes(_memory.UnlockedNodeIds, [node.Id]),
            LastIntrusionByKindUtc = RecordIntrusionKindTimestamp(_memory.LastIntrusionByKindUtc, node, now)
        };
        CommitMemory(updated);

        return BuildSession(node);
    }

    private void CommitMemory(ConnectionMemory updated)
    {
        _memory = updated;
        _onMemoryChanged?.Invoke(_memory);
    }

    private static ConnectionMemory RecordSessionProgress(
        ConnectionMemory memory,
        string unlockedNodeId,
        DateTimeOffset now) =>
        memory with
        {
            FirstContactUtc = memory.FirstContactUtc ?? now,
            InteractionCount = memory.InteractionCount < int.MaxValue ? memory.InteractionCount + 1 : int.MaxValue,
            UnlockedNodeIds = UnlockNodes(memory.UnlockedNodeIds, [unlockedNodeId])
        };

    private static Dictionary<string, DateTimeOffset> RecordIntrusionKindTimestamp(
        IReadOnlyDictionary<string, DateTimeOffset>? existing,
        PrtsDialogueNode node,
        DateTimeOffset now)
    {
        var byKind = new Dictionary<string, DateTimeOffset>(
            existing ?? new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal),
            StringComparer.Ordinal);
        string eventKey = GetIntrusionEventKey(node);
        if (!string.IsNullOrEmpty(eventKey))
        {
            byKind[eventKey] = now;
        }

        return byKind;
    }

    private static string GetIntrusionEventKey(PrtsDialogueNode node)
    {
        if (string.Equals(node.IntrusionKind, PrtsIntrusionKinds.CharacterPresence, StringComparison.Ordinal))
        {
            return $"{node.IntrusionKind}:{node.Id}";
        }

        return node.IntrusionKind ?? node.Id;
    }

    private static string FormatDateKey(DateTimeOffset timestamp) =>
        timestamp.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private PrtsDialogueNode SelectManualEntryNode()
    {
        if (_memory.SelectedChoices.Count > 0)
        {
            foreach (PrtsDialogueNode candidate in _script.Nodes)
            {
                if (candidate.IsResumeNode && IsNodeEligible(candidate, _memory))
                {
                    return candidate;
                }
            }
        }

        return _script.FindNode(_script.EntryNodeId) ?? _script.Nodes[0];
    }

    private PrtsDialogueSession BuildSession(PrtsDialogueNode node)
    {
        string addressing = PrtsAddressing.Normalize(_memory.Addressing);
        string interactionCount = _memory.InteractionCount.ToString(CultureInfo.InvariantCulture);
        int days = _memory.FirstContactUtc is { } firstContact
            ? Math.Max(0, (int)(_clock() - firstContact).TotalDays)
            : 0;
        string connectionDays = days.ToString(CultureInfo.InvariantCulture);

        string[] lines = node.Lines
            .Select(line => line
                .Replace("{addressing}", addressing, StringComparison.Ordinal)
                .Replace("{interactionCount}", interactionCount, StringComparison.Ordinal)
                .Replace("{connectionDays}", connectionDays, StringComparison.Ordinal))
            .ToArray();
        PrtsDialogueChoice[] availableChoices = (node.Choices ?? [])
            .Where(choice => IsChoiceAvailable(choice, _memory))
            .ToArray();

        return new PrtsDialogueSession(
            node.Id,
            lines,
            node.PortraitSlot,
            node.AudioSlot,
            availableChoices,
            addressing);
    }

    private static bool IsNodeEligible(PrtsDialogueNode node, ConnectionMemory memory)
    {
        if (!MatchesCondition(node.RequiredAddressing, node.RequiredFlags, memory))
        {
            return false;
        }

        if (node.RequiredUnlockedNodeIds is not null)
        {
            foreach (string requiredId in node.RequiredUnlockedNodeIds)
            {
                if (!memory.UnlockedNodeIds.Contains(requiredId, StringComparer.Ordinal))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsChoiceAvailable(PrtsDialogueChoice choice, ConnectionMemory memory) =>
        MatchesCondition(choice.RequiredAddressing, choice.RequiredFlags, memory);

    private static bool MatchesCondition(
        string? requiredAddressing,
        IReadOnlyDictionary<string, string>? requiredFlags,
        ConnectionMemory memory)
    {
        if (requiredAddressing is not null &&
            !string.Equals(requiredAddressing, memory.Addressing, StringComparison.Ordinal))
        {
            return false;
        }

        return MatchesFlags(requiredFlags, memory.SelectedChoices);
    }

    private static bool MatchesFlags(
        IReadOnlyDictionary<string, string>? requiredFlags,
        IReadOnlyDictionary<string, string> selectedChoices)
    {
        if (requiredFlags is null)
        {
            return true;
        }

        foreach (var (key, expectedValue) in requiredFlags)
        {
            if (!selectedChoices.TryGetValue(key, out string? actualValue) ||
                !string.Equals(actualValue, expectedValue, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static List<string> UnlockNodes(IReadOnlyList<string> existing, IEnumerable<string> additions)
    {
        List<string> result = [.. existing];
        foreach (string id in additions)
        {
            if (!string.IsNullOrWhiteSpace(id) && !result.Contains(id, StringComparer.Ordinal))
            {
                result.Add(id);
            }
        }

        return result;
    }
}
