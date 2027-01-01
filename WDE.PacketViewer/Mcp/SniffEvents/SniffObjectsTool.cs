using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

public sealed class SniffObjectsInput
{
    [Description("Index of the packet viewer document (packet_documents)")]
    public int DocumentIndex { get; init; }
    [Description("Only objects seen at or after this packet id")]
    public int? FromPacket { get; init; }
    [Description("Only objects seen at or before this packet id")]
    public int? ToPacket { get; init; }
    [Description("Only this creature/gameobject entry")]
    public uint? Entry { get; init; }
    [Description("Only this object type: Creature, GameObject, Player, Vehicle, Pet")]
    public UniversalHighGuid? ObjectType { get; init; }
    [Description("Case-insensitive substring of the creature/gameobject name")]
    public string? Name { get; init; }
    public int Offset { get; init; }
    public const int MaxLimit = 1000;
    [Description("Max objects to return (default 100, at most 1000: page with offset)")]
    public int Limit { get; init; } = 100;
}

public sealed class SniffObjectDto
{
    public required string Guid { get; init; }
    public uint Entry { get; init; }
    public string? Name { get; init; }
    public required UniversalHighGuid ObjectType { get; init; }
    public int? Map { get; init; }
    public int FirstPacket { get; init; }
    public int LastPacket { get; init; }
    public int? DespawnPacket { get; init; }
    [Description("true = spawned while the player watched (summon/respawn), false = already there when it came in range")]
    public bool Spawned { get; init; }
    [Description("Who summoned or created it (guid). Omitted = nobody, as far as the sniff tells")]
    public string? SummonedBy { get; init; }
    [Description("The spell which created it")]
    public uint? CreatedBySpell { get; init; }
    public float[]? FirstPosition { get; init; }
    public float? FirstOrientation { get; init; }
    public long? Faction { get; init; }
    public long? NpcFlags { get; init; }
    public long? DisplayId { get; init; }
    [Description("What else it had when it came in sight the first time: the values of creature_template and creature_addon, and its weapons (items of creature_equip_template)")]
    public string? Look { get; init; }
    [Description("The phase of the object (one of these): it appeared or disappeared together with the phase of the player. Omitted = nothing tells that it is phased")]
    public List<uint>? Phases { get; init; }
    public required SniffEventCounts EventCounts { get; init; }
}

public sealed class SniffObjectsOutput
{
    public string? PlayerGuid { get; init; }
    public int Total { get; init; }
    public required List<SniffObjectDto> Objects { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SniffObjectsTool : McpTool<SniffObjectsInput, SniffObjectsOutput>
{
    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly ICachedDatabaseProvider databaseProvider;

    public SniffObjectsTool(IDocumentManager documentManager, SniffEventIndexService index, ICachedDatabaseProvider databaseProvider)
    {
        this.documentManager = documentManager;
        this.index = index;
        this.databaseProvider = databaseProvider;
    }

    public override string Name => "sniff_objects";
    public override string Description => "Lists the creatures/gameobjects/players seen in an open sniff (optionally in a packet range, e.g. " +
        "a quest's range from the 'Quest packet ranges' dumper): guid, entry, name, first/last packet, whether it was spawned (summon) or already there, " +
        "who summoned it and with which spell, first position, faction/npcflags/display and how many events of each type it has (see sniff_events). " +
        "The sniff is indexed once on the first call (all packets, the filter doesn't apply).";

    protected override async Task<SniffObjectsOutput> Execute(SniffObjectsInput input, CancellationToken token)
    {
        var collector = await SniffQueryHelpers.Load(documentManager, index, input.DocumentIndex, token);
        var all = collector.Objects.Values
            .Where(o => (input.FromPacket is not { } from || o.LastPacket >= from) &&
                        (input.ToPacket is not { } to || o.FirstPacket <= to) &&
                        (input.Entry is not { } entry || o.Entry == entry) &&
                        (input.ObjectType == null || o.ObjectType == input.ObjectType))
            .Select(o => (o, name: SniffQueryHelpers.Name(databaseProvider, collector, o.ObjectType, o.Entry)))
            .Where(p => input.Name == null || (p.name?.Contains(input.Name, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderBy(p => p.o.FirstPacket)
            .ToList();
        return new SniffObjectsOutput
        {
            PlayerGuid = collector.PlayerGuid is { } player
                ? collector.Objects.Values.FirstOrDefault(o => o.ObjectType == UniversalHighGuid.Player
                && o.Guid == Utils.GuidExtensions.ToHexString(ref player))?.Guid ?? Utils.GuidExtensions.ToHexString(ref player) : null,
            Total = all.Count,
            Objects = all.Skip(Math.Max(0, input.Offset)).Take(Math.Clamp(input.Limit, 1, SniffObjectsInput.MaxLimit)).Select(p => new SniffObjectDto
            {
                Guid = p.o.Guid,
                Entry = p.o.Entry,
                Name = p.name,
                ObjectType = p.o.ObjectType,
                Map = p.o.Map,
                FirstPacket = p.o.FirstPacket,
                LastPacket = p.o.LastPacket,
                DespawnPacket = p.o.DespawnPacket,
                Spawned = p.o.Spawned,
                SummonedBy = p.o.SummonedBy,
                CreatedBySpell = p.o.CreatedBySpell,
                FirstPosition = p.o.FirstPosition,
                FirstOrientation = p.o.FirstOrientation,
                Faction = p.o.Faction,
                NpcFlags = p.o.NpcFlags,
                DisplayId = p.o.DisplayId,
                Look = DescribeLook(p.o),
                Phases = p.o.Phases,
                EventCounts = p.o.EventCounts
            }).ToList()
        };
    }

    /// <returns>null = nothing special</returns>
    private static string? DescribeLook(SniffObjectInfo o)
    {
        List<string> parts = [];
        if (o.Look is { } look)
        {
            if (look.Equipment is var items && items != default)
                parts.Add($"items {items.MainHand}/{items.OffHand}/{items.Ranged}");
            if (look.UnitFlags != 0)
                parts.Add($"unit_flags {(uint)look.UnitFlags} ({look.UnitFlags})");
        }
        if (o.State is { } state)
        {
            Add("emote", state.Emote);
            Add("stand state", state.StandState);
            Add("sheath", state.Sheath);
            Add("vis flags", state.VisFlags);
            Add("anim tier", state.AnimTier);
            Add("mount", state.Mount);
            if (state.Auras.Count > 0)
                parts.Add($"auras {string.Join(' ', state.Auras.Distinct())}");
        }
        return parts.Count == 0 ? null : string.Join(", ", parts);

        void Add(string what, uint value)
        {
            if (value != 0)
                parts.Add($"{what} {value}");
        }
    }
}
