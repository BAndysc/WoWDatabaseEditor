using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class HitResultsTests
{
    private const uint Geomancer = 43170, Reagent = 80675, Channel = 82526, Other = 79892, Credit = 43164, Quest = 26501;

    private static readonly Dictionary<string, SniffObjectInfo> Objects = new[] { "a", "b" }.ToDictionary(g => g, g => new SniffObjectInfo { Guid = g, Entry = Geomancer, ObjectType = UniversalHighGuid.Creature });

    private static SniffEvent Aura(int time, string guid, uint spell, bool ends = false) => new() { Packet = time, TimeMs = time, Type = ends ? SniffEventType.AuraRemoved : SniffEventType.AuraApplied, Guid = guid, Spell = spell };

    /// <summary>The server takes the aura away in the moment of the hit, and can send that first.</summary>
    private static IEnumerable<SniffEvent> Use(int time, string guid, uint? credit)
    {
        yield return Aura(time, guid, Channel, true);
        yield return new() { Packet = time, TimeMs = time, Type = SniffEventType.SpellCast, ObjectType = UniversalHighGuid.Player, Guid = "player", Spell = Reagent, Target = guid };
        yield return credit is { } given ? new() { Packet = time + 1, TimeMs = time, Type = SniffEventType.QuestKillCredit, Id = given, Quest = Quest }
            : new() { Packet = time + 1, TimeMs = time + 800, Type = SniffEventType.Chat, Guid = guid, Text = "Get these troggs off of me!" };
    }

    private static HitResults ResultsOf(uint secondCredit) => HitResults.Of(
    [
        Aura(10, "a", Other), Aura(10, "b", Other), .. Use(1000, "a", null), Aura(5000, "a", Channel), .. Use(6000, "a", Credit), .. Use(10000, "b", null), Aura(15000, "b", Channel), .. Use(16000, "b", secondCredit)
    ], Objects, Geomancer, Reagent);

    [Test]
    public void TheAuraDecidesAboutTheCredit()
    {
        var results = ResultsOf(Credit);
        Assert.That(results.All.Select(r => (r.Packet, r.Credit != null, r.Line != null)), Is.EqualTo(new[] { (1000, false, true), (6000, true, false), (10000, false, true), (16000, true, false) }));
        Assert.That(results.AuraOfCredit, Is.EqualTo(Channel));
    }

    [TestCase(Credit, 1)]
    [TestCase(Credit + 1, 2)]
    public void EachSpawnCanHaveItsOwnCredit(uint second, int credits)
    {
        var results = ResultsOf(second);
        Assert.That(results.Credits, Has.Count.EqualTo(credits));
        Assert.That(results.Describe(Geomancer, Reagent, true, Substitute.For<IDbcSpellService>()).Count(DraftQuestion.Is), Is.EqualTo(credits - 1));
    }
}
