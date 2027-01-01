using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>What the creatures and gameobjects of a quest did, and what the database has of it.</summary>
/// <param name="window">the events of the quest</param>
/// <param name="database">has the templates</param>
/// <param name="usages">of the texts, null = the core has creature_text</param>
/// <param name="scripts">of the creatures, null = the core has only AIName and ScriptName</param>
/// <param name="spells">their names</param>
internal sealed class SummaryObjects(IReadOnlyList<SniffEvent> window, ICachedDatabaseProvider database, TextUsages? usages, CreatureScriptUses? scripts, ISpellService spells)
{
    /// <summary>What the database seems to lack is worth more than all which the object did.</summary>
    private const int MissingWeight = 1000;

    private static readonly HashSet<SniffEventType> ActiveTypes =
    [
        SniffEventType.Chat, SniffEventType.Emote, SniffEventType.SpellCast, SniffEventType.SpellCastStart, SniffEventType.Spawn, SniffEventType.Despawn,
        SniffEventType.Death, SniffEventType.GossipHello, SniffEventType.GossipMenu,
        SniffEventType.QuestAccept, SniffEventType.VehicleEnter, SniffEventType.VehicleExit, SniffEventType.AuraApplied, SniffEventType.NpcFlagsChanged,
        SniffEventType.UnitFlagsChanged, SniffEventType.FactionChanged, SniffEventType.EquipmentChanged, SniffEventType.DisplayChanged, SniffEventType.EntryChanged, SniffEventType.Jump,
        SniffEventType.GameobjectForQuest
    ];

    public static async Task<SummaryObjects> Load(IReadOnlyList<SniffEvent> window, ICachedDatabaseProvider database, ISniffScriptUsageProvider? scriptUsage, ISpellService spells) =>
        scriptUsage == null ? new SummaryObjects(window, database, null, null, spells) : new SummaryObjects(window, database,
            await scriptUsage.FindTexts([.. window.Where(IsLine).Select(e => e.Text!).Distinct()]),
            await scriptUsage.FindScripts([.. window.Where(e => e.IsOfCreature && e.Entry is > 0).Select(e => e.Entry!.Value).Distinct()]), spells);

    /// <param name="Objects">the most important ones first</param>
    /// <param name="Bystanders">who has nothing to do with the quest</param>
    public readonly record struct Result(List<SummaryObject> Objects, List<string> Bystanders);

    /// <param name="sniff">with all events</param>
    /// <param name="player">its guid</param>
    /// <param name="company">who is of the quest, null = there is none, everybody counts</param>
    public async Task<Result> Summarize(SniffEventCollector sniff, string? player, QuestCompany? company)
    {
        var objects = new List<SummaryObject>();
        var bystanders = new List<string>();
        foreach (var ofObject in window.Where(e => e.Entry is not null && e.Guid != player && (e.IsOfCreature || e.ObjectType == UniversalHighGuid.GameObject) && ActiveTypes.Contains(e.Type))
                     .GroupBy(e => (Type: e.IsOfCreature ? UniversalHighGuid.Creature : UniversalHighGuid.GameObject, Entry: e.Entry!.Value)))
            if (company is { } known && known.IsBystander(ofObject.Key.Type, ofObject.Key.Entry, ofObject))
                bystanders.Add($"{SniffQueryHelpers.Name(database, sniff, ofObject.Key.Type, ofObject.Key.Entry)} ({ofObject.Key.Entry})".TrimStart());
            else
                objects.Add(await Summarize(sniff, player, ofObject.Key.Type, ofObject.Key.Entry, ofObject.ToList()));
        return new Result([.. objects.OrderByDescending(o => company?.IsOfQuest(o.ObjectType, o.Entry) == true).ThenByDescending(ImportanceOf)], bystanders);
    }

    private static int ImportanceOf(SummaryObject seen) =>
        (seen.Missing?.Count ?? 0) * MissingWeight + (seen.Lines?.Sum(l => l.Count) ?? 0) + (seen.SpellsCast?.Sum(s => s.Count) ?? 0) + seen.Spawned + seen.Deaths;

    private async Task<SummaryObject> Summarize(SniffEventCollector sniff, string? player, UniversalHighGuid type, uint entry, IReadOnlyList<SniffEvent> events)
    {
        var isCreature = type == UniversalHighGuid.Creature;
        var texts = isCreature && usages == null ? await database.GetCreatureTextsByEntryAsync(entry) : [];
        var template = isCreature ? database.GetCachedCreatureTemplate(entry) : null;
        var lines = LinesOf(events, texts);
        var casts = SummaryCount.Of(events.Where(e => e.Type == SniffEventType.SpellCast).GroupBy(e => e.Spell)
            .SelectMany(cast => Enumerable.Repeat(spells.NumberAndName(cast.Key) + (cast.Any(e => IsOn(e, player)) ? " (on the player)" : ""), cast.Count())));
        var other = SummaryCount.Of(events.Select(NameOfOther).OfType<string>());
        var missing = isCreature ? MissingOf(entry, template, lines, casts.Count > 0) : [];
        return new SummaryObject
        {
            ObjectType = type,
            Entry = entry,
            Name = SniffQueryHelpers.Name(database, sniff, type, entry),
            Guids = events.Select(e => e.Guid).Distinct().Count(),
            Spawned = events.Count(e => e.Type == SniffEventType.Spawn),
            Despawned = events.Count(e => e.Type == SniffEventType.Despawn),
            Deaths = events.Count(e => e.Type == SniffEventType.Death),
            Lines = lines.Count > 0 ? lines : null,
            SpellsCast = casts.Count > 0 ? casts : null,
            Other = other.Count > 0 ? other : null,
            Database = isCreature ? DescribeScripts(entry, template, texts.Count) : null,
            Missing = missing.Count > 0 ? missing : null
        };
    }

    private static bool IsLine(SniffEvent e) => e.Type == SniffEventType.Chat && e.Text != null;

    private static bool IsOn(SniffEvent cast, string? player) => player != null && cast.IsOn(player);

    private List<SummaryLine> LinesOf(IReadOnlyList<SniffEvent> events, IReadOnlyList<ICreatureText> texts) => [.. events.Where(IsLine).GroupBy(e => e.Text!).Select(same =>
    {
        var usage = usages?.Of(same.Key);
        var first = same.First();
        return new SummaryLine
        {
            Text = same.Key, ChatType = first.ChatType, Emote = first.Emote, Count = same.Count(),
            InDatabase = usages != null ? usage?.Scripts.Count > 0 : texts.Any(t => SceneText.IsSameLine(t.Text, same.Key)),
            BroadcastTextId = usage?.BroadcastTextId, SaidBy = usage?.Scripts is { Count: > 0 } saying ? [.. saying.Select(s => s.ToString())] : null
        };
    })];

    /// <returns>null = it is told in another way, or not worth it</returns>
    private static string? NameOfOther(SniffEvent e) => e.Type switch
    {
        SniffEventType.GossipMenu => $"{e.Type.ToName()} {e.Id}/text {e.TextId}",
        SniffEventType.Emote => $"{e.Type.ToName()} {e.Emote}",
        SniffEventType.QuestAccept => $"{e.Type.ToName()} {e.Quest}",
        SniffEventType.GameobjectForQuest => $"{e.Type.ToName()} {(e.Value == 1 ? "begins" : "ends")}",
        SniffEventType.VehicleEnter or SniffEventType.VehicleExit or SniffEventType.NpcFlagsChanged or SniffEventType.UnitFlagsChanged or SniffEventType.FactionChanged
            or SniffEventType.EntryChanged or SniffEventType.EquipmentChanged or SniffEventType.DisplayChanged or SniffEventType.Jump => e.Type.ToName(),
        _ => null
    };

    private bool HasOtherScript(uint entry) => scripts?.Of(entry) is { Count: > 0 };

    private string DescribeScripts(uint entry, ICreatureTemplate? template, int texts) => template == null ? "no creature_template"
        : $"AIName '{template.AIName}', ScriptName '{template.ScriptName}'" + (usages == null ? $", {texts} creature_text rows" : "") +
          (HasOtherScript(entry) ? ", " + string.Join(", ", scripts!.Of(entry)) : "");

    private List<string> MissingOf(uint entry, ICreatureTemplate? template, IReadOnlyList<SummaryLine> lines, bool casts)
    {
        var missing = new List<string>();
        var unknown = lines.Where(l => !l.InDatabase && l.Text != CombatTalk.FleeText).ToList();
        if (usages == null)
        {
            if (unknown.Count > 0)
                missing.Add($"{unknown.Count} line(s) not in creature_text (packet_dump_apply 'Creature text (diff)')");
        }
        else
        {
            if (unknown.Count(l => l.BroadcastTextId == null) is > 0 and var noText)
                missing.Add($"{noText} line(s) not in broadcast_text");
            // the texts of a C++ script can't be seen here
            if (string.IsNullOrEmpty(template?.ScriptName) && unknown.Count(l => l.BroadcastTextId != null) is > 0 and var unused)
                missing.Add($"{unused} line(s) which no EventAI script and no dbscript says (sniff_scene_draft, eventai_update, dbscript_update)");
        }
        if (template != null && string.IsNullOrEmpty(template.AIName) && string.IsNullOrEmpty(template.ScriptName) && !HasOtherScript(entry) && (lines.Count > 0 || casts))
            missing.Add("talks/casts but has no AIName/ScriptName (a spawn ScriptName may still drive it - spawn_search)");
        return missing;
    }
}
