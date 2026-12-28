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
    /// <summary>The server updates the area auras together with the quest.</summary>
    private const int SameMomentMs = 1500;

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

    /// <summary>What the sniffs tell of an aura of the player.</summary>
    private sealed class Aura(uint spell)
    {
        public uint Spell => spell;
        public int Zone { get; private set; }
        /// <summary>The quests which give it and take it away, 0 = not seen.</summary>
        public uint Start { get; private set; }
        public uint End { get; private set; }
        /// <summary>True = the quest only has to be taken, false = it has to be rewarded.</summary>
        public bool StartActive { get; private set; }
        public int Applied { get; private set; }
        public int Removed { get; private set; }
        /// <summary>null = the player or nobody</summary>
        public string? Caster { get; private set; }
        public List<int> Packets { get; } = [];

        /// <param name="applied">the event</param>
        /// <param name="step">of a quest at the same moment, null = none</param>
        /// <param name="zone">where the player was</param>
        public void Apply(SniffEvent applied, SniffEvent? step, int zone)
        {
            Applied++;
            Packets.Add(applied.Packet);
            if (Zone == 0)
                Zone = zone;
            if (step != null && Start == 0)
                (Start, StartActive) = (step.Quest!.Value, step.Type == SniffEventType.QuestAccept);
            if (applied.Target != null && applied.Target != applied.Guid)
                Caster ??= applied.Target;
        }

        public void Remove(SniffEvent removed, SniffEvent? step)
        {
            Removed++;
            Packets.Add(removed.Packet);
            if (step is { Type: SniffEventType.QuestReward } && End == 0)
                End = step.Quest!.Value;
        }

        /// <summary>The same quest took it and gave it back, so it is not known what the aura depends on.</summary>
        /// <returns>0 = it was not so</returns>
        public uint ForgetRenewal()
        {
            if (Start == 0 || StartActive || Start != End)
                return 0;
            var quest = Start;
            Start = End = 0;
            return quest;
        }
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (context.OnlyEntry.HasValue)
            return;

        var auras = new Dictionary<uint, Aura>();
        foreach (var sniff in context.Sniffs)
            Read(sniff, auras);
        if (auras.Count == 0)
            return;

        var known = await ReadKnownAreas(auras.Keys);
        foreach (var aura in auras.Values)
            if (context.IncludeExisting || !known.Contains(aura.Spell))
                result.Add(await ToCandidate(aura, known[aura.Spell].ToList()));
    }

    private void Read(SniffEventCollector sniff, Dictionary<uint, Aura> auras)
    {
        if (sniff.PlayerGuid is not { } playerGuid)
            return;
        var player = playerGuid.ToHexString();
        var questSteps = sniff.Events.Where(e => e.Type is SniffEventType.QuestAccept or SniffEventType.QuestReward && e.Quest.HasValue).ToList();
        foreach (var e in sniff.Events)
        {
            if (e.Guid != player || e.Spell is not { } spell || e.Type is not (SniffEventType.AuraApplied or SniffEventType.AuraRemoved) || e.DurationMs.HasValue || !IsPhasing(spell))
                continue;
            if (!auras.TryGetValue(spell, out var aura))
                aura = auras[spell] = new Aura(spell);
            var step = questSteps.Where(q => Math.Abs(q.TimeMs - e.TimeMs) <= SameMomentMs).MinBy(q => Math.Abs(q.TimeMs - e.TimeMs));
            if (e.Type == SniffEventType.AuraApplied)
                aura.Apply(e, step, sniff.Areas.LastOrDefault(a => a.Packet <= e.Packet).Zone);
            else
                aura.Remove(e, step);
        }
    }

    /// <summary>The areas of spell_area by the spell.</summary>
    private async Task<ILookup<uint, uint>> ReadKnownAreas(IEnumerable<uint> spellIds)
    {
        var rows = await sql.ExecuteSelectSql($"SELECT `spell`, `area` FROM `spell_area` WHERE `spell` IN ({string.Join(", ", spellIds)})");
        return rows.ToLookup(row => Convert.ToUInt32(rows.Value(row, 0)), row => Convert.ToUInt32(rows.Value(row, 1)));
    }

    /// <param name="aura">of the player</param>
    /// <param name="knownAreas">where the database gives it already</param>
    private async Task<SniffCandidate> ToCandidate(Aura aura, List<uint> knownAreas)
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
        notes.Add("The area is the whole zone: check whether it should be a smaller area or have more rows");

        var update = new SpellAreaUpdate
        {
            Spell = aura.Spell, Area = (uint)aura.Zone, QuestStart = aura.Start, QuestStartActive = aura.StartActive, QuestEnd = aura.End,
            Comment = spells.GetName(aura.Spell)
        };
        return new SniffCandidate
        {
            Id = $"phase:{aura.Spell}", Kind = Kind, Confidence = ConfidenceOf(aura), Notes = notes, Packets = aura.Packets.Take(SniffCandidate.MaxPackets).ToList(),
            Subject = spells.Named(aura.Spell),
            Title = $"{spells.Named(aura.Spell)} in zone {parameters.Named("ZoneAreaParameter", (uint)aura.Zone)}" +
                    (aura.Start != 0 ? $", from {await database.NamedQuest(aura.Start)} {(aura.StartActive ? "taken" : "rewarded")}" : "") +
                    (aura.End != 0 ? $", until {await database.NamedQuest(aura.End)} rewarded" : ""),
            Details = new { zone = aura.Zone, questStart = aura.Start, questStartActive = aura.StartActive, questEnd = aura.End, applied = aura.Applied, removed = aura.Removed },
            CreateQuery = aura.Zone == 0 ? null : _ => Task.FromResult<IQuery?>(spellAreas.TryBulkReplace([update]))
        };
    }

    private static ExtractionConfidence ConfidenceOf(Aura aura) => aura switch
    {
        { Caster: not null } or { Start: 0 } => ExtractionConfidence.Low,
        { End: not 0 } => ExtractionConfidence.High,
        _ => ExtractionConfidence.Medium
    };

    private bool IsPhasing(uint spell) => spells.HasAura(spell, a => a is SpellAuraType.Phase or SpellAuraType.PhaseGroup or SpellAuraType.PhaseAlwaysVisible or
        SpellAuraType.ModInvisibilityDetect or SpellAuraType.ModInvisibility);
}
