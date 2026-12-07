using System;
using System.Collections.Generic;
using System.Linq;

namespace ArkPet.Windows.Prts;

internal sealed record PrtsDialogueSession(
    string NodeId,
    IReadOnlyList<string> Lines,
    string? PortraitSlot,
    string? AudioSlot,
    IReadOnlyList<PrtsDialogueChoice> Choices);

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
        PrtsDialogueNode node = _script.FindNode(_script.EntryNodeId) ?? _script.Nodes[0];
        DateTimeOffset now = _clock();

        List<string> unlocked = [.. _memory.UnlockedNodeIds];
        if (!unlocked.Contains(node.Id, StringComparer.Ordinal))
        {
            unlocked.Add(node.Id);
        }

        _memory = _memory with
        {
            FirstContactUtc = _memory.FirstContactUtc ?? now,
            InteractionCount = _memory.InteractionCount < int.MaxValue ? _memory.InteractionCount + 1 : int.MaxValue,
            UnlockedNodeIds = unlocked
        };
        _store.TrySave(_memory);

        return new PrtsDialogueSession(
            node.Id,
            node.Lines,
            node.PortraitSlot,
            node.AudioSlot,
            node.Choices ?? []);
    }
}
