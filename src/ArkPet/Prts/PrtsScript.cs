using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace ArkPet.Windows.Prts;

internal static class PrtsIntrusionKinds
{
    internal const string FirstContact = "first_contact";
    internal const string LateNight = "late_night";
    internal const string CharacterPresence = "character_presence";
    internal const string NoticeOverride = "notice_override";

    internal static bool IsValid(string? value) =>
        string.Equals(value, FirstContact, StringComparison.Ordinal) ||
        string.Equals(value, LateNight, StringComparison.Ordinal) ||
        string.Equals(value, CharacterPresence, StringComparison.Ordinal) ||
        string.Equals(value, NoticeOverride, StringComparison.Ordinal);
}

internal sealed record PrtsChoiceEffects(
    IReadOnlyList<string>? UnlockNodeIds = null,
    IReadOnlyDictionary<string, string>? SetFlags = null,
    string? SetAddressing = null);

internal sealed record PrtsDialogueChoice(
    string Id,
    string Label,
    string? NextNodeId = null,
    string? RequiredAddressing = null,
    IReadOnlyDictionary<string, string>? RequiredFlags = null,
    PrtsChoiceEffects? Effects = null);

internal sealed record PrtsDialogueNode(
    string Id,
    IReadOnlyList<string> Lines,
    string? PortraitSlot = null,
    string? AudioSlot = null,
    IReadOnlyList<PrtsDialogueChoice>? Choices = null,
    bool IsResumeNode = false,
    string? RequiredAddressing = null,
    IReadOnlyList<string>? RequiredUnlockedNodeIds = null,
    IReadOnlyDictionary<string, string>? RequiredFlags = null,
    string? IntrusionKind = null,
    IReadOnlyList<string>? RequiredCharacterIds = null,
    int? HourStart = null,
    int? HourEnd = null,
    double? Probability = null);

internal sealed record PrtsScript(
    int SchemaVersion,
    string EntryNodeId,
    IReadOnlyList<PrtsDialogueNode> Nodes)
{
    internal PrtsDialogueNode? FindNode(string id)
    {
        foreach (PrtsDialogueNode node in Nodes)
        {
            if (string.Equals(node.Id, id, StringComparison.Ordinal))
            {
                return node;
            }
        }

        return null;
    }
}

internal static class PrtsScriptLoader
{
    internal const int SupportedSchemaVersion = 1;
    private const string EmbeddedResourceName = "ArkPet.prts-script.json";
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    internal static PrtsScript LoadEmbedded()
    {
        Assembly assembly = typeof(PrtsScriptLoader).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidDataException($"Embedded PRTS script resource '{EmbeddedResourceName}' was not found.");
        return Parse(stream);
    }

    internal static PrtsScript Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        PrtsScript? script = JsonSerializer.Deserialize<PrtsScript>(json, SerializerOptions);
        return Validate(script);
    }

    internal static PrtsScript Parse(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        PrtsScript? script = JsonSerializer.Deserialize<PrtsScript>(stream, SerializerOptions);
        return Validate(script);
    }

    private static PrtsScript Validate(PrtsScript? script)
    {
        if (script is null)
        {
            throw new InvalidDataException("PRTS script JSON deserialized to null.");
        }

        if (script.SchemaVersion != SupportedSchemaVersion)
        {
            throw new InvalidDataException($"Unsupported PRTS script schemaVersion '{script.SchemaVersion}'.");
        }

        if (string.IsNullOrWhiteSpace(script.EntryNodeId))
        {
            throw new InvalidDataException("PRTS script entryNodeId must be non-empty.");
        }

        if (script.Nodes is null || script.Nodes.Count == 0)
        {
            throw new InvalidDataException("PRTS script must contain at least one dialogue node.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (PrtsDialogueNode node in script.Nodes)
        {
            if (node is null || string.IsNullOrWhiteSpace(node.Id))
            {
                throw new InvalidDataException("PRTS dialogue node id must be non-empty.");
            }

            if (!ids.Add(node.Id))
            {
                throw new InvalidDataException($"Duplicate PRTS dialogue node id '{node.Id}'.");
            }

            if (node.Lines is null || node.Lines.Count == 0)
            {
                throw new InvalidDataException($"PRTS dialogue node '{node.Id}' must contain at least one line.");
            }

            foreach (string line in node.Lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    throw new InvalidDataException($"PRTS dialogue node '{node.Id}' contains an empty line.");
                }
            }
        }

        if (!ids.Contains(script.EntryNodeId))
        {
            throw new InvalidDataException($"PRTS script entryNodeId '{script.EntryNodeId}' was not found in nodes.");
        }

        foreach (PrtsDialogueNode node in script.Nodes)
        {
            if (node.IntrusionKind is not null && !PrtsIntrusionKinds.IsValid(node.IntrusionKind))
            {
                throw new InvalidDataException($"PRTS dialogue node '{node.Id}' has invalid intrusionKind '{node.IntrusionKind}'.");
            }

            if (node.HourStart is < 0 or > 24 || node.HourEnd is < 0 or > 24)
            {
                throw new InvalidDataException($"PRTS dialogue node '{node.Id}' has out-of-range hour window.");
            }

            if (node.Probability is < 0.0 or > 1.0)
            {
                throw new InvalidDataException($"PRTS dialogue node '{node.Id}' has out-of-range probability.");
            }

            if (string.Equals(node.IntrusionKind, PrtsIntrusionKinds.CharacterPresence, StringComparison.Ordinal) &&
                (node.RequiredCharacterIds is null || node.RequiredCharacterIds.Count == 0))
            {
                throw new InvalidDataException($"PRTS dialogue node '{node.Id}' requires at least one requiredCharacterId.");
            }

            if (node.RequiredAddressing is not null && !PrtsAddressing.IsValid(node.RequiredAddressing))
            {
                throw new InvalidDataException($"PRTS dialogue node '{node.Id}' has invalid requiredAddressing '{node.RequiredAddressing}'.");
            }

            if (node.Choices is null)
            {
                continue;
            }

            var choiceIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (PrtsDialogueChoice choice in node.Choices)
            {
                if (choice is null || string.IsNullOrWhiteSpace(choice.Id) || string.IsNullOrWhiteSpace(choice.Label))
                {
                    throw new InvalidDataException($"PRTS dialogue node '{node.Id}' contains a choice with empty id or label.");
                }

                if (!choiceIds.Add(choice.Id))
                {
                    throw new InvalidDataException($"PRTS dialogue node '{node.Id}' contains duplicate choice id '{choice.Id}'.");
                }

                if (!string.IsNullOrWhiteSpace(choice.NextNodeId) && !ids.Contains(choice.NextNodeId))
                {
                    throw new InvalidDataException($"PRTS choice '{choice.Id}' on node '{node.Id}' references unknown nextNodeId '{choice.NextNodeId}'.");
                }

                if (choice.RequiredAddressing is not null && !PrtsAddressing.IsValid(choice.RequiredAddressing))
                {
                    throw new InvalidDataException($"PRTS choice '{choice.Id}' on node '{node.Id}' has invalid requiredAddressing '{choice.RequiredAddressing}'.");
                }

                if (choice.Effects?.SetAddressing is not null && !PrtsAddressing.IsValid(choice.Effects.SetAddressing))
                {
                    throw new InvalidDataException($"PRTS choice '{choice.Id}' on node '{node.Id}' has invalid setAddressing '{choice.Effects.SetAddressing}'.");
                }

                if (choice.Effects?.UnlockNodeIds is not null)
                {
                    foreach (string unlockId in choice.Effects.UnlockNodeIds)
                    {
                        if (string.IsNullOrWhiteSpace(unlockId) || !ids.Contains(unlockId))
                        {
                            throw new InvalidDataException($"PRTS choice '{choice.Id}' on node '{node.Id}' references unknown unlockNodeId '{unlockId}'.");
                        }
                    }
                }
            }
        }

        return script;
    }
}
