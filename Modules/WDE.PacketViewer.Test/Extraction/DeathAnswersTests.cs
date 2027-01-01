using System;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

/// <summary>Prisoners, each with a jailer next to it: the player kills the jailer, and the prisoner says thanks.</summary>
public class DeathAnswersTests
{
    private const uint Prisoner = 47621, Jailer = 47630;
    private const int Cages = 4, Minute = 60_000;

    /// <param name="saysAfter">the death, in ms, by the number of the cage. null = nothing</param>
    /// <param name="jailerAt">so many yards from its prisoner</param>
    private static SniffEventCollector Sniff(Func<int, long?> saysAfter, float jailerAt = 4)
    {
        var sniff = SceneDoubtsTests.NewSniff();
        for (int i = 0; i < Cages; ++i)
        {
            var x = i * 200f;
            foreach (var (entry, at) in ((uint, float)[])[(Prisoner, x), (Jailer, x + jailerAt)])
            {
                sniff.Objects[new UniversalGuid { Entry = entry, KindCase = UniversalGuid.KindOneofCase.Guid64, Guid64 = new UniversalGuid64 { Low = (ulong)i + 1 } }] =
                    new SniffObjectInfo { Guid = $"{entry} {i}", Entry = entry, ObjectType = UniversalHighGuid.Creature, Map = 1, FirstPosition = [at, 0, 0] };
                Add(entry, i * Minute, SniffEventType.InRange).Position = [at, 0, 0];
            }
            // (pleas come at any time)
            Add(Prisoner, i * Minute + 10_000 + i * 3000, SniffEventType.Chat).Text = "A little help here?";
            Add(Jailer, i * Minute + 30_000, SniffEventType.Death);
            if (saysAfter(i) is { } after)
                Add(Prisoner, i * Minute + 30_000 + after, SniffEventType.Chat).Text = $"Thanks {i % 2}";

            SniffEvent Add(uint entry, long time, SniffEventType type)
            {
                var e = new SniffEvent { Packet = sniff.Events.Count + 1, TimeMs = time, Type = type, Guid = $"{entry} {i}", Entry = entry, ObjectType = UniversalHighGuid.Creature };
                sniff.Events.Add(e);
                return e;
            }
        }
        return sniff;
    }

    [Test]
    public void TheDeathIsTheStart()
    {
        var sniff = Sniff(i => 3000 + i * 200);
        var answers = new DeathAnswerFinder([sniff]).Of(Prisoner)!;
        Assert.That((answers.Dead, answers.Deaths, answers.Answered, answers.Answers.Count), Is.EqualTo((Jailer, Cages, Cages, Cages)));

        var lines = StartLines.FindAfterDeath(sniff, $"{Prisoner} 0", Prisoner)!;
        Assert.That((lines.Dead, lines.Actors.Count, lines.Lines.Count), Is.EqualTo((Jailer, Cages - 1, 1)));
    }

    /// <summary>The player kills somebody next to each of them and clicks on it after that.</summary>
    [Test]
    public void WhoIsClickedAnswersThat()
    {
        var sniff = Sniff(_ => 3000);
        foreach (var line in sniff.Events.Where(e => e.Type == SniffEventType.Chat && e.Text!.StartsWith("Thanks")).ToList())
            sniff.Events.Insert(sniff.Events.IndexOf(line), new SniffEvent { Packet = line.Packet, TimeMs = line.TimeMs - 300, Type = SniffEventType.PlayerSpellClick, Guid = line.Guid, Entry = Prisoner, ObjectType = UniversalHighGuid.Creature });
        Assert.That(new DeathAnswerFinder([sniff]).Of(Prisoner), Is.Null);
    }

    [Test]
    public void WhoIsFarAwayDoesNotWaitForIt() => Assert.That(new DeathAnswerFinder([Sniff(_ => 3000, jailerAt: 50)]).Of(Prisoner), Is.Null);

    [Test]
    public void AnotherPauseEachTimeIsAChance() => Assert.That(new DeathAnswerFinder([Sniff(i => 500 + i * 1500)]).Of(Prisoner), Is.Null);

    [Test]
    public void TwoAreNotEnough() => Assert.That(new DeathAnswerFinder([Sniff(i => i < 2 ? 3000 : null)]).Of(Prisoner), Is.Null);
}
