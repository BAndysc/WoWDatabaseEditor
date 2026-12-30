using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>Who reads a long list in pages gets all of them from the same list: nothing is computed again, and nothing moves to another page in between.</summary>
internal sealed class CandidateListings
{
    /// <summary>By the first sniff, so a list goes away together with it.</summary>
    private readonly ConditionalWeakTable<SniffEventCollector, Listing> listings = new();

    private sealed record Listing(IReadOnlyList<SniffEventCollector> Sniffs, CandidateQuery Query, IReadOnlyList<SniffCandidate> Candidates);

    /// <param name="sniffs">the compared ones</param>
    /// <param name="query">what was asked for</param>
    /// <param name="page">the wanted one</param>
    /// <returns>the list to which the page belongs, null = it is the first one, or the list is not known any more</returns>
    public IReadOnlyList<SniffCandidate>? Find(IReadOnlyList<SniffEventCollector> sniffs, CandidateQuery query, CandidatePage page) =>
        page.Offset > 0 && listings.TryGetValue(sniffs[0], out var known) && known.Query.IsSame(query) && known.Sniffs.SequenceEqual(sniffs) ? known.Candidates : null;

    /// <summary>Keeps the list until its last page was read.</summary>
    /// <param name="sniffs">the compared ones</param>
    /// <param name="query">what was asked for</param>
    /// <param name="page">which is returned now</param>
    /// <param name="candidates">all of them, in order</param>
    public void Keep(IReadOnlyList<SniffEventCollector> sniffs, CandidateQuery query, CandidatePage page, IReadOnlyList<SniffCandidate> candidates)
    {
        if (page.Offset + page.Limit < candidates.Count)
            listings.AddOrUpdate(sniffs[0], new Listing(sniffs, query, candidates));
        else
            listings.Remove(sniffs[0]);
    }
}

/// <param name="Offset">of the first one</param>
/// <param name="Limit">how many at most</param>
internal readonly record struct CandidatePage(int Offset, int Limit);

/// <param name="Kinds">null = all</param>
/// <param name="Entry">null = all</param>
/// <param name="IncludeExisting">also what the database has already</param>
/// <param name="MinConfidence">nothing below it</param>
internal sealed record CandidateQuery(IReadOnlyList<string>? Kinds, uint? Entry, bool IncludeExisting, ExtractionConfidence MinConfidence)
{
    public bool IsSame(CandidateQuery other) => (Entry, IncludeExisting, MinConfidence) == (other.Entry, other.IncludeExisting, other.MinConfidence) &&
                                                (Kinds ?? []).SequenceEqual(other.Kinds ?? []);
}
