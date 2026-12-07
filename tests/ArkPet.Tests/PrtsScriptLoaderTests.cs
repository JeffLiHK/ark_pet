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
}
