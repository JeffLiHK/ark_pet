using System;
using System.Collections.Generic;
using System.Linq;

namespace ArkPet.Windows.Prts;

internal sealed record PrtsDialogueSession(
    string NodeId,
    IReadOnlyList<string> Lines,
    string? PortraitSlot,
    string? AudioSlot,
    IReadOnlyList<PrtsDialogueChoice> Choices,
    string Addressing = PrtsAddressing.Oracle);

internal sealed class PrtsTerminalEngine
{
    private readonly PrtsScript _script;
    private readonly ConnectionMemoryStore _store;
    private readonly Func<DateTimeOffset> _clock;
    private ConnectionMemory _memory;

    internal PrtsTerminalEngine(PrtsScript script, ConnectionMemoryStore store, Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(store);
        _script = script;
        _store = store;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _memory = store.Load();
    }

    internal ConnectionMemory Memory => _memory;

    internal PrtsDialogueSession OpenManualSession()
    {
        PrtsDialogueNode node = SelectManualEntryNode();
        DateTimeOffset now = _clock();

        List<string> unlocked = UnlockNodes(_memory.UnlockedNodeIds, [node.Id]);
        _memory = _memory with
        {
            FirstContactUtc = _memory.FirstContactUtc ?? now,
            InteractionCount = _memory.InteractionCount < int.MaxValue ? _memory.InteractionCount + 1 : int.MaxValue,
            UnlockedNodeIds = unlocked
        };
        _store.TrySave(_memory);

        return BuildSession(node);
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

        _memory = _memory with
        {
            Addressing = addressing,
            UnlockedNodeIds = unlocked,
            SelectedChoices = choices
        };
        _store.TrySave(_memory);

        return nextNode is null ? null : BuildSession(nextNode);
    }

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
        string[] lines = node.Lines
            .Select(line => line.Replace("{addressing}", addressing, StringComparison.Ordinal))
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
        if (node.RequiredAddressing is not null &&
            !string.Equals(node.RequiredAddressing, memory.Addressing, StringComparison.Ordinal))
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

        return MatchesFlags(node.RequiredFlags, memory.SelectedChoices);
    }

    private static bool IsChoiceAvailable(PrtsDialogueChoice choice, ConnectionMemory memory)
    {
        if (choice.RequiredAddressing is not null &&
            !string.Equals(choice.RequiredAddressing, memory.Addressing, StringComparison.Ordinal))
        {
            return false;
        }

        return MatchesFlags(choice.RequiredFlags, memory.SelectedChoices);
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
