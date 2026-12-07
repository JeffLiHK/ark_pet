using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace ArkPet.Windows.Prts;

internal sealed record PrtsDialogueChoice(
    string Id,
    string Label,
    string? NextNodeId = null);

internal sealed record PrtsDialogueNode(
    string Id,
    IReadOnlyList<string> Lines,
    string? PortraitSlot = null,
    string? AudioSlot = null,
    IReadOnlyList<PrtsDialogueChoice>? Choices = null);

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

        return script;
    }
}
