using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;

namespace WDE.PacketViewer.Mcp.SniffEvents;

public sealed class SniffEventsInput
{
    [Description("Index of the packet viewer document (packet_documents)")]
    public int DocumentIndex { get; init; }
    public int? FromPacket { get; init; }
    public int? ToPacket { get; init; }
    [Description("Only events of this object - as the actor, or as a target. The full guid as returned by sniff_objects, its last hex digits (e.g. 3D397F) when they identify one object, or the short form of the compact lines (27741#3D397F)")]
    public string? Guid { get; init; }
    [Description("Only events of objects with this entry, as the actor")]
    public uint? Entry { get; init; }
    [Description("With entry: also what others do to these objects, e.g. the spells which a player casts on them")]
    public bool IncludeTargets { get; init; }
    [Description("Only these event types. " +
                 "What creatures say and show: chat, emote, emote_state (an emote which stays), stand_state (sits, kneels, sleeps...), anim_kit_oneshot, anim_kit_set, display_changed, equipment_changed. " +
                 "Spells: spell_cast_start, spell_cast, spell_cast_failed, channel_end (a creature stops channelling the spell), aura_applied, aura_removed, spell_visual_kit, spell_visual (of a spell without its cast, position = where it goes). " +
                 "Quests: quest_details (the window which offers a quest), quest_accept, quest_kill_credit, quest_objectives_complete, quest_offer_reward (the window of the reward, with its text), quest_reward, quest_failed, quest_mark (the ! or ? above a quest giver changed). " +
                 "What the player does: gossip_hello, gossip_select, player_use_gameobject, player_spell_click, player_use_item, player_text_emote, player_enter_areatrigger, player_leave_areatrigger. player_teleported: the server set the player somewhere else (position, map), when no cast comes right before it a script, an area trigger or an answer to a gossip did it. " +
                 "What the player gets: gossip_menu, vendor_list (count = items), loot (id = 1 corpse, 2 pickpocketing, 3 fishing, 6 skinning, value = copper, options = items), item_received, experience_gained, level_up, spell_learned (from a quest, a trainer...), area_explored (id = area, count = experience). " +
                 "Movement: move, move_random, turn (only the facing changes), jump, vehicle_enter, vehicle_exit. " +
                 "Coming and going: spawn, in_range, despawn, out_of_range, death, phase_shift (the phases of the player). " +
                 "Fights: combat_enter, combat_exit, ai_reaction (Hostile = the moment of aggro), faction_changed, npc_flags_changed, unit_flags_changed. " +
                 "Objects: gameobject_state (a door opens, something is used), gameobject_custom_anim, gameobject_anim_kit, gameobject_for_quest (begins or ends to sparkle: the player needs it for a quest). " +
                 "The world: sound, object_sound, music, weather, world_state (only changes), scene_play (id = scene, 0 or none = started by its script package), scene_trigger (text = name of the event of the scene), scene_complete, scene_skipped (by the player), scene_cancel (by the server), cinematic, movie")]
    public List<SniffEventType>? Types { get; init; }
    [Description("Leave out the creatures and objects which only come, go, walk and gesture in these packets, and with which nobody does something: good to read a busy place")]
    public bool WithoutCrowd { get; init; }
    [Description("Leave out the points between the start and the end of moves, for a compact overview")]
    public bool NoPathPoints { get; init; }
    [Description("One short text per event (in 'lines') instead of objects: about five times smaller, good to read. Moves only with the number of their points")]
    public bool Compact { get; init; }
    public int Offset { get; init; }
    public const int MaxLimit = 2000;
    [Description("Max events to return (default 200, at most 2000: page with offset)")]
    public int Limit { get; init; } = 200;
}

public sealed class SniffEventDto
{
    public required SniffEvent Event { get; init; }
    public string? Name { get; init; }
    public string? SpellName { get; init; }
    public string? TargetName { get; init; }
    public string? QuestName { get; init; }
}

public sealed class SniffEventsOutput
{
    public int Total { get; init; }
    public bool Truncated { get; init; }
    [Description("With withoutCrowd: how many events are not counted in the total")]
    public int? OfCrowd { get; init; }
    [Description("Omitted with compact")]
    public List<SniffEventDto>? Events { get; init; }
    [Description("With compact: what the parts of the lines are")]
    public string? Legend { get; init; }
    [Description("With compact, in the order of the sniff")]
    public IReadOnlyList<string>? Lines { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SniffEventsTool : McpTool<SniffEventsInput, SniffEventsOutput>
{
    private readonly IDocumentManager documentManager;
    private readonly SniffEventIndexService index;
    private readonly ICachedDatabaseProvider databaseProvider;
    private readonly ISpellService spellService;

    public SniffEventsTool(IDocumentManager documentManager, SniffEventIndexService index,
        ICachedDatabaseProvider databaseProvider, ISpellService spellService)
    {
        this.documentManager = documentManager;
        this.index = index;
        this.databaseProvider = databaseProvider;
        this.spellService = spellService;
    }

    public override string Name => "sniff_events";
    public override string Description => "Returns what happened in an open sniff as structured events (JSON), filtered by packet range, " +
        "object guid/entry and event types, paged: chat lines (with emote/sound), spell casts (caster, targets, destination), aura changes, " +
        "gossip menus/selections, quest accept/kill credit/complete/reward, player interactions (use gameobject/item, spell click, area triggers), paths (from, " +
        "points, waits, duration; not what a creature walks or turns while it fights: packet_get shows these packets), spawns/despawns (position, despawn timer), " +
        "deaths, combat and aggro, marks of quest givers, world states, weather, npcflags/faction/display changes, " +
        "phase shifts (with the phases which came and went). Use it to turn a sniff into scripts: e.g. a quest's packet range + the quest giver's guid. " +
        "Time is ms from the start of the sniff. To read many events ask for compact ones.";

    protected override async Task<SniffEventsOutput> Execute(SniffEventsInput input, CancellationToken token)
    {
        var collector = await SniffQueryHelpers.Load(documentManager, index, input.DocumentIndex, token);
        var wantedGuid = input.Guid == null ? null : SniffQueryHelpers.ResolveGuid(collector, input.Guid, input.Entry);
        var types = input.Types?.ToHashSet();
        var entryByGuid = collector.Objects.Values.ToDictionary(o => o.Guid, o => (o.Entry, o.ObjectType));
        var first = input.FromPacket is { } from ? collector.Events.FirstOfPacket(from) : 0;
        var after = input.ToPacket is { } to and < int.MaxValue ? collector.Events.FirstOfPacket(to + 1) : collector.Events.Count;
        IReadOnlyList<SniffEvent> inRange = collector.Events.Skip(first).Take(after - first).ToList();
        var ofCrowd = 0;
        if (input.WithoutCrowd)
        {
            var withoutCrowd = SniffCrowd.LeaveOut(inRange, collector.Objects.Values.Where(o => o.IsSummon).Select(o => o.Guid).ToHashSet());
            ofCrowd = inRange.Count - withoutCrowd.Count;
            inRange = withoutCrowd;
        }
        var filtered = inRange
            .Where(e => (types == null || types.Contains(e.Type)) &&
                        (input.Entry is not { } entry || e.Entry == entry || input.IncludeTargets && IsTargeted(e, entry)) &&
                        (wantedGuid == null || string.Equals(e.Guid, wantedGuid, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(e.Target, wantedGuid, StringComparison.OrdinalIgnoreCase) ||
                         (e.Targets?.Any(t => string.Equals(t, wantedGuid, StringComparison.OrdinalIgnoreCase)) ?? false)))
            .ToList();
        bool IsTargeted(SniffEvent e, uint entry) => IsOf(e.Target, entry) || (e.Targets?.Any(t => IsOf(t, entry)) ?? false);
        bool IsOf(string? guid, uint entry) => guid != null && entryByGuid.TryGetValue(guid, out var target) && target.Entry == entry;

        var limit = Math.Clamp(input.Limit, 1, SniffEventsInput.MaxLimit);
        var page = filtered.Skip(Math.Max(0, input.Offset)).Take(limit).Select(e =>
        {
            var ev = e;
            if (input.NoPathPoints && e.Points != null)
                ev = e.WithPoints(null);
            string? targetName = null;
            if (e.Target != null && entryByGuid.TryGetValue(e.Target, out var target))
                targetName = SniffQueryHelpers.Name(databaseProvider, collector, target.ObjectType, target.Entry);
            return new SniffEventDto
            {
                Event = ev,
                Name = SniffQueryHelpers.Name(databaseProvider, collector, e.ObjectType, e.Entry),
                SpellName = e.Spell is { } spell && spellService.Exists(spell) ? spellService.GetName(spell) : null,
                TargetName = targetName,
                QuestName = e.Quest is { } quest ? databaseProvider.GetCachedQuestTemplate(quest)?.Name : null
            };
        }).ToList();
        return new SniffEventsOutput
        {
            Total = filtered.Count,
            OfCrowd = input.WithoutCrowd ? ofCrowd : null,
            Truncated = input.Offset + page.Count < filtered.Count,
            Events = input.Compact ? null : page,
            Legend = input.Compact ? SniffEventLine.Legend : null,
            Lines = input.Compact ? SniffEventLine.Of(page, entryByGuid.ToDictionary(o => o.Key, o => o.Value.Entry)) : null
        };
    }
}
