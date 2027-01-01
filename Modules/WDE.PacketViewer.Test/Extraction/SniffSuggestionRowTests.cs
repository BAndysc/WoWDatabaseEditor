using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.ViewModels;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Test.Extraction;

public class SniffSuggestionRowTests
{
    private static readonly SniffSuggestionCategory Category = new("addon", null);

    private static SniffSuggestionViewModel Row(string title, uint? entry = null, uint? guid = null, bool sql = true) => new(new SniffCandidate
    {
        Id = title, Kind = "addon", Title = title, Confidence = ExtractionConfidence.Low, Entry = entry, DatabaseGuid = guid,
        CreateQuery = sql ? _ => Task.FromResult<IQuery?>(null) : null
    }, Category);

    [TestCase("Kobold (6) guid 5: emote 10", 6u, 5u, "Kobold (6)", "guid 5: emote 10")]
    [TestCase("Kobold (6): mount 10", 6u, null, "Kobold (6)", "mount 10")]
    [TestCase("Creature Kobold (6) is not in the database (1 2 3, map 0)", 6u, null, "Kobold (6)", "is not in the database (1 2 3, map 0)")]
    [TestCase("Kobold (6), Wolf (7): 6 lines, \"Hi: you\"", 6u, null, "Kobold (6), Wolf (7)", "6 lines, \"Hi: you\"")]
    [TestCase("Gossip menu 9 of Kobold: 2 options", 6u, null, "Gossip menu 9 of Kobold", "2 options")]
    [TestCase("\"A quest\" (8): emotes", null, null, "\"A quest\" (8)", "emotes")]
    [TestCase("Something else", null, null, "Something else", "")]
    public void TheTitleIsSplit(string title, uint? entry, uint? guid, string name, string detail)
    {
        var row = Row(title, entry, guid);
        Assert.That(row.Name, Is.EqualTo(name));
        Assert.That(row.Detail, Is.EqualTo(detail));
    }

    [Test]
    public void TheSubjectCanHaveAColon()
    {
        var row = new SniffSuggestionViewModel(new SniffCandidate
        {
            Id = "", Kind = "addon", Subject = "Detect: Zone 4 (91070)", Title = "Detect: Zone 4 (91070) in zone 1", Confidence = ExtractionConfidence.Low
        }, Category);
        Assert.That((row.Name, row.Detail), Is.EqualTo(("Detect: Zone 4 (91070)", "in zone 1")));
    }

    [Test]
    public void NotesWhichDifferInNumbersAreOne() =>
        Assert.That(SniffSuggestionGroup.MergeNotes(new[] { "It runs (12.6 yd/s)", "Check it", "It runs (9 yd/s)", "Check it", "It runs (11 yd/s)" }),
            Is.EqualTo(new[] { "It runs (12.6 yd/s), 2 more like this", "Check it" }));

    [Test]
    public void ManyOfACreatureAreOneLine() =>
        Assert.That(SniffSuggestionGroup.Summarize([Row("Kobold (6) guid 5: emote 10", 6, 5), Row("Wolf (7): mount 10", 7), Row("Kobold (6) guid 8: emote 10", 6, 8)]),
            Is.EqualTo(new[] { "Kobold (6) ×2: emote 10", "Wolf (7): mount 10" }));

    [Test]
    public void InAGroupOnlyTheSpawnIsLeft()
    {
        var items = new[] { Row("Kobold (6) guid 5: emote 10", 6, 5), Row("Kobold (6) guid 8: emote 10", 6, 8) };
        var group = new SniffSuggestionGroup(Category, items);
        foreach (var item in items)
            item.SetGroup(group);
        Assert.That((group.Name, group.Detail), Is.EqualTo(("Kobold (6)", "emote 10")));
        Assert.That((items[1].Name, items[1].Detail), Is.EqualTo(("guid 8", "emote 10")));
    }

    [TestCase("Wolf (7)", "Wolf (7)", "can appear at the spawn … of Wolf (7)")]
    [TestCase("Wolf (7)", "Bear (8)", "can appear at the spawn 393531 of Wolf (7) (1 2 3, map 0) / can appear at the spawn 393677 of Bear (8) (17 2 3, map 0)")]
    public void InAGroupItIsToldWhoseSpotsTheyShare(string first, string second, string expected)
    {
        var items = new[] { Row($"Kobold (6) can appear at the spawn 393531 of {first} (1 2 3, map 0)", 6), Row($"Kobold (6) can appear at the spawn 393677 of {second} (17 2 3, map 0)", 6) };
        Assert.That(new SniffSuggestionGroup(Category, items).Detail, Is.EqualTo(expected));
    }

    [Test]
    public void InAGroupTheCommonPartIsNotRepeated()
    {
        var items = new[] { Row("Kobold (6) is not in the database (1 2 3, map 0)", 6), Row("Kobold (6) is not in the database (17 2 3, map 0)", 6) };
        var group = new SniffSuggestionGroup(Category, items);
        items[0].SetGroup(group);
        Assert.That(items[0].Name, Is.EqualTo("1 2 3, map 0"));
    }

    [Test]
    public void TheSummaryIsWhatTheyHaveInCommon()
    {
        string Of(params string[] findings) => new SniffSuggestionGroup(Category, findings.Select(f => Row("Kobold (6): " + f, 6)).ToList()).Detail;
        Assert.That(Of("is not in the database (1 2 3, map 0)", "is not in the database (17 2 3, map 0)"), Is.EqualTo("is not in the database"));
        Assert.That(Of("emote 1", "emote 2"), Is.EqualTo("emote 1 / emote 2"));
        Assert.That(Of("a", "b", "c", "d"), Is.EqualTo("a / b / c / ..."));
        Assert.That(Of("aura 5, 8 spawns", "emote 3, aura 5", "aura 5"), Is.EqualTo("aura 5, 8 spawns / emote 3, aura 5"));
        Assert.That(Of("stands 9 yd away from its spawn (4 5 6, map 1)", "is not in the database (1 -2 3, map 1)", "is not in the database (7 8 9, map 1)"),
            Is.EqualTo("is not in the database ×2 / stands 9 yd away from its spawn (4 5 6, map 1)"));
        Assert.That(Of("can appear at the spawn 7 of Wolf (8) (1 2 3, map 0)", "x", "can appear at the spawn 9 of Wolf (8) (4 5 6, map 0)"), Is.EqualTo("can appear at the spawn 7/9 of Wolf (8) ×2 / x"));
        Assert.That(Of("is in phase 181, and its spawn in 179 (1 2 3, map 648)", "is in phase 182, and its spawn in 179 (4 5 6, map 648)"), Is.EqualTo("is in phase 181/182, and its spawn in 179"));
        Assert.That(Of("wanders up to 5 yd", "wanders up to 5 yd, more"), Is.EqualTo("wanders up to 5 yd"));
    }

    [Test]
    public void OnlySuggestionsWithSqlCanBeChecked()
    {
        var items = new[] { Row("a", sql: false), Row("b"), Row("c") };
        var group = new SniffSuggestionGroup(Category, items);
        group.IsChecked = true;
        Assert.That(items.Select(i => i.IsChecked), Is.EqualTo(new bool?[] { false, true, true }));
        Assert.That(group.IsChecked, Is.True);
        items[1].IsChecked = false;
        Assert.That(group.IsChecked, Is.Null);
    }
}
