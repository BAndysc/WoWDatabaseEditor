using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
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

    public PhaseExtractor(IDbcSpellService spells, IMySqlExecutor sql, IQueryGenerator<SpellAreaUpdate> spellAreas,
        IDatabaseProvider database, IParameterFactory parameters)
    {
        this.spells = spells;
        this.sql = sql;
        this.spellAreas = spellAreas;
        this.database = database;
        this.parameters = parameters;
    }

    public string Kind => "phase";
    public string Description => "Phase and invisibility detection auras of the player, with the quest step which gives and removes them (spell_area)";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (context.OnlyEntry.HasValue)
            return;

        var auras = new Dictionary<uint, SeenPlayerAura>();
        foreach (var sniff in context.Sniffs)
            if (sniff.PlayerGuid is { } player)
                SeenPlayerAura.Read(sniff.Events, sniff.Areas, player.ToHexString(), IsPhasing, auras);
        if (auras.Count == 0)
            return;

        var known = await ReadKnownAreas(auras.Keys);
        foreach (var aura in auras.Values)
            if (context.IncludeExisting || !known.Contains(aura.Spell) && !aura.IsOfPlayer)
                result.Add(await ToCandidate(aura, known[aura.Spell].ToList()));
    }

    /// <summary>The areas of spell_area by the spell.</summary>
    private async Task<ILookup<uint, uint>> ReadKnownAreas(IEnumerable<uint> spellIds)
    {
        var rows = await sql.ExecuteSelectSql($"SELECT `spell`, `area` FROM `spell_area` WHERE `spell` IN ({string.Join(", ", spellIds)})");
        return rows.ToLookup(row => Convert.ToUInt32(rows.Value(row, 0)), row => Convert.ToUInt32(rows.Value(row, 1)));
    }

    /// <param name="aura">of the player</param>
    /// <param name="knownAreas">where the database gives it already</param>
    private async Task<SniffCandidate> ToCandidate(SeenPlayerAura aura, List<uint> knownAreas)
    {
        var notes = new List<string>();
        if (aura.ForgetRenewal() is > 0 and var quest)
            notes.Add($"It was removed and applied again when quest {quest} was rewarded");
        if (knownAreas.Count > 0)
            notes.Add($"spell_area has the spell already, area {string.Join(", ", knownAreas)}");
        if (aura.Caster != null)
            notes.Add($"It was cast by {aura.Caster}: a script or a quest spell gives it, spell_area is only needed to give it back after a relog");
        if (aura.Start == 0)
            notes.Add("No quest was taken or rewarded when it was applied");
        if (aura.End == 0)
            notes.Add("The quest which ends it was not seen");
        // a row without conditions would give it always
        var contradicted = aura is { Start: 0, End: 0, Areas.Count: 0, MissedAtPacket: > 0 };
        if (contradicted)
            notes.Add($"The player came into the zone again and did not get it (packet {aura.MissedAtPacket}): it depends on something which the sniff does not tell, find it out first");
        notes.Add(aura.Areas.Count > 0 ? "The player lost it when leaving the area, and not the zone" : "The area is the whole zone: check whether it should be a smaller area or have more rows");

        uint[] areas = aura.Areas.Count > 0 ? [.. aura.Areas.Select(area => (uint)area)] : [(uint)aura.Zone];
        var updates = areas.Select(area => new SpellAreaUpdate
        {
            Spell = aura.Spell, Area = area, QuestStart = aura.Start, QuestStartActive = aura.StartActive, QuestEnd = aura.End,
            Comment = spells.GetName(aura.Spell)
        }).ToList();
        return new SniffCandidate
        {
            Id = $"phase:{aura.Spell}", Kind = Kind, Confidence = ConfidenceOf(aura), Notes = notes, Packets = aura.Packets.Take(SniffCandidate.MaxPackets).ToList(),
            Subject = spells.Named(aura.Spell),
            Title = $"{spells.Named(aura.Spell)} in {(aura.Areas.Count > 0 ? "area" : "zone")} {string.Join(", ", areas.Select(area => parameters.Named("ZoneAreaParameter", area)))}" +
                    (aura.Start != 0 ? $", from {await database.NamedQuest(aura.Start)} {(aura.StartActive ? "taken" : "rewarded")}" : "") +
                    (aura.End != 0 ? $", until {await database.NamedQuest(aura.End)} rewarded" : ""),
            Details = new { zone = aura.Zone, areas = aura.Areas, questStart = aura.Start, questStartActive = aura.StartActive, questEnd = aura.End, applied = aura.Applied, removed = aura.Removed },
            CreateQuery = aura.Zone == 0 || contradicted ? null : _ => Task.FromResult<IQuery?>(spellAreas.TryBulkReplace(updates))
        };
    }

    private static ExtractionConfidence ConfidenceOf(SeenPlayerAura aura) => aura switch
    {
        { Caster: not null } or { Start: 0 } => ExtractionConfidence.Low,
        { End: not 0 } => ExtractionConfidence.High,
        _ => ExtractionConfidence.Medium
    };

    // (what ends by itself is of a cast)
    private bool IsPhasing(uint spell) => !spells.HasEnd(spell) && spells.HasAura(spell, a => a is SpellAuraType.Phase or SpellAuraType.PhaseGroup or SpellAuraType.PhaseAlwaysVisible or
        SpellAuraType.ModInvisibilityDetect or SpellAuraType.ModInvisibility);
}
