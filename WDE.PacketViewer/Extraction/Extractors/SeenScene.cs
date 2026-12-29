using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>A talk of creatures in a sniff, with all who take part in it.</summary>
public sealed class SeenScene
{
    public required int Sniff { get; init; }
    public required List<SniffEvent> Lines { get; init; }
    public required int FromPacket { get; init; }
    public required int ToPacket { get; init; }
    public required long StartMs { get; init; }
    public SceneTrigger? Trigger { get; init; }
    /// <summary>Creatures which say nothing, but somebody speaks to them and they do something then.</summary>
    public IReadOnlyList<string> Listeners { get; init; } = [];
    /// <summary>What the others ride on, when it sets off during the scene.</summary>
    public IReadOnlyList<string> Carriers { get; init; } = [];
    /// <summary>Who comes during the scene and says nothing: a script has to summon it.</summary>
    public IReadOnlyList<string> Summons { get; init; } = [];
    /// <summary>The first speaker goes a long way with the player, null = it does not.</summary>
    public SceneEscort? Escort { get; init; }
    public List<string> Actors => [.. Lines.Select(l => l.Guid!).Distinct(), .. Listeners, .. Carriers, .. Summons];
}
