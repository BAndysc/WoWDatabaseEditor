using NUnit.Framework;
using WDE.PacketViewer.ViewModels;

namespace WDE.PacketViewer.Test.Extraction;

public class NoteForPeopleTests
{
    [TestCase("See sniff_events for what comes before", "See the packets for what comes before")]
    [TestCase("rather gestures of a talk (sniff_scene_draft) or a reaction", "rather gestures of a talk or a reaction")]
    [TestCase("add the spawn first (kind 'spawn')", "add the spawn first (see 'Missing spawns')")]
    [TestCase("belongs to the addon (sniff_extract_candidates, kind addon) or", "belongs to the addon (see 'Emotes, poses, auras') or")]
    [TestCase("not a script (see the suggestions of the kind addon)", "not a script (see 'Emotes, poses, auras')")]
    [TestCase("(sniff_extract_candidates of the kind addon tells if it is there)", "(the list 'Emotes, poses, auras' tells if it is there)")]
    [TestCase("sniff_apply_candidates with 'spelltarget:5' adds that", "the suggestion of the spell target adds that")]
    [TestCase("In 1 casts it hit players 1 times", "In 1 cast it hit players 1 time")]
    [TestCase("1 of 1 times, 11 items, 2.1 times, 1 timestamp", "1 of 1 times, 11 items, 2.1 times, 1 timestamp")]
    [TestCase("It runs (12.6 yd/s)", "It runs (12.6 yd/s)")]
    public void ToolsHaveTheNamesOfTheWindow(string note, string expected) => Assert.That(NoteForPeople.Of(note), Is.EqualTo(expected));
}
