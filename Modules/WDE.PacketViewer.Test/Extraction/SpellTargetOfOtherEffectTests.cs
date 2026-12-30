using NUnit.Framework;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Test.Extraction;

public class SpellTargetOfOtherEffectTests
{
    [TestCase(6, 1, true)]
    [TestCase(6, 3, false, Description = "often enough to be looked for")]
    [TestCase(0, 1, false, Description = "what the database has was never hit")]
    public void FewHitsOfOthersComeFromAnotherEffect(int known, int others, bool expected) => Assert.That(SpellTargetExtractor.IsOfOtherEffect(known, others), Is.EqualTo(expected));
}
