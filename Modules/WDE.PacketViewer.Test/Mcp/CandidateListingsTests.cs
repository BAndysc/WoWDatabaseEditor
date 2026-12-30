using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Test.Extraction;

namespace WDE.PacketViewer.Test.Mcp;

public class CandidateListingsTests
{
    private const int Limit = 2;

    private static readonly CandidateQuery Spawns = new(["spawn"], null, false, ExtractionConfidence.Low);

    private readonly List<SniffEventCollector> sniffs = [SceneDoubtsTests.NewSniff()], others = [SceneDoubtsTests.NewSniff()];
    private readonly List<SniffCandidate> found = [.. Enumerable.Range(0, 5).Select(i => new SniffCandidate { Id = $"spawn:{i}", Kind = "spawn", Title = "", Confidence = ExtractionConfidence.Low })];

    [Test]
    public void ThePagesAreOfTheSameList()
    {
        var listings = new CandidateListings();
        listings.Keep(sniffs, Spawns, new CandidatePage(0, Limit), found);
        Assert.That(listings.Find([.. sniffs], Spawns with { Kinds = ["spawn"] }, new CandidatePage(Limit, Limit)), Is.SameAs(found));
    }

    [Test]
    public void AnotherQuestionHasAnotherList()
    {
        var listings = new CandidateListings();
        listings.Keep(sniffs, Spawns, new CandidatePage(0, Limit), found);
        var next = new CandidatePage(Limit, Limit);
        Assert.That(listings.Find(sniffs, Spawns, new CandidatePage(0, Limit)), Is.Null, "who begins again wants to see what changed");
        Assert.That(listings.Find(others, Spawns, next), Is.Null);
        Assert.That(listings.Find([.. sniffs, .. others], Spawns, next), Is.Null);
        Assert.That(listings.Find(sniffs, Spawns with { Kinds = null }, next), Is.Null);
        Assert.That(listings.Find(sniffs, Spawns with { MinConfidence = ExtractionConfidence.High }, next), Is.Null);
    }

    [Test]
    public void AReadListIsNotKept()
    {
        var listings = new CandidateListings();
        listings.Keep(sniffs, Spawns, new CandidatePage(0, Limit), found);
        listings.Keep(sniffs, Spawns, new CandidatePage(4, Limit), found);
        Assert.That(listings.Find(sniffs, Spawns, new CandidatePage(Limit, Limit)), Is.Null);
    }
}
