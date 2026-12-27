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

    private sealed class Aura
    {
        public int Zone;
        public uint Start, End;
        public bool StartActive;
        public int Applied, Removed;
        public string? Caster;
        public List<int> Packets { get; } = new();
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (context.OnlyEntry.HasValue)
            return;

        var auras = new Dictionary<uint, Aura>();
        foreach (var sniff in context.Sniffs)
        {
            if (sniff.PlayerGuid is not { } playerGuid)
                continue;
            var player = playerGuid.ToHexString();
            var questSteps = sniff.Events.Where(e => e.Type is SniffEventType.QuestAccept or SniffEventType.QuestReward && e.Quest.HasValue).ToList();
            foreach (var e in sniff.Events)
            {
                if (e.Guid != player || e.Spell is not { } spell || e.Type is not (SniffEventType.AuraApplied or SniffEventType.AuraRemoved) || e.DurationMs.HasValue || !IsPhasing(spell))
                    continue;
                if (!auras.TryGetValue(spell, out var aura))
                    aura = auras[spell] = new Aura();
                aura.Packets.Add(e.Packet);
                var step = questSteps.Where(q => Math.Abs(q.TimeMs - e.TimeMs) <= SameMomentMs).MinBy(q => Math.Abs(q.TimeMs - e.TimeMs));
                if (e.Type == SniffEventType.AuraApplied)
                {
                    aura.Applied++;
                    if (aura.Zone == 0)
                        aura.Zone = sniff.Areas.LastOrDefault(a => a.packet <= e.Packet).zone;
                    if (step != null && aura.Start == 0)
                    {
                        aura.Start = step.Quest!.Value;
                        aura.StartActive = step.Type == SniffEventType.QuestAccept;
                    }
                    if (e.Target != null && e.Target != player)
                        aura.Caster ??= e.Target;
                }
                else
                {
                    aura.Removed++;
                    if (step is { Type: SniffEventType.QuestReward } && aura.End == 0)
                        aura.End = step.Quest!.Value;
                }
            }
        }
        if (auras.Count == 0)
            return;

        var known = new Dictionary<uint, List<uint>>();
        var rows = await sql.ExecuteSelectSql($"SELECT `spell`, `area` FROM `spell_area` WHERE `spell` IN ({string.Join(", ", auras.Keys)})");
        foreach (var row in rows)
        {
            var spell = Convert.ToUInt32(rows.Value(row, 0));
            if (!known.TryGetValue(spell, out var areas))
                known[spell] = areas = new List<uint>();
            areas.Add(Convert.ToUInt32(rows.Value(row, 1)));
        }

        foreach (var (spell, aura) in auras)
        {
            var notes = new List<string>();
            if (aura is { Start: not 0, StartActive: false } && aura.Start == aura.End)
            {
                notes.Add($"It was removed and applied again when quest {aura.Start} was rewarded");
                aura.Start = aura.End = 0;
            }
            if (known.TryGetValue(spell, out var areas))
            {
                if (!context.IncludeExisting)
                    continue;
                notes.Add($"spell_area has the spell already, area {string.Join(", ", areas)}");
            }
            var confidence = aura.Start != 0 ? aura.End != 0 ? ExtractionConfidence.High : ExtractionConfidence.Medium : ExtractionConfidence.Low;
            if (aura.Caster != null)
            {
                confidence = ExtractionConfidence.Low;
                notes.Add($"It was cast by {aura.Caster}: a script or a quest spell gives it, spell_area is only needed to give it back after a relog");
            }
            if (aura.Start == 0)
                notes.Add("No quest was taken or rewarded when it was applied");
            if (aura.End == 0)
                notes.Add("The quest which ends it was not seen");
            notes.Add("The area is the whole zone: check whether it should be a smaller area or have more rows");

            var update = new SpellAreaUpdate
            {
                Spell = spell, Area = (uint)aura.Zone, QuestStart = aura.Start, QuestStartActive = aura.StartActive, QuestEnd = aura.End,
                Comment = spells.GetName(spell)
            };
            result.Add(new SniffCandidate
            {
                Id = $"phase:{spell}", Kind = Kind, Confidence = confidence, Notes = notes, Packets = aura.Packets.Take(10).ToList(),
                Subject = spells.Named(spell),
                Title = $"{spells.Named(spell)} in zone {parameters.Named("ZoneAreaParameter", (uint)aura.Zone)}" +
                        (aura.Start != 0 ? $", from {await database.NamedQuest(aura.Start)} {(aura.StartActive ? "taken" : "rewarded")}" : "") +
                        (aura.End != 0 ? $", until {await database.NamedQuest(aura.End)} rewarded" : ""),
                Details = new { zone = aura.Zone, questStart = aura.Start, questStartActive = aura.StartActive, questEnd = aura.End, applied = aura.Applied, removed = aura.Removed },
                CreateQuery = aura.Zone == 0 ? null : _ => Task.FromResult<IQuery?>(spellAreas.TryBulkReplace(new[] { update }))
            });
        }
    }

    private bool IsPhasing(uint spell)
    {
        if (!spells.Exists(spell))
            return false;
        for (int i = 0, count = spells.GetSpellEffectsCount(spell); i < count; ++i)
            if (spells.GetSpellAuraType(spell, i) is SpellAuraType.Phase or SpellAuraType.PhaseGroup or SpellAuraType.PhaseAlwaysVisible or
                SpellAuraType.ModInvisibilityDetect or SpellAuraType.ModInvisibility)
                return true;
        return false;
    }
}
