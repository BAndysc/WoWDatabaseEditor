using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.ViewModels;

namespace WDE.PacketViewer.Test.Extraction;

/// <summary>A new kind of suggestions needs a name in the document and has to be told to the users of the MCP tool.</summary>
public class CandidateKindTests
{
    // the kind is a constant: no need for the services of the constructor
    private static List<string> Kinds => typeof(ISniffCandidateExtractor).Assembly.GetTypes()
        .Where(t => t is { IsAbstract: false, IsInterface: false } && t.IsAssignableTo(typeof(ISniffCandidateExtractor)))
        .Select(t => ((ISniffCandidateExtractor)RuntimeHelpers.GetUninitializedObject(t)).Kind).ToList();

    [Test]
    public void EachHasAName() => Assert.That(SniffSuggestionCategory.KnownKinds, Is.EquivalentTo(Kinds.Append(ScriptSuggestions.NewScript).Append(ScriptSuggestions.Correction)));

    [Test]
    public void EachIsInTheToolDescription() => Assert.That(SniffExtractCandidatesInput.KnownKinds.Split(", "), Is.EquivalentTo(Kinds));
}
