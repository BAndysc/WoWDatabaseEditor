using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Test.Extraction;

public class DraftQuestionTests
{
    [Test]
    public void ANoteIsToldOnce()
    {
        List<string> notes = ["they talk", DraftQuestion.Of("who begins?"), "same"];
        DraftQuestion.Add(notes, [DraftQuestion.Of("they talk"), "who begins?", "same", "new"]);
        Assert.That(notes, Is.EqualTo(new[] { DraftQuestion.Of("who begins?"), "same", DraftQuestion.Of("they talk"), "new" }));
    }
}
