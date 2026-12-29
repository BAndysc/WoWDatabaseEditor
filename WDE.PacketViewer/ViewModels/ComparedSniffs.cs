using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.ViewModels;

/// <summary>The sniffs which the suggestions are from. Their documents can be closed in the meantime.</summary>
internal sealed class ComparedSniffs
{
    private readonly record struct Compared(WeakReference<PacketDocumentViewModel> Document, SniffEventCollector Sniff);

    public static readonly ComparedSniffs None = new([], []);

    private readonly List<Compared> all;

    /// <param name="documents">with the sniffs</param>
    /// <param name="sniffs">as many</param>
    public ComparedSniffs(IEnumerable<PacketDocumentViewModel> documents, IEnumerable<SniffEventCollector> sniffs) =>
        all = [.. documents.Zip(sniffs, (d, s) => new Compared(new WeakReference<PacketDocumentViewModel>(d), s))];

    /// <returns>null = it is closed</returns>
    public PacketDocumentViewModel? DocumentOf(int sniff) => all[sniff].Document.TryGetTarget(out var document) ? document : null;

    /// <param name="candidate">to look for</param>
    /// <param name="chosen">one of its packets, null = the best one</param>
    /// <returns>no sniff = it is not known which one has the packet</returns>
    public PacketOfSniff Find(SniffCandidate candidate, int? chosen) =>
        SniffCandidatePackets.Find([.. all.Select(c => c.Sniff.Events)], candidate, chosen is { } one ? new[] { one } : candidate.Packets);

    /// <summary>A packet can have many objects: the one which the suggestion is about.</summary>
    /// <returns>null = none of them</returns>
    public UniversalGuid? ActorIn(int sniff, SniffCandidate candidate, int packet)
    {
        if (SniffCandidatePackets.FindGuid(all[sniff].Sniff.Events, candidate, packet) is not { } guid)
            return null;
        foreach (var known in all[sniff].Sniff.Objects.Keys)
            if (known.Entry != 0 && known.ToHexString() == guid)
                return known;
        return null;
    }
}
