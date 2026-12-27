using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>What the events of a script are about: two scripts with the same subject do the same thing, maybe in another way.</summary>
public enum ScriptSubjectKind
{
    Spell,
    AggroLine,
    DeathLine,
    SpawnLine,
    FightLine,
    Flight,
    AmbientSpell,
    AmbientEmotes,
    AmbientLines
}

public readonly record struct ScriptSubject(ScriptSubjectKind Kind, uint Id = 0);

/// <summary>An event of the draft in the place of one of the script, or after them when there is none. From 0.</summary>
/// <param name="Draft">the index in the draft</param>
/// <param name="InsteadOf">the index in the script</param>
/// <param name="Subjects">what it is about</param>
/// <param name="Why">what was wrong with the replaced one</param>
/// <param name="Faults">of the replaced one. The rest of it stays: the sniff has nothing against it, and the draft is only a guess there. None = all of it is right, but the draft does more</param>
public readonly record struct TakenEvent(int Draft, int? InsteadOf, IReadOnlyList<ScriptSubject> Subjects, string? Why = null, ScriptFaults Faults = ScriptFaults.None)
{
    /// <summary>The times in the sniff, null = not known.</summary>
    public SeenTimes? Seen { get; init; }
}

/// <summary>What an event of the draft says is added to one of the script, which casts the spell already. From 0.</summary>
/// <param name="Draft">the index in the draft</param>
/// <param name="Event">the index in the script</param>
/// <param name="Texts">what is said</param>
public readonly record struct TakenLines(int Draft, int Event, IReadOnlyList<string> Texts);

/// <summary>An event of the script runs only in these difficulties from now on: the draft has another one for the rest.</summary>
public readonly record struct LimitedEvent(int Event, DungeonModes Modes);

/// <summary>How to put the draft of a sniff into a script which is there already.</summary>
public sealed record MergePlan(IReadOnlyList<TakenEvent> Taken, IReadOnlyList<string> Notes)
{
    public IReadOnlyList<TakenLines> Lines { get; init; } = [];
    public IReadOnlyList<LimitedEvent> Limited { get; init; } = [];
    public bool IsEmpty => Taken.Count == 0 && Lines.Count == 0;
}

/// <summary>Keeps what the sniff confirms, or tells nothing about, and takes the rest from the draft.</summary>
public static class CreatureScriptMerger
{
    private const int Always = 100;
    /// <summary>So few first casts, so much later than the timer, are no other timer: something kept the creature from casting.</summary>
    private const int FewTimes = 3, FarLater = 4;

    /// <param name="script">the script which is there</param>
    /// <param name="check">what the sniff tells about it</param>
    /// <param name="draft">the script made from the sniff</param>
    public static MergePlan Plan(ScriptedCreature script, CreatureVerification check, ScriptedCreature draft)
    {
        var known = SubjectsOf(script).ToLookup(s => s.Subject, s => s.Event);
        var drafted = SubjectsOf(draft).Where(s => s.Event.HasValue).ToLookup(s => s.Event!.Value, s => s.Subject);
        var ownSubjects = SubjectsOf(script).Where(s => s.Event.HasValue).ToLookup(s => s.Event!.Value, s => s.Subject);
        var wrong = check.Checks.Where(c => c.Result == VerificationResult.Differs).ToLookup(c => c.Place);
        var taken = new List<TakenEvent>();
        var notes = new List<string>();
        var limited = new List<LimitedEvent>();

        foreach (var differing in wrong)
        {
            var why = string.Join("; ", differing.Select(d => $"{d.What}: {d.Why}"));
            if (differing.Key.Part == ScriptPart.SpellList)
            {
                notes.Add($"The position {differing.Key.Index} of the spell list differs, change creature_spell_list: {why}");
                continue;
            }
            var index = differing.Key.Index;
            var subjects = ownSubjects[index].Distinct().ToList();
            var right = differing.Select(d => d.RightSpell).OfType<uint>().Select(spell => new ScriptSubject(ScriptSubjectKind.Spell, spell)).ToList();
            var better = drafted.Where(d => d.Count() == 1 && (subjects.Contains(d.First()) || right.Contains(d.First()))).Select(d => (int?)d.Key).FirstOrDefault();
            // heroic dungeons have spells of their own: the one of the script can be right in the others
            if (better is { } ofMode && right.Contains(drafted[ofMode].First()) && draft.EventModes.TryGetValue(ofMode, out var modes) && !script.EventModes.ContainsKey(index))
            {
                taken.Add(new TakenEvent(ofMode, null, drafted[ofMode].ToList()));
                limited.Add(new LimitedEvent(index, DungeonModes.Dungeons & ~modes));
                notes.Add($"Event {index} is limited to the other difficulties, in {modes.Describe()} a new event does it: {why}");
                continue;
            }
            if (differing.All(d => (d.Faults & ~ScriptFaults.Chance) == ScriptFaults.FirstTime && d.Seen is { FirstCount: < FewTimes, First: { } first }
                && script.Casts.Any(c => c.Place == d.Place && c.How is { } how && first.Max > FarLater * how.FirstMax)))
            {
                notes.Add($"Event {index} is kept, but {why}. That is too seldom and too late to change its timer: check if it needs a chance or a condition");
                continue;
            }
            if (better is { } draftEvent && subjects.Count == 1 && known[subjects[0]].Count() == 1 && !script.EventsWithMore.Contains(index))
                taken.Add(new TakenEvent(draftEvent, index, subjects, why,
                    differing.Aggregate(ScriptFaults.None, (all, check) => all | check.Faults)) { Seen = differing.Select(d => d.Seen)
                    .FirstOrDefault(s => s != null) });
            else
                notes.Add($"Event {index} differs, but it does several things, or shares them with other events. Change it by hand: {why}");
        }

        for (int i = 0; i < draft.Events; ++i)
        {
            var subjects = drafted[i].ToList();
            if (taken.Any(t => t.Draft == i) || subjects.Count > 0 && subjects.All(known.Contains))
                continue;
            // the script has a part of it at the same moment: the event of the draft does that, and the rest
            if (EventWithPartOf(i) is { } part)
            {
                taken.Add(new TakenEvent(i, part, subjects, "right, but it did not do all of it"));
                continue;
            }
            // only lines, and another event says them already
            var lines = draft.Lines.Where(l => l.Place == new ScriptPlace(ScriptPart.Event, i)).ToList();
            if (lines.Count > 0 && subjects.All(s => s.Kind is ScriptSubjectKind.AggroLine or ScriptSubjectKind.DeathLine or ScriptSubjectKind.SpawnLine
                or ScriptSubjectKind.FightLine) && lines.All(l => l.Texts.All(script.Says)))
                continue;
            // a script which this one starts plays them already
            if (draft.Ambient.Where(a => a.Place == new ScriptPlace(ScriptPart.Event, i)).ToList() is { Count: > 0 } ambient && ambient.All(a => a.Action.Kind switch
                {
                    AmbientKind.Emotes => a.Action.Emotes.Any(script.EmotesElsewhere.Contains), AmbientKind.Spell => script.CastsElsewhere.Contains(a.Action.Spell), _ => false
                }))
                continue;
            // the mode of a caster and such: only together with a whole new script. (but it can start lists with new spells)
            if (subjects.Count == 0 && script.Events > 0 && !(draft.Started.TryGetValue(new ScriptPlace(ScriptPart.Event, i), out var started)
                && started.Casts.Count > 0 && !started.Casts.Any(HasSpell)))
                continue;
            taken.Add(new TakenEvent(i, null, subjects));
        }

        var addedLines = new List<TakenLines>();
        foreach (var line in check.Missing.Where(m => m.Text != null))
            if (line.Spell is { } spell)
            {
                // (the event of the draft has the line already)
                var subject = new ScriptSubject(ScriptSubjectKind.Spell, spell);
                if (LinesFor(spell, line.Text!) is { } lines)
                {
                    if (!addedLines.Any(l => l.Event == lines.Event))
                        addedLines.Add(lines);
                }
                else if (!taken.Any(t => t.Subjects.Contains(subject)))
                {
                    var where = known[subject].FirstOrDefault(e => e.HasValue) is { } index ? $"event {index}" : "an event with the spell, instead of the one of its spell list";
                    notes.Add($"The script lacks {line.What}: '{line.Text}'. Add it to {where}");
                }
            }
            else if (script.Lines.Count > 0)
                notes.Add($"The script lacks {line.What}: '{line.Text}'. Add it to the event with the other lines");
        foreach (var unseen in check.Checks.Where(c => c.Result == VerificationResult.NotSeen))
            notes.Add($"{(unseen.Place.Part == ScriptPart.Event ? "Event" : "Spell list position")} {unseen.Place.Index} is kept, but {unseen.What}: {unseen.Why}");
        return new MergePlan(taken, notes) { Lines = addedLines, Limited = limited };

        bool HasSpell(uint spell) => script.CastsElsewhere.Contains(spell) || script.Casts.Any(c => c.Spell == spell) || script.Ambient.Any(a => a.Action.Spell == spell);

        // null = the event which casts it is not the only one, has no place for the line, or is replaced
        TakenLines? LinesFor(uint spell, string text)
        {
            if (known[new ScriptSubject(ScriptSubjectKind.Spell, spell)].ToList() is not [{ } index] || script.EventsWithoutRoom.Contains(index) || taken.Any(t => t.InsteadOf == index))
                return null;
            foreach (var cast in draft.Casts.Where(c => c.Spell == spell))
                if (draft.Lines.Where(l => l.Place == cast.Place).ToList() is { Count: 1 } said && said[0].Texts.Contains(text) && !said[0].Texts.Any(script.Says))
                    return new TakenLines(cast.Place.Index, index, said[0].Texts);
            return null;
        }

        int? EventWithPartOf(int draftEvent)
        {
            var casts = draft.Casts.Where(c => c.Place == new ScriptPlace(ScriptPart.Event, draftEvent)).ToList();
            if (casts.Count < 2 || casts[0].How is not { } how)
                return null;
            foreach (var old in casts.SelectMany(c => known[new ScriptSubject(ScriptSubjectKind.Spell, c.Spell)]).OfType<int>().Distinct())
                if (!script.EventsWithMore.Contains(old) && !taken.Any(t => t.InsteadOf == old) && ownSubjects[old].All(drafted[draftEvent].Contains) &&
                    script.Casts.Where(c => c.Place == new ScriptPlace(ScriptPart.Event, old)).All(c => c.Chance == Always && c.How?.Cast == how.Cast))
                    return old;
            return null;
        }
    }

    /// <summary>Event null = in the spell list, or in a script which this one starts.</summary>
    private readonly record struct EventSubject(int? Event, ScriptSubject Subject);

    private static IEnumerable<EventSubject> SubjectsOf(ScriptedCreature script)
    {
        static EventSubject Of(ScriptPlace place, ScriptSubjectKind kind, uint id = 0) => new(place.Part == ScriptPart.Event ? place.Index : null, new ScriptSubject(kind, id));
        foreach (var cast in script.Casts)
            yield return Of(cast.Place, ScriptSubjectKind.Spell, cast.Spell);
        foreach (var spell in script.CastsElsewhere)
            yield return new EventSubject(null, new ScriptSubject(ScriptSubjectKind.Spell, spell));
        foreach (var line in script.Lines)
            if (line.When is { } when)
                yield return Of(line.Place, when switch { CombatCast.Aggro => ScriptSubjectKind.AggroLine, CombatCast.Spawn => ScriptSubjectKind.SpawnLine, _ => ScriptSubjectKind.DeathLine });
            // (what it says with a spell belongs to the spell)
            else if (line.RepeatInFights != null && !script.Casts.Any(c => c.Place == line.Place))
                yield return Of(line.Place, ScriptSubjectKind.FightLine);
        foreach (var flight in script.Flights)
            yield return Of(flight.Place, ScriptSubjectKind.Flight);
        foreach (var ambient in script.Ambient)
            yield return Of(ambient.Place, ambient.Action.Kind switch
            {
                AmbientKind.Spell => ScriptSubjectKind.AmbientSpell, AmbientKind.Emotes => ScriptSubjectKind.AmbientEmotes, _ => ScriptSubjectKind.AmbientLines
            }, ambient.Action.Spell);
    }
}
