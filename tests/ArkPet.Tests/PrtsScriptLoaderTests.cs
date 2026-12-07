using System;
using System.IO;
using System.Linq;
using ArkPet.Windows.Prts;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ArkPet.Tests;

[TestClass]
public sealed class PrtsScriptLoaderTests
{
    [TestMethod]
    public void LoadEmbedded_ReturnsValidScriptWithEntryNode()
    {
        PrtsScript script = PrtsScriptLoader.LoadEmbedded();

        Assert.AreEqual(1, script.SchemaVersion);
        Assert.IsFalse(string.IsNullOrWhiteSpace(script.EntryNodeId));
        Assert.IsTrue(script.Nodes.Count > 0);

        PrtsDialogueNode? entry = script.Nodes.FirstOrDefault(node =>
            string.Equals(node.Id, script.EntryNodeId, StringComparison.Ordinal));
        Assert.IsNotNull(entry);
        Assert.IsTrue(entry.Lines.Count > 0);
        Assert.IsTrue(entry.Lines.All(line => !string.IsNullOrWhiteSpace(line)));
    }

    [TestMethod]
    public void LoadEmbedded_ContainsBranchingChoicesAndAddressingShift()
    {
        PrtsScript script = PrtsScriptLoader.LoadEmbedded();

        PrtsDialogueNode entry = script.FindNode(script.EntryNodeId)!;
        Assert.IsNotNull(entry.Choices);
        Assert.IsTrue(entry.Choices.Count >= 2);
        Assert.IsTrue(script.Nodes.Any(node =>
            node.Choices is not null &&
            node.Choices.Any(choice => string.Equals(choice.Effects?.SetAddressing, PrtsAddressing.Doctor, StringComparison.Ordinal))));
    }

    [TestMethod]
    public void Parse_WhenChoiceReferencesUnknownNextNode_ThrowsInvalidDataException()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "entryNodeId": "start",
          "nodes": [
            {
              "id": "start",
              "lines": [ "hello" ],
              "choices": [
                { "id": "c1", "label": "go", "nextNodeId": "missing_node" }
              ]
            }
          ]
        }
        """;

        Assert.ThrowsException<InvalidDataException>(() => PrtsScriptLoader.Parse(json));
    }

    [TestMethod]
    public void Parse_WhenChoiceSetsInvalidAddressing_ThrowsInvalidDataException()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "entryNodeId": "start",
          "nodes": [
            {
              "id": "start",
              "lines": [ "hello" ],
              "choices": [
                {
                  "id": "c1",
                  "label": "go",
                  "effects": { "setAddressing": "Commander" }
                }
              ]
            }
          ]
        }
        """;

        Assert.ThrowsException<InvalidDataException>(() => PrtsScriptLoader.Parse(json));
    }

    [TestMethod]
    public void LoadEmbedded_ContainsIntrusionNodesForFirstContactLateNightAndCharacters()
    {
        PrtsScript script = PrtsScriptLoader.LoadEmbedded();

        Assert.IsTrue(script.Nodes.Any(node =>
            string.Equals(node.IntrusionKind, PrtsIntrusionKinds.FirstContact, StringComparison.Ordinal)));
        Assert.IsTrue(script.Nodes.Any(node =>
            string.Equals(node.IntrusionKind, PrtsIntrusionKinds.LateNight, StringComparison.Ordinal) &&
            node.HourStart == 0 &&
            node.HourEnd == 5));
        Assert.IsTrue(script.Nodes.Any(node =>
            string.Equals(node.IntrusionKind, PrtsIntrusionKinds.CharacterPresence, StringComparison.Ordinal) &&
            node.RequiredCharacterIds is not null &&
            node.RequiredCharacterIds.Contains("002-amiya", StringComparer.OrdinalIgnoreCase)));
        Assert.IsTrue(script.Nodes.Any(node =>
            string.Equals(node.IntrusionKind, PrtsIntrusionKinds.CharacterPresence, StringComparison.Ordinal) &&
            node.RequiredCharacterIds is not null &&
            node.RequiredCharacterIds.Contains("003-kalts", StringComparer.OrdinalIgnoreCase)));
        Assert.IsTrue(script.Nodes.Any(node =>
            string.Equals(node.IntrusionKind, PrtsIntrusionKinds.NoticeOverride, StringComparison.Ordinal) &&
            node.Probability is > 0.0 and <= 1.0));
    }

    [TestMethod]
    public void Parse_WhenIntrusionKindIsInvalid_ThrowsInvalidDataException()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "entryNodeId": "start",
          "nodes": [
            {
              "id": "start",
              "lines": [ "hello" ],
              "intrusionKind": "unknown_event"
            }
          ]
        }
        """;

        Assert.ThrowsException<InvalidDataException>(() => PrtsScriptLoader.Parse(json));
    }

    [TestMethod]
    public void Parse_WhenProbabilityIsOutOfRange_ThrowsInvalidDataException()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "entryNodeId": "start",
          "nodes": [
            {
              "id": "start",
              "lines": [ "hello" ],
              "intrusionKind": "notice_override",
              "probability": 1.5
            }
          ]
        }
        """;

        Assert.ThrowsException<InvalidDataException>(() => PrtsScriptLoader.Parse(json));
    }
}
