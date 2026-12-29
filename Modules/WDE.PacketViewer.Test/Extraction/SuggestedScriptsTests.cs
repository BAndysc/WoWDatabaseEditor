using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Test.Extraction;

public class SuggestedScriptsTests
{
    private const uint Speaker = 5;

    [TestCase(Speaker, false, 0, Description = "the script does the only thing which it does")]
    [TestCase(Speaker, true, 1, Description = "it can miss one of them")]
    [TestCase(6u, false, 1, Description = "a script of another creature")]
    public void ACreatureWithASuggestedScriptIsNoWorkToDo(uint scripted, bool doesMore, int left)
    {
        List<SniffCandidate> candidates =
        [
            new() { Id = "a", Kind = AmbientExtractor.KindName, Title = "", Entry = scripted, Confidence = ExtractionConfidence.High, Drafts = [new SniffScriptDraft { Tool = "", Arguments = "" }] },
            new() { Id = "b", Kind = CoverageExtractor.CoverageKind, Title = "", Entry = Speaker, Confidence = ExtractionConfidence.Medium, IsSingleDeed = !doesMore }
        ];
        SniffExtractionService.DoubtSuggestedScripts(candidates);
        Assert.That(candidates.Count(c => c.Kind == CoverageExtractor.CoverageKind), Is.EqualTo(left));
    }
}
