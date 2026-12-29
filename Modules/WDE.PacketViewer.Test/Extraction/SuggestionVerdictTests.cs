using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Test.Extraction;

public class SuggestionVerdictTests
{
    [Test]
    public void WhatIsKnownIsOnlyTold()
    {
        var verdict = new SuggestionVerdict();
        verdict.AtMost(ExtractionConfidence.Low, "a script brings it");
        Assert.That((verdict.IsDoubtful, verdict.IsOnlyTold), Is.EqualTo((true, false)));
        verdict.IsKnown("the spawn 5");
        Assert.That((verdict.IsDoubtful, verdict.IsOnlyTold), Is.EqualTo((true, true)));
        Assert.That(verdict.Notes, Is.EqualTo(new[] { "a script brings it", "the spawn 5" }));
    }
}
