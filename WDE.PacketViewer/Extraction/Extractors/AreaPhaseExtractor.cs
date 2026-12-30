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

/// <summary>Phases of the player (Cataclysm and newer) with the quest steps which switch them, as phase_area rows and
/// their conditions.</summary>
[AutoRegister]
[SingleInstance]
public class AreaPhaseExtractor : ISniffCandidateExtractor
{
    /// <summary>The phase of everybody.</summary>
    private const uint DefaultPhase = 169;

    private readonly IPhaseAreaProvider? phaseAreas;
    private readonly IDatabaseProvider database;
    private readonly IParameterFactory parameters;
    private readonly IDbcSpellService spells;
    private readonly IPhaseStore phaseStore;

    public AreaPhaseExtractor(IEnumerable<IPhaseAreaProvider> phaseAreas, IDatabaseProvider database, IParameterFactory parameters, IDbcSpellService spells, IPhaseStore phaseStore)
    {
        this.phaseAreas = phaseAreas.FirstOrDefault();
        this.database = database;
        this.parameters = parameters;
        this.spells = spells;
        this.phaseStore = phaseStore;
    }

    public string Kind => "areaphase";
    public string Description => "Phases of the player with the quest steps which switch them on and off (phase_area and conditions)";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (phaseAreas == null || context.OnlyEntry.HasValue)
            return;

        var phases = Find(context);
        var known = await phaseAreas.GetAreas(phases.Keys);
        var ofSpells = spells.PhasesOfPlayerAuras(context.Sniffs);
        var withoutQuest = new List<FoundPhase>();
        foreach (var phase in phases.Values.OrderBy(p => p.Phase))
        {
            token.ThrowIfCancellationRequested();
            if (ofSpells.TryGetValue(phase.Phase, out var spell))
            {
                // (who gets into the vehicle has the phase, and there is nothing to write)
                if (context.IncludeExisting || !known.ContainsKey(phase.Phase) && !spells.IsBoarding(spell))
                    result.Add(OfSpell(phase, spell, context.PhasingAuras.GetValueOrDefault(spell)));
            }
            // nothing to write of these, and a zone can have a hundred of them
            else if (phase.Conditions.Count == 0 && phase.OnlySeenWithQuest == null && !known.ContainsKey(phase.Phase))
            {
                // (the client data does not know it: the newer game brought it)
                if (!context.HasNewerClient || phaseStore.IsCosmetic(phase.Phase) != null)
                    withoutQuest.Add(phase);
            }
            else if (context.IncludeExisting || !known.ContainsKey(phase.Phase))
                result.Add(await ToCandidate(context, phase, known.GetValueOrDefault(phase.Phase)));
        }
        result.AddRange(withoutQuest.GroupBy(p => p.Zone).Select(OfZone));
    }

    private static Dictionary<uint, FoundPhase> Find(SniffExtractionContext context)
    {
        var phases = new Dictionary<uint, FoundPhase>();
        foreach (var sniff in context.Sniffs)
            foreach (var phase in PhaseFinder.Find(sniff.Events, sniff.Areas, sniff.PlayerGuid is { } player ? player.ToHexString() : null))
                // of several sniffs the one which explains it better
                if (phase.Phase != DefaultPhase && (!phases.TryGetValue(phase.Phase, out var other) || Rate(phase) > Rate(other)))
                    phases[phase.Phase] = phase;
        return phases;
    }

    /// <param name="context">of the sniffs</param>
    /// <param name="phase">seen in the sniffs</param>
    /// <param name="knownAreas">where the database has it already, null = nowhere</param>
    private async Task<SniffCandidate> ToCandidate(SniffExtractionContext context, FoundPhase phase, IReadOnlyList<uint>? knownAreas)
    {
        var notes = new List<string>();
        var existing = new List<string>();
        if (knownAreas != null)
        {
            foreach (var line in await phaseAreas!.GetConditions(phase.Phase))
                existing.Add($"[{line.ElseGroup}] {(string.IsNullOrEmpty(line.Comment) ? Describe(line) : line.Comment)}");
            notes.Add($"The database has the phase already, area {string.Join(", ", knownAreas)}. Applying this replaces its conditions");
        }

        var conditions = new List<PhaseCondition>();
        foreach (var condition in phase.Conditions)
            if (await ToCondition(phase.Phase, condition, notes) is { } converted)
                conditions.Add(converted);
        AddDoubts(context, phase, notes);

        // (the comment of the rows stays short, names are only for the title)
        var titleSteps = StepsOf(phase.Begin is { } b ? b.Describe(await database.NamedQuest(b.Quest)) : null, phase.End is { } e ? e.Describe(await database.NamedQuest(e.Quest)) : null);
        var subject = $"Phase {parameters.Named("PhaseParameter", phase.Phase)}";
        var update = new PhaseAreaUpdate { Phase = phase.Phase, Area = (uint)phase.Zone, Comment = StepsOf(phase.Begin?.ToString(), phase.End?.ToString()), Conditions = conditions };
        return new SniffCandidate
        {
            Id = $"areaphase:{phase.Phase}", Kind = Kind, Confidence = ConfidenceOf(phase, conditions.Count == phase.Conditions.Count), Notes = notes,
            Packets = phase.Packets.Take(SniffCandidate.MaxPackets).ToList(), Subject = subject,
            Title = $"{subject} in zone {Zone(phase.Zone)}{(titleSteps.Length > 0 ? ", " + titleSteps : "")}",
            Details = new
            {
                zone = phase.Zone, conditions = conditions.Select(c => c.Comment).ToList(),
                databaseConditions = existing.Count > 0 ? existing : null, unexplainedChanges = phase.Unexplained
            },
            // without a condition, or without the one of its start, everybody would have the phase all the time
            CreateQuery = phase.Zone == 0 || conditions.Count == 0 || StartIsUnknown(phase) || phase.Vehicle != null || phase.Missing > 0 ? null : _ => Task.FromResult<IQuery?>(phaseAreas!.Insert(update))
        };
    }

    private static bool StartIsUnknown(FoundPhase phase) => phase is { Begin: null, FromTheStart: false };

    /// <summary>The spell gives it, phase_area would give it to everybody in the zone.</summary>
    /// <param name="phase">of the player</param>
    /// <param name="spell">gives it</param>
    /// <param name="aura">how the player got the aura of the spell, null = not known</param>
    private SniffCandidate OfSpell(FoundPhase phase, uint spell, SeenPlayerAura? aura)
    {
        var subject = $"Phase {parameters.Named("PhaseParameter", phase.Phase)}";
        return new SniffCandidate
        {
            Id = $"areaphase:{phase.Phase}", Kind = Kind, Confidence = ExtractionConfidence.Low, Subject = subject,
            Packets = phase.Packets.Take(SniffCandidate.MaxPackets).ToList(),
            Title = $"{subject} in zone {Zone(phase.Zone)} comes from {spells.Named(spell)}",
            Notes = [aura is { Caster: null, IsOfPlayer: false }
                ? "An aura of the player gives the phase, and no creature casts it: rather a row of that aura in spell_area is needed (see its own suggestion), or a script, and no row for the phase"
                : "An aura of the player gives the phase: the script which casts the spell is needed, and no row for the area"],
            Details = new { zone = phase.Zone, spell }
        };
    }

    private void AddDoubts(SniffExtractionContext context, FoundPhase phase, List<string> notes)
    {
        if (phase.Vehicle is { } vehicle)
            notes.Add($"The player got on {(context.Creatures.Find(c => c.GuidString == vehicle) is { } found ? $"{found.Name} ({found.Entry})" : "a vehicle")} right before it became active: probably the script of the vehicle gives it as long as the player sits there, and rows for the area would give it to everybody");
        if (phase is { EnteredArea: { } area, Begin: not null })
            notes.Add($"The player came into the area {Zone(area)} in the same moment: that can be the reason, and the quest did something then by chance. Look at the conditions of the other phases of the area");
        if (phase.Begin == null)
            notes.Add(phase.FromTheStart ? "It was active when the sniff started" : "No quest did anything when it became active: find out what starts it first");
        if (phase.OnlySeenWithQuest is { } quest)
            notes.Add($"It was first seen after quest {quest} was taken: maybe it needs the quest to be in progress");
        if (phase is { IsBeginDeduced: true, Begin: { } begin })
            notes.Add($"The player was there before quest {begin.Quest} was taken, and it was not active: so it needs the quest. Nothing happened to the quest when it became active");
        if (phase.Missing > 0)
            notes.Add($"It was not active {phase.Missing.Times()} though these conditions were met at the same place: {(phase.End == null ? "something ended it which was not seen" : "it needs something else, too")}, so nothing is written");
        else if (phase.End == null)
            notes.Add("What ends it was not seen");
        if (phase.Unexplained > 0)
            notes.Add($"It changed {phase.Unexplained.Times()} without a quest: the player walked into or out of a smaller area, or a script or an aura switches it");
        if (phase.Contradictions > 0)
            notes.Add($"It was active {phase.Contradictions.Times()} when these conditions were not met: there is another reason for it, e.g. another quest");
        notes.Add("The area is the whole zone: check whether it should be a smaller area");
    }

    private static string StepsOf(string? begin, string? end) => (begin, end) switch
    {
        (null, null) => "",
        (_, null) => $"from {begin}",
        (null, _) => $"until {end}",
        _ => $"from {begin}, until {end}"
    };

    /// <param name="phase">seen in the sniffs</param>
    /// <param name="complete">all of its conditions can be written</param>
    private static ExtractionConfidence ConfidenceOf(FoundPhase phase, bool complete) =>
        phase.Contradictions > 0 || phase.Missing > 0 || phase.Conditions.Count == 0 || phase is { EnteredArea: not null, Begin: not null } || phase.Vehicle != null ? ExtractionConfidence.Low
        : complete && phase is { Begin: not null, End: not null, IsBeginDeduced: false } ? ExtractionConfidence.High : ExtractionConfidence.Medium;

    /// <summary>One line for all phases of the zone which no quest switches.</summary>
    private SniffCandidate OfZone(IGrouping<int, FoundPhase> zone)
    {
        var ids = zone.Select(p => p.Phase).ToList();
        return new SniffCandidate
        {
            Id = $"areaphase:zone:{zone.Key}", Kind = Kind, Confidence = ExtractionConfidence.Low,
            Packets = zone.SelectMany(p => p.Packets.Take(1)).Distinct().Order().Take(SniffCandidate.MaxPackets).ToList(),
            Title = $"{ids.Count} phase{(ids.Count == 1 ? "" : "s")} in zone {Zone(zone.Key)} which no quest switches: {ids.First(MaxPhasesInTitle)}",
            Notes = ["They come and go with smaller areas, a script or an aura, or they are always there: nothing is known to write as their conditions"],
            Details = new { zone = zone.Key, phases = zone.Select(p => new { phase = p.Phase, activeFromTheStart = p.FromTheStart, changes = p.Unexplained }).ToList() }
        };
    }

    private const int MaxPhasesInTitle = 8;

    private string Zone(int zone) => parameters.Named("ZoneAreaParameter", (uint)zone);

    private static int Rate(FoundPhase phase) => (phase.Begin != null ? 2 : 0) + (phase.End != null ? 2 : 0) - (phase.Contradictions > 0 || phase.Missing > 0 ? 3 : 0);

    private static string Describe(ICondition line) =>
        $"type {line.ConditionType}: {line.ConditionValue1}, {line.ConditionValue2}, {line.ConditionValue3}{(line.NegativeCondition != 0 ? ", negated" : "")}";

    private async Task<PhaseCondition?> ToCondition(uint phase, FoundPhaseCondition condition, List<string> notes)
    {
        var not = condition.Negated ? "not " : "";
        if (condition.Credit == 0)
        {
            var states = string.Join(" | ", new[]
            {
                condition.States.HasFlag(PhaseQuestStates.Taken) ? "in progress" : null,
                condition.States.HasFlag(PhaseQuestStates.Complete) ? "complete" : null,
                condition.States.HasFlag(PhaseQuestStates.Rewarded) ? "rewarded" : null
            }.Where(s => s != null));
            return new PhaseCondition(condition.Quest, condition.States, 0, 0, condition.Negated, $"Apply Phase {phase} if Quest {condition.Quest} is {not}{states}");
        }
        if (!phaseAreas!.HasObjectiveConditions)
        {
            notes.Add($"It depends on objective {condition.Credit} of quest {condition.Quest}, this core has no condition for objectives");
            return null;
        }
        var objective = (await database.GetQuestObjectives(condition.Quest)).FirstOrDefault(o => o.ObjectId == condition.Credit);
        if (objective == null)
        {
            notes.Add($"It depends on objective {condition.Credit} of quest {condition.Quest}, which the database doesn't have");
            return null;
        }
        return new PhaseCondition(condition.Quest, 0, objective.ObjectiveId, objective.Amount, condition.Negated,
            $"Apply Phase {phase} if Questobjective {objective.ObjectiveId} ({objective.Description}) is {not}done");
    }
}
