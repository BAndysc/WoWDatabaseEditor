using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Phases;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Phase and invisibility detection auras the player gets around quest steps, as spell_area rows.</summary>
[AutoRegister]
[SingleInstance]
public class PhaseExtractor : ISniffCandidateExtractor
{
    private readonly IDbcSpellService spells;
    private readonly IMySqlExecutor sql;
    private readonly IQueryGenerator<SpellAreaUpdate> spellAreas;
    private readonly IDatabaseProvider database;
    private readonly IParameterFactory parameters;
    private readonly IMapAreaStore maps;

    public PhaseExtractor(IDbcSpellService spells, IMySqlExecutor sql, IQueryGenerator<SpellAreaUpdate> spellAreas,
        IDatabaseProvider database, IParameterFactory parameters, IMapAreaStore maps)
    {
        this.spells = spells;
        this.sql = sql;
        this.spellAreas = spellAreas;
        this.database = database;
        this.parameters = parameters;
        this.maps = maps;
    }

    public string Kind => "phase";
    public string Description => "Phase and invisibility detection auras of the player, and auras which bring a companion, with the quest step which gives and removes them (spell_area)";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        // (a creature only appears with an aura which summons it)
        List<SeenPlayerAura> auras = [.. context.PhasingAuras.Values.Where(a => context.OnlyEntry is not { } only || spells.SummonedBy(a.Spell).Contains(only))];
        if (auras.Count == 0)
            return;

        var known = await ReadKnownAreas(auras.Select(a => a.Spell));
        foreach (var aura in auras)
            if (context.IncludeExisting || !known.Contains(aura.Spell) && !aura.IsOfPlayer)
                result.Add(await ToCandidate(aura, known[aura.Spell].ToList(), GivenBy(context, aura), await CasterOf(context, aura)));
    }

    /// <returns>the name of the creature or the object which cast it on the player, null = nobody did</returns>
    private async Task<string?> CasterOf(SniffExtractionContext context, SeenPlayerAura aura)
    {
        if (aura.Caster is not { } guid)
            return null;
        if (context.Sniffs.SelectMany(s => s.Objects.Values).FirstOrDefault(o => o.Guid == guid) is not { Entry: > 0 and var entry } caster)
            return $"another player or something out of sight ({guid})";
        var name = caster.IsCreature ? (await database.GetCreatureTemplate(entry))?.Name : (await database.GetGameObjectTemplate(entry))?.Name;
        return name == null ? $"{caster.ObjectType} {entry}" : $"{name} ({entry})";
    }

    /// <returns>what the giver of its quest casts at the accept and brings the aura, null = nothing does</returns>
    private static AcceptSpell? GivenBy(SniffExtractionContext context, SeenPlayerAura aura)
    {
        // (the spell gives it only once)
        var quest = aura.WhileInProgress != 0 ? aura.WhileInProgress : aura.StartActive ? aura.Start : 0;
        if (quest == 0 || aura.ComesWithArea)
            return null;
        foreach (var sniff in context.Sniffs)
            foreach (var spell in AcceptSpell.Find(sniff))
                if (spell.Quest == quest && spell.Gives(aura.Spell, sniff))
                    return spell;
        return null;
    }

    /// <summary>The areas of spell_area by the spell.</summary>
    private async Task<ILookup<uint, uint>> ReadKnownAreas(IEnumerable<uint> spellIds)
    {
        var rows = await sql.ExecuteSelectSql($"SELECT `spell`, `area` FROM `spell_area` WHERE `spell` IN ({string.Join(", ", spellIds)})");
        return rows.ToLookup(row => Convert.ToUInt32(rows.Value(row, 0)), row => Convert.ToUInt32(rows.Value(row, 1)));
    }

    /// <param name="aura">of the player</param>
    /// <param name="knownAreas">where the database gives it already</param>
    /// <param name="givenBy">the spell of its quest which brings it</param>
    /// <param name="caster">who cast it on the player, null = nobody else</param>
    private async Task<SniffCandidate> ToCandidate(SeenPlayerAura aura, List<uint> knownAreas, AcceptSpell? givenBy, string? caster)
    {
        var notes = new List<string>();
        if (aura.ForgetRenewal() is > 0 and var quest)
            notes.Add($"It was removed and applied again when {await database.NamedQuest(quest)} was rewarded");
        if (knownAreas.Count > 0)
            notes.Add($"spell_area has the spell already, area {string.Join(", ", knownAreas)}");
        if (caster != null)
            notes.Add($"It was cast by {caster}: a script or a quest spell gives it, spell_area is only needed to give it back after a relog");
        if (givenBy is { } atAccept)
            notes.Add($"It comes from {spells.Named(atAccept.Spell)}, which {(atAccept.IsByPlayer ? "the player" : "the quest giver")} casts when the quest is accepted (packet {atAccept.Cast.Packet}): the spell of the quest gives it (kind '{QuestSpellExtractor.CandidateKind}'), " +
                "and what ends it takes it away. A row of spell_area would give it back all the time");
        var companions = spells.BringsCompanion(aura.Spell) ? spells.SummonedBy(aura.Spell).Distinct().ToList() : [];
        foreach (var companion in companions)
            notes.Add($"It summons {(await database.GetCreatureTemplate(companion))?.Name} ({companion}): without the aura the player never meets it{(await EndsQuests(companion) is { Count: > 0 } ends ? $", and {ends.First(ShownItems.InNote)} can't be turned in" : "")}");
        var whileInProgress = aura.WhileInProgress;
        if (whileInProgress != 0)
            notes.Add($"The player got it only while the quest was taken ({aura.Applied.Times()}), and it went in the moment in which the objectives were done");
        else if (aura.Start == 0)
            notes.Add("No quest was taken or rewarded when it was applied");
        if (aura.MaybeNeeded.Count > 0)
        {
            var quests = new List<string>();
            foreach (var needed in aura.MaybeNeeded.Order())
                quests.Add(await database.NamedQuest(needed));
            notes.Add($"Each time when it came ({aura.Applied.Times()}) the player had {string.Join(" and ", quests)} in progress: perhaps the area gives it only then");
        }
        if (aura.MaybeEndedBy.Count > 0)
        {
            var quests = new List<string>();
            foreach (var done in aura.MaybeEndedBy.Order())
                quests.Add(await database.NamedQuest(done));
            notes.Add($"It went in the moment in which the objectives of {string.Join(" and ", quests)} were done: probably that ends it");
        }
        else if (aura.End == 0 && whileInProgress == 0)
            notes.Add("The quest which ends it was not seen");
        var isOfScene = spells.HoldsFast(aura.Spell);
        if (isOfScene)
            notes.Add("Nobody can move or act with the aura: a step of a scene gives it and takes it away again. With a row here everybody in the zone would stand still");
        // a row without conditions would give it always
        var contradicted = aura is { Start: 0, End: 0, WhileInProgress: 0, Areas.Count: 0, MissedAtPacket: > 0 };
        if (contradicted)
            notes.Add($"The player was in the zone without it (packet {aura.MissedAtPacket}): it depends on something which the sniff does not tell, find it out first");
        var ofRide = aura is { ComesAfterRide: true, Start: 0, WhileInProgress: 0 };
        if (ofRide)
            notes.Insert(0, "The player got it in the moment of leaving a vehicle: the end of the ride gives it, and not the area. Nothing is written for it");
        var chained = aura is { Start: 0, WhileInProgress: 0 } ? aura.ComesAfterAura : 0;
        if (chained != 0)
            notes.Insert(0, $"The player got it in the moment in which {spells.Named(chained)} was over: that one gives it as the next step of a chain, and not the area. Nothing is written for it");
        notes.Add(aura.Areas.Count > 0 ? "The player lost it when leaving the area, and not the zone" : "The area is the whole zone: check whether it should be a smaller area or have more rows");

        uint[] areas = aura.Areas.Count > 0 ? [.. aura.Areas.Select(area => (uint)area)] : [(uint)aura.Zone];
        // (a newer client divides the zone in another way)
        if (areas.Where(area => maps.GetAreaById(area) != null).ToArray() is { Length: > 0 } known && known.Length < areas.Length)
        {
            notes.Add($"Left out, the client data does not have {(areas.Length - known.Length == 1 ? "this area" : "these areas")}: {string.Join(", ", areas.Except(known))}");
            areas = known;
        }
        var updates = areas.Select(area => new SpellAreaUpdate
        {
            Spell = aura.Spell, Area = area, QuestStart = whileInProgress != 0 ? whileInProgress : aura.Start, QuestEnd = aura.End,
            QuestStartStates = whileInProgress != 0 ? PhaseQuestStates.Taken : aura.StartActive ? PhaseQuestStates.Taken | PhaseQuestStates.Complete | PhaseQuestStates.Rewarded : PhaseQuestStates.Rewarded,
            Comment = spells.GetName(aura.Spell)
        }).ToList();
        return new SniffCandidate
        {
            Id = $"phase:{aura.Spell}", Kind = Kind, Confidence = isOfScene || givenBy != null ? ExtractionConfidence.Low : ConfidenceOf(aura), Notes = notes, Packets = aura.Packets.Take(SniffCandidate.MaxPackets).ToList(),
            Subject = spells.Named(aura.Spell), Entry = companions is [var summoned, ..] ? summoned : null,
            Title = $"{spells.Named(aura.Spell)} in {(aura.Areas.Count > 0 ? "area" : "zone")} {string.Join(", ", areas.Select(area => parameters.Named("ZoneAreaParameter", area)))}" +
                    (whileInProgress != 0 ? $", while {await database.NamedQuest(whileInProgress)} is taken and not done" : aura.Start != 0 ? $", from {await database.NamedQuest(aura.Start)} {(aura.StartActive ? "taken" : "rewarded")}" : "") +
                    (aura.End != 0 ? $", until {await database.NamedQuest(aura.End)} rewarded" : ""),
            Details = new { zone = aura.Zone, areas = aura.Areas, questStart = aura.Start, questStartActive = aura.StartActive, questEnd = aura.End, whileInProgress, applied = aura.Applied, removed = aura.Removed },
            CreateQuery = aura.Zone == 0 || contradicted || ofRide || chained != 0 || isOfScene || givenBy != null ? null : _ => Task.FromResult<IQuery?>(spellAreas.TryBulkReplace(updates))
        };
    }

    /// <summary>Quests which only this creature ends, while it has no spawn.</summary>
    private async Task<List<string>> EndsQuests(uint creature)
    {
        var quests = new List<string>();
        if ((await database.GetCreaturesByEntryAsync(creature)).Count > 0)
            return quests;
        foreach (var relation in (await database.GetAllQuestEnders() ?? []).Where(r => r.Type == QuestRelationObjectType.Creature && r.Entry == creature))
            quests.Add(await database.NamedQuest(relation.Quest));
        return quests;
    }

    private static ExtractionConfidence ConfidenceOf(SeenPlayerAura aura) => aura switch
    {
        { Caster: not null } or { Start: 0, WhileInProgress: 0 } => ExtractionConfidence.Low,
        { End: not 0 } => ExtractionConfidence.High,
        _ => ExtractionConfidence.Medium
    };
}
