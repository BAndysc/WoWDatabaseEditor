using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Test.Extraction;

public class LinesOfOthersTests
{
    [TestCase(0, true)]
    [TestCase(1, false, Description = "another line")]
    public void ALineWhichAnotherScriptPlaysIsAsked(int group, bool isAsked)
    {
        var spawns = new SmartEvent { Id = SmartEventType.JustSummoned, Actions = [new SmartAction(SmartActionType.Talk, [group])] };
        var note = LineOfOther.NoteOf([spawns], [new LineOfOther(0, SmartScriptType.TimedActionList, 1093700)]);
        Assert.That(note != null && DraftQuestion.Is(note) && note.Contains("1093700"), Is.EqualTo(isAsked), note);
    }
}
