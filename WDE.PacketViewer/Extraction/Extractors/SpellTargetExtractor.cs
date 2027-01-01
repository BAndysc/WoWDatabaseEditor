using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Spells which look for a creature or an object of an entry: the client does not know which one, the sniff shows it.</summary>
[AutoRegister]
[SingleInstance]
public class SpellTargetExtractor : ISniffCandidateExtractor
{
    public const string CandidateKind = "spelltarget";
    private const int EnoughCasts = 3;

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly SpellTargetCheck check;
    private readonly ISpellTargetProvider? targets;
    private readonly IHitScriptsProvider? hitScripts;

    public SpellTargetExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, SpellTargetCheck check, IEnumerable<ISpellTargetProvider> targets, IEnumerable<IHitScriptsProvider> hitScripts)
    {
        this.database = database;
        this.spells = spells;
        this.check = check;
        this.targets = targets.FirstOrDefault();
        this.hitScripts = hitScripts.FirstOrDefault();
    }

    public string Kind => CandidateKind;
    public string Description => "Spells which look for a creature or an object of some entry, and the database does not say which: they hit nothing, or everything";

    /// <summary>For the reader of the suggestion.</summary>
    public sealed record SeenTargets(uint Spell, int Casts, uint EffectMask, IReadOnlyCollection<uint> Casters, IReadOnlyList<SeenTarget> Targets, IReadOnlyCollection<SpellTargetEntry> Database);
    public readonly record struct SeenTarget(SpellTargetKind Kind, uint Entry, int Times);

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (targets == null)
            return;
        var unseen = new UnseenSpellTargets(database, spells, check, targets,
            context.Sniffs.SelectMany(s => s.Objects.Values).Select(SpellTargetFinder.EntryOf).OfType<SpellTargetEntry>().ToHashSet());
        var creatures = context.Creatures.ToLookup(c => c.GuidString).ToDictionary(c => c.Key, c => c.First());
        foreach (var seen in SpellTargetFinder.Find(context.Sniffs, spells).OrderBy(s => s.Spell))
        {
            token.ThrowIfCancellationRequested();
            if (spells.IsOnlyCredit(seen.Spell) && !context.IncludeExisting)
                continue;
            if ((context.OnlyEntry is not { } wanted || seen.Casters.Contains(wanted)) && await unseen.Suggest(seen) is { } place)
            {
                result.Add(place);
                continue;
            }
            if (context.OnlyEntry is { } only && !seen.Casters.Contains(only) && !seen.Hits.ContainsKey(new SpellTargetEntry(SpellTargetKind.Creature, only))
                || await check.Compare(seen) is not { } compared)
                continue;
            // (the rows of another kind can allow them, too)
            if ((compared.HitsAll || compared.TakesFocus || compared.Missing.Count == 0 || compared.Known.HasOther || IsOfOtherEffect(compared)) && !context.IncludeExisting)
                continue;

            var (_, hits, known, missing) = compared;
            var name = spells.Named(seen.Spell);
            var added = missing.Select(m => new NewSpellTarget(m, SpellTargetSpawns.Find(seen.HitUnits, m, creatures, context.CreatureSpawns.GetValueOrDefault(m.Entry) ?? []))).ToList();
            var scripts = await database.GetSpellScriptNames((int)seen.Spell);
            var substitute = await SubstituteOf(compared);
            result.Add(new SniffCandidate
            {
                Id = compared.Id, Kind = Kind, Subject = name, SniffGuids = [.. seen.Units.Take(SniffCandidate.MaxGuids)], Packets = seen.Packets.Take(SpellTargetCheck.MaxShown).ToList(),
                Notes = [.. substitute != null ? new[] { substitute } : [], .. NotesOf(compared, scripts), .. added.Where(a => a.Spawn != null).Select(NoteOfSpawn), .. NotesOfCasters(context, seen.Casters)], Confidence = ConfidenceOf(compared, scripts.Count > 0, spells.IsOnlyForScripts(seen.Spell)),
                Title = $"{name}: looks for {string.Join(", ", (missing.Count > 0 ? missing : hits.Select(h => h.Target)).Take(SpellTargetCheck.MaxShown).Select(check.Describe))}",
                Details = new SeenTargets(seen.Spell, seen.Casts, seen.Search.EffectMask, seen.Casters,
                    hits.Select(h => new SeenTarget(h.Target.Kind, h.Target.Entry, h.Times)).ToList(), known.Targets),
                CreateQuery = missing.Count == 0 || compared.TakesFocus || known.HasOther || substitute != null ? null : async _ => await targets.Add(seen.Spell, seen.Search.EffectMask, targets.SupportsSpawns ? added : [.. missing.Select(m => new NewSpellTarget(m))], name)
            });
        }
    }

    /// <summary>The spell takes only the closest target, and the database has another one than the sniff, whose script waits for it: with both the wrong one can be hit.</summary>
    /// <returns>null = it has none</returns>
    private async Task<string?> SubstituteOf(CheckedSpellTargets compared)
    {
        if (hitScripts == null || !compared.Seen.Search.IsNearby || compared.Hits.Any(h => compared.Known.Targets.Contains(h.Target)))
            return null;
        var known = compared.Known.Targets.Where(t => t.Kind == SpellTargetKind.Creature).ToList();
        if (known.Count == 0)
            return null;
        var waiting = await hitScripts.WaitingFor(compared.Seen.Spell);
        return !known.Exists(t => waiting.Contains(t.Entry)) || compared.Missing.Any(t => t.Kind == SpellTargetKind.Creature && waiting.Contains(t.Entry)) ? null
            : DraftQuestion.Of($"The spell takes only the closest target, and in the database the script of {string.Join(", ", known.Where(t => waiting.Contains(t.Entry)).Take(SpellTargetCheck.MaxShown).Select(check.Describe))} waits for its hit, the one of the seen target does not. " +
                               "With rows for both the spell can hit the wrong one. No SQL is written: leave it as it is, or move the script to the seen target");
    }

    private string NoteOfSpawn(NewSpellTarget target) => $"It always hit the {check.Describe(target.Target)} with the guid {target.Spawn}, and another one is closer to the caster: " +
        (targets!.SupportsSpawns ? "the row is for this spawn only" : "this core can only choose by the entry, so the spell needs another way");

    /// <summary>The spell found what the database says nearly each time, and it has effects with targets of their own: these hit the few others, e.g. the damage of an explosion.</summary>
    private static bool IsOfOtherEffect(CheckedSpellTargets compared) => compared.Seen.Search.HasOtherTargets
        && IsOfOtherEffect(compared.Hits.Where(h => compared.Known.Targets.Contains(h.Target)).Sum(h => h.Times), compared.Hits.Where(h => compared.Missing.Contains(h.Target)).Sum(h => h.Times));

    /// <param name="known">hits of what the database has</param>
    /// <param name="others">hits of what it does not have</param>
    internal static bool IsOfOtherEffect(int known, int others) => known > 0 && !Amounts.IsAtLeast(others, known, FewHits);

    /// <summary>In percent of the hits of the known ones.</summary>
    private const int FewHits = 25;

    /// <summary>Rows for a spell which nobody casts change nothing yet.</summary>
    private IEnumerable<string> NotesOfCasters(SniffExtractionContext context, IReadOnlyCollection<uint> casters)
    {
        var templates = casters.Select(database.GetCachedCreatureTemplate).ToList();
        if (templates.Count > 0 && templates.TrueForAll(t => t != null && context.ScriptsOf(t) == null))
            yield return $"{string.Join(", ", templates.Take(SpellTargetCheck.MaxShown).Select(t => $"{t!.Name} ({t.Entry})"))} cast it in the sniff and {(templates.Count == 1 ? "has" : "have")} no script in the database: the rows help only when something casts the spell";
    }

    private static ExtractionConfidence ConfidenceOf(CheckedSpellTargets compared, bool hasServerScript, bool isOnlyForScripts)
    {
        var seen = compared.Seen;
        if (compared.HitsAll || !compared.Known.IsEmpty || seen.Search.HasOtherTargets || hasServerScript)
            return ExtractionConfidence.Low;
        // (what hits all around can have hit the only creature there)
        if (!seen.Search.IsNearby && compared.Hits.Sum(h => h.Times) < EnoughCasts)
            return ExtractionConfidence.Low;
        return !isOnlyForScripts && seen.Search.IsNearby && !seen.IsFoundByPlace && seen.Casts >= EnoughCasts ? ExtractionConfidence.High : ExtractionConfidence.Medium;
    }

    private IEnumerable<string> NotesOf(CheckedSpellTargets compared, IReadOnlyList<ISpellScriptName> scripts)
    {
        const int shown = SpellTargetCheck.MaxShown;
        var (seen, hits, known, _) = compared;
        var entries = known.Targets.Count > 0 ? string.Join(", ", known.Targets.Take(shown).Select(check.Describe)) : "no entries";
        if (compared.TakesFocus)
            yield return "It needs no rows: the spell can only be cast next to such an object (its spell focus), and without rows the server takes that one";
        else
            yield return known.IsEmpty ? $"The database does not say what the spell looks for: {SpellTargetCheck.EffectOf(seen.Search)}"
                : $"The database has {entries}{(known.HasOther ? " and rows which choose the targets in another way" : "")}";
        var hitTimes = string.Join(", ", hits.Take(shown).Select(h => $"{check.Describe(h.Target)} {h.Times} times"));
        yield return $"In {seen.Casts} casts it hit {hitTimes}{(hits.Count > shown ? $" and {hits.Count - shown} more" : "")}";
        if (seen.IsFoundByPlace)
            yield return "The packet has only a place, not whom the spell hit: the targets are what stood there";
        if (seen.Search.IsNearby && BitOperations.PopCount(seen.Search.EffectMask) > 1 && hits.Count > 1)
            yield return "Several effects look for an entry, each one takes only the closest target, and the packets do not tell which effect hit which: " +
                "with one list for all of them they can hit the same one. Give each effect its own entry";
        if (seen.Search.HasOtherTargets)
            yield return "Other effects of the spell have targets of their own: check that these are not the ones of them";
        if (seen.OnlySome.Count > 0)
            yield return DraftQuestion.Of($"It did not hit every {string.Join(", ", seen.OnlySome.Take(shown).Select(check.Describe))}: others stood closer to the caster and were left out. With the row alone all of them in the area are hit, so a condition or a script has to choose");
        else if (!seen.Search.IsNearby && hits.Sum(h => h.Times) < EnoughCasts)
            yield return "The spell hits all of the entry around, and it was seen too rarely to tell whether it hits others as well";
        else if (hits.Sum(h => h.Times) < EnoughCasts)
            yield return "It was seen too rarely to tell whether it can hit others as well: they need rows, too";
        if (scripts.Count == 0 && spells.IsOnlyForScripts(seen.Spell))
            yield return "The spell leaves all it does to a script of the server, and there is none: the rows help when a script of its target waits for the hit, or when a missile has to fly there";
        if (compared.HitsAll)
            yield return $"It hit {(compared.HitsCritters ? "even critters" : "players and creatures alike")}: rather it hits everybody and needs no rows";
        if (scripts.Count > 0)
            yield return $"The spell has a script on the server ({string.Join(", ", scripts.Select(s => s.ScriptName))}), it can choose the targets as well";
    }
}
