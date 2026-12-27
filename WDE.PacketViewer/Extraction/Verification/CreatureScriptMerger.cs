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
    Flight,
    AmbientSpell,
    AmbientEmotes,
    AmbientLines
}

public readonly record struct ScriptSubject(ScriptSubjectKind Kind, uint Id = 0);

/// <summary>An event of the draft in the place of one of the script, or after them when there is none. From 0.</summary>
public readonly record struct TakenEvent(int Draft, int? InsteadOf, IReadOnlyList<ScriptSubject> Subjects, string? Why = null);

/// <summary>How to put the draft of a sniff into a script which is there already.</summary>
public sealed record MergePlan(IReadOnlyList<TakenEvent> Taken, IReadOnlyList<string> Notes)
{
    public bool IsEmpty => Taken.Count == 0;
}

/// <summary>Keeps what the sniff confirms, or tells nothing about, and takes the rest from the draft.</summary>
public static class CreatureScriptMerger
{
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
            var better = drafted.Where(d => d.Count() == 1 && subjects.Contains(d.First())).Select(d => (int?)d.Key).FirstOrDefault();
            if (better is { } draftEvent && subjects.Count == 1 && known[subjects[0]].Count() == 1 && !script.EventsWithMore.Contains(index))
                taken.Add(new TakenEvent(draftEvent, index, subjects, why));
            else
                notes.Add($"Event {index} differs, but it does several things, or shares them with other events. Change it by hand: {why}");
        }

        for (int i = 0; i < draft.Events; ++i)
        {
            var subjects = drafted[i].ToList();
            if (taken.Any(t => t.Draft == i) || subjects.Count > 0 && subjects.All(known.Contains))
                continue;
            // only lines, and another event says them already
            var lines = draft.Lines.Where(l => l.Place == new ScriptPlace(ScriptPart.Event, i)).ToList();
            if (lines.Count > 0 && subjects.All(s => s.Kind is ScriptSubjectKind.AggroLine or ScriptSubjectKind.DeathLine or ScriptSubjectKind.SpawnLine) && lines.All(l => l.Texts.All(script.Says)))
                continue;
            // a script which this one starts plays them already
            if (draft.Ambient.Where(a => a.Place == new ScriptPlace(ScriptPart.Event, i)).ToList() is { Count: > 0 } ambient && ambient.All(a => a.Action.Kind == AmbientKind.Emotes && a.Action.Emotes.All(script.EmotesElsewhere.Contains)))
                continue;
            // the mode of a caster and such: only together with a whole new script
            if (subjects.Count == 0 && script.Events > 0)
                continue;
            taken.Add(new TakenEvent(i, null, subjects));
        }

        foreach (var line in check.Missing.Where(m => m.Text != null))
            if (line.Spell is { } spell)
            {
                // (the event of the draft has the line already)
                var subject = new ScriptSubject(ScriptSubjectKind.Spell, spell);
                if (!taken.Any(t => t.Subjects.Contains(subject)))
                    notes.Add($"The script lacks {line.What}: '{line.Text}'. Add it to {(known[subject].FirstOrDefault(e => e.HasValue) is { } index ? $"event {index}" : "an event with the spell, instead of the one of its spell list")}");
            }
            else if (script.Lines.Count > 0)
                notes.Add($"The script lacks {line.What}: '{line.Text}'. Add it to the event with the other lines");
        foreach (var unseen in check.Checks.Where(c => c.Result == VerificationResult.NotSeen))
            notes.Add($"{(unseen.Place.Part == ScriptPart.Event ? "Event" : "Spell list position")} {unseen.Place.Index} is kept, but {unseen.What}: {unseen.Why}");
        return new MergePlan(taken, notes);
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
        foreach (var flight in script.Flights)
            yield return Of(flight.Place, ScriptSubjectKind.Flight);
        foreach (var ambient in script.Ambient)
            yield return Of(ambient.Place, ambient.Action.Kind switch
            {
                AmbientKind.Spell => ScriptSubjectKind.AmbientSpell, AmbientKind.Emotes => ScriptSubjectKind.AmbientEmotes, _ => ScriptSubjectKind.AmbientLines
            }, ambient.Action.Spell);
    }
}
