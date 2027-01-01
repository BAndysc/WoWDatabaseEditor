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
    /// <summary>When a spell hits it.</summary>
    HitLine,
    Flight,
    AmbientSpell,
    AmbientEmotes,
    AmbientLines,
    /// <summary>Of a creature, for the player.</summary>
    Credit,
    /// <summary>It despawns when a spell hits it.</summary>
    HitEnd
}

public readonly record struct ScriptSubject(ScriptSubjectKind Kind, uint Id = 0)
{
    public bool IsLine => Kind is ScriptSubjectKind.AggroLine or ScriptSubjectKind.DeathLine or ScriptSubjectKind.SpawnLine or ScriptSubjectKind.FightLine or ScriptSubjectKind.HitLine;
}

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
    /// <summary>It is for this position of the spell list, null = for the script.</summary>
    public int? Position { get; init; }
    /// <summary>What the event of the draft casts, but the script does already in another place.</summary>
    public IReadOnlyList<uint> Without { get; init; } = [];
    public bool IsCorrection => InsteadOf.HasValue || Position.HasValue;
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
public sealed class CreatureScriptMerger
{
    private const int Always = 100;
    /// <summary>So few casts, so much later than the timer, are no other timer: something kept the creature from casting.</summary>
    private const int FewTimes = 3, FarLater = 3;

    private readonly ScriptedCreature script, draft;
    private readonly CreatureVerification check;
    /// <summary>The events of the script with a subject.</summary>
    private readonly ILookup<ScriptSubject, int?> known;
    /// <summary>What each event is about.</summary>
    private readonly ILookup<int, ScriptSubject> drafted, ownSubjects;
    private readonly List<TakenEvent> taken = new();
    private readonly List<LimitedEvent> limited = new();
    private readonly List<TakenLines> addedLines = new();
    private readonly List<string> notes = new();

    private CreatureScriptMerger(ScriptedCreature script, CreatureVerification check, ScriptedCreature draft)
    {
        (this.script, this.check, this.draft) = (script, check, draft);
        // (the script has a spell which stands for them)
        var replaced = check.Checks.Where(c => c.Result == VerificationResult.CantTell).Select(c => c.RightSpell).OfType<uint>().Select(spell => new EventSubject(null, new ScriptSubject(ScriptSubjectKind.Spell, spell)));
        // (what else an event of the same hit does is chosen by its author)
        var answered = script.AwaitedHits.Select(h => new EventSubject(h.Key, new ScriptSubject(ScriptSubjectKind.HitEnd, h.Value)));
        known = SubjectsOf(script).Concat(answered).Concat(replaced).ToLookup(s => s.Subject, s => s.Event);
        ownSubjects = ByEvent(script);
        drafted = ByEvent(draft);
    }

    /// <param name="script">the script which is there</param>
    /// <param name="check">what the sniff tells about it</param>
    /// <param name="draft">the script made from the sniff</param>
    public static MergePlan Plan(ScriptedCreature script, CreatureVerification check, ScriptedCreature draft) => new CreatureScriptMerger(script, check, draft).Plan();

    private MergePlan Plan()
    {
        foreach (var differing in check.Checks.Where(c => c.Result == VerificationResult.Differs).GroupBy(c => c.Place))
            Correct(differing.Key, differing.ToList());
        var unseen = check.Checks.Where(c => c.Result == VerificationResult.NotSeen).ToList();
        unseen.RemoveAll(ReplaceEmotes);
        for (int i = 0; i < draft.Events; ++i)
            AddEvent(i);
        foreach (var line in check.Missing.Where(m => m.Text != null))
            AddLine(line);
        foreach (var kept in unseen)
            notes.Add($"{(kept.Place.Part == ScriptPart.Event ? "Event" : "Spell list position")} {kept.Place.Index} is kept, but {kept.What}: {kept.Why}");
        return new MergePlan(taken, notes) { Lines = addedLines, Limited = limited };
    }

    // ---- what is wrong -----------------------------------------------------------------------------

    /// <param name="place">in the script</param>
    /// <param name="differing">all of it which is wrong</param>
    private void Correct(ScriptPlace place, IReadOnlyList<ScriptCheck> differing)
    {
        var index = place.Index;
        var why = string.Join("; ", differing.Select(d => $"{d.What}: {d.Why}"));
        if (place.Part == ScriptPart.SpellList)
        {
            CorrectSpellList(index, differing, why);
            return;
        }
        var subjects = ownSubjects[index].Distinct().ToList();
        var right = differing.Select(d => d.RightSpell).OfType<uint>().Select(spell => new ScriptSubject(ScriptSubjectKind.Spell, spell)).ToList();
        var better = drafted.Where(d => d.Count() == 1 && (subjects.Contains(d.First()) || right.Contains(d.First()))).Select(d => (int?)d.Key).FirstOrDefault();
        // heroic dungeons have spells of their own: the one of the script can be right in the others
        if (better is { } ofMode && right.Contains(drafted[ofMode].First()) && draft.EventModes.TryGetValue(ofMode, out var modes)
            && (DungeonModes.Dungeons & script.EventModes.GetValueOrDefault(index, DungeonModes.Dungeons) & ~modes) is not DungeonModes.None and var others)
        {
            taken.Add(new TakenEvent(ofMode, null, drafted[ofMode].ToList()));
            limited.Add(new LimitedEvent(index, others));
            notes.Add($"Event {index} is limited to the other difficulties, in {modes.Describe()} a new event does it: {why}");
        }
        // (with the right spell both events would cast the same)
        else if (right.Where(r => !subjects.Contains(r)).SelectMany(r => known[r]).FirstOrDefault(e => e is { } own && own != index) is { } other)
            notes.Add($"Event {index} has to go, and the draft still has it: {why}. Event {other} casts that spell already");
        // (its new times would not let it run)
        else if (script.EventsWhichNeverRun.TryGetValue(index, out var reason) && reason is not (DeadEventReason.NoPhases or DeadEventReason.EmptyRange))
            notes.Add($"Event {index} is kept, change it by hand: {why}");
        else if (WhyOnlyTold(differing) is { } doubt)
            notes.Add($"Event {index} is kept, but {why}. {doubt}");
        else if (better is { } draftEvent && subjects.Count == 1 && known[subjects[0]].Count() == 1 && !script.EventsWithMore.Contains(index))
            taken.Add(new TakenEvent(draftEvent, index, subjects, ReasonOf(differing), differing.Aggregate(ScriptFaults.None, (all, one) => all | one.Faults))
            {
                Seen = differing.Select(d => d.Seen).FirstOrDefault(s => s != null)
            });
        else
            notes.Add($"Event {index} differs, but it does several things, or shares them with other events. Change it by hand: {why}");
    }

    /// <summary>The timer of the script plays only emotes which nobody saw, and the one of the draft the ones which were seen.</summary>
    private bool ReplaceEmotes(ScriptCheck unseen)
    {
        var emotes = new ScriptSubject(ScriptSubjectKind.AmbientEmotes, 0);
        if (unseen.Place is not { Part: ScriptPart.Event, Index: var index } || script.EventsWithMore.Contains(index) || ownSubjects[index].Distinct().ToList() is not [var only] || only != emotes || known[emotes].Count() != 1
            || drafted.FirstOrDefault(d => d.Count() == 1 && d.First() == emotes) is not { } better)
            return false;
        taken.Add(new TakenEvent(better.Key, index, [emotes], ReasonOf([unseen]), ScriptFaults.Action | ScriptFaults.FirstTime | ScriptFaults.Repeat));
        return true;
    }

    private void CorrectSpellList(int position, IReadOnlyList<ScriptCheck> differing, string why)
    {
        var spell = script.Casts.FirstOrDefault(c => c.Place == new ScriptPlace(ScriptPart.SpellList, position))?.Spell;
        var subject = new ScriptSubject(ScriptSubjectKind.Spell, spell ?? 0);
        if (spell != null && WhyOnlyTold(differing) is { } doubt)
            notes.Add($"The position {position} of the spell list is kept, but {why}. {doubt}");
        else if (spell != null && drafted.FirstOrDefault(d => d.Count() == 1 && d.First() == subject) is { } better && known[subject].Count() == 1)
            taken.Add(new TakenEvent(better.Key, null, [subject], ReasonOf(differing), differing.Aggregate(ScriptFaults.None, (all, one) => all | one.Faults))
            {
                Seen = differing.Select(d => d.Seen).FirstOrDefault(s => s != null), Position = position
            });
        else
            notes.Add($"The position {position} of the spell list differs, change creature_spell_list by hand: {why}");
    }

    /// <summary>What the script does now, and what is wrong with that.</summary>
    private static string ReasonOf(IReadOnlyList<ScriptCheck> differing) => string.Join("; ", differing.Select(d => $"{d.What}{CreatureDraft.Because}{d.Why}"));

    /// <returns>null = the sniff tells enough to correct it</returns>
    private string? WhyOnlyTold(IReadOnlyList<ScriptCheck> differing) =>
        differing.All(IsSeldomAndLate) ? "That is too seldom and too late to change its timer: check if it needs a chance or a condition" :
        differing.All(IsOnlyHint) ? "One cast does not tell better times: look at more fights" : null;

    /// <summary>One cast is against the event, but new times would be a guess.</summary>
    private bool IsOnlyHint(ScriptCheck differing) => script.Casts.FirstOrDefault(c => c.Place == differing.Place)?.How is { } how && differing.Seen is { } seen && (how.Cast, differing.Faults) switch
    {
        (CombatCast.LowHealth, _) => seen is { Count: 1, FirstCount: 0 },
        // (what comes at once is of the aggro)
        (CombatCast.Timed, ScriptFaults.FirstTime) => seen is { FirstCount: 1, First.Min: > OfAggroMs and var first } && how.FirstMax > MuchWider * first,
        // (the other fights went on without it)
        (CombatCast.Timed, ScriptFaults.FirstTime | ScriptFaults.Chance) => seen is { FirstCount: 1, First: { } only } && only.Min > how.FirstMax,
        _ => false
    };
    private const int OfAggroMs = 2000, MuchWider = 4;

    private bool IsSeldomAndLate(ScriptCheck differing)
    {
        if (script.Casts.FirstOrDefault(c => c.Place == differing.Place)?.How is not { } how)
            return false;
        return (differing.Faults & ~ScriptFaults.Chance) switch
        {
            ScriptFaults.FirstTime => differing.Seen is { FirstCount: < FewTimes, First: { } first } && first.Max > FarLater * how.FirstMax,
            ScriptFaults.Repeat => how.RepeatMax > 0 && differing.Seen is { RepeatCount: > 0 and < FewTimes, Repeat: { } repeat } && repeat.Min > FarLater * how.RepeatMax,
            _ => false
        };
    }

    // ---- what is missing ---------------------------------------------------------------------------

    /// <param name="index">of an event in the draft</param>
    private void AddEvent(int index)
    {
        var subjects = drafted[index].ToList();
        if (taken.Any(t => t.Draft == index) || subjects.Count > 0 && subjects.All(known.Contains) && !HealsFriendsToo(index))
            return;
        if (subjects.Count == 1 && !AnswersHit(index) && FindRareCast(subjects[0]) is { } rare)
        {
            notes.Add($"Not added: {rare.What}, but only once in {check.Fights} fights. Something starts it, see sniff_events for what comes before");
            return;
        }
        // the script has a part of it at the same moment: the event of the draft does that, and the rest
        if (EventWithPartOf(index) is { } part)
            taken.Add(new TakenEvent(index, part, subjects, "right, but it did not do all of it"));
        else if (!IsDoneElsewhere(new ScriptPlace(ScriptPart.Event, index), subjects))
        {
            var inLists = CastsOfStartedScripts(index);
            taken.Add(new TakenEvent(index, null, [.. subjects.Where(s => !(s.Kind is ScriptSubjectKind.AmbientSpell or ScriptSubjectKind.Spell && inLists.Contains(s.Id)))]) { Without = inLists });
        }
    }

    /// <summary>What an event of the draft casts, though a script which this one starts does it already. The others of the event are new.</summary>
    /// <param name="index">of the event in the draft</param>
    private IReadOnlyList<uint> CastsOfStartedScripts(int index)
    {
        var place = new ScriptPlace(ScriptPart.Event, index);
        List<uint> spells = [.. draft.Ambient.Where(a => a.Place == place && a.Action.Kind == AmbientKind.Spell).Select(a => a.Action.Spell)
            .Concat(draft.Casts.Where(c => c.Place == place && c.Answers != null).Select(c => c.Spell)).Distinct()];
        var done = spells.Where(script.CastsElsewhere.Contains).ToList();
        return done.Count < spells.Count ? done : [];
    }

    /// <summary>In so many fights a timer casts more than once.</summary>
    private const int ManyFights = 10;

    /// <summary>The moment of an answer is known, in however many fights it came.</summary>
    /// <param name="index">of the event in the draft</param>
    private bool AnswersHit(int index) => draft.Casts.Any(c => c.Place == new ScriptPlace(ScriptPart.Event, index) && c.Answers != null);

    /// <summary>For a new script it is better than nothing. But the author of this one left it out, and one cast tells no times.</summary>
    private MissingInScript? FindRareCast(ScriptSubject subject) => subject.Kind != ScriptSubjectKind.Spell || check.Fights < ManyFights ? null
        : check.Missing.FirstOrDefault(m => m.Spell == subject.Id && m is { Text: null, Seen.Count: 1 });

    /// <summary>The script heals only the creature itself with the spell, and this event its friends.</summary>
    private bool HealsFriendsToo(int draftEvent) =>
        draft.Casts.Any(c => c.Place == new ScriptPlace(ScriptPart.Event, draftEvent) && c.How is { Cast: CombatCast.HurtFriend } &&
                             draft.Casts.Any(own => own.Spell == c.Spell && own.How is { Cast: CombatCast.LowHealth }) && script.HealsOnlyItself(c.Spell));

    private int? EventWithPartOf(int draftEvent)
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

    /// <param name="place">of the event in the draft</param>
    /// <param name="subjects">what it is about</param>
    private bool IsDoneElsewhere(ScriptPlace place, IReadOnlyList<ScriptSubject> subjects)
    {
        // only lines, and another event says them already
        var lines = draft.Lines.Where(l => l.Place == place).ToList();
        if (lines.Count > 0 && subjects.All(s => s.IsLine) && lines.All(l => l.Texts.All(script.Says)))
            return true;
        // a list which this one starts says a random line already, only some of the texts are new
        if (lines.Count > 0 && lines.TrueForAll(l => l.Hit != null && l.Texts.Any(IsSaidInList)))
        {
            foreach (var line in lines)
                notes.Add($"The script lacks {ScriptDescriptions.OneOf([.. line.Texts.Where(text => !script.Says(text))])}: a script which it starts says the other lines of the same moment, add it to their group");
            return true;
        }
        // a script which this one starts plays them already
        if (draft.Ambient.Where(a => a.Place == place).ToList() is { Count: > 0 } ambient && ambient.All(a => IsPlayedElsewhere(a.Action)))
            return true;
        // the mode of a caster and such: only together with a whole new script. (but it can start lists with new spells)
        return subjects.Count == 0 && script.Events > 0 &&
               !(draft.Started.TryGetValue(place, out var started) && started.Casts.Count > 0 && !started.Casts.Any(HasSpell));
    }

    private bool IsPlayedElsewhere(AmbientAction action) => action.Kind switch
    {
        AmbientKind.Emotes => action.Emotes.Any(script.EmotesElsewhere.Contains),
        // (another event casts it for a reason of its own)
        AmbientKind.Spell => script.CastsElsewhere.Contains(action.Spell) || script.Casts.Any(c => c.Spell == action.Spell && c is { How: null, InPhase: null }),
        _ => action.Line?.Texts.Any(IsSaidInList) == true
    };

    private bool IsSaidInList(string text) => script.Started.Values.Any(s => s.Lines.Exists(line => SceneText.Same(line, text)));

    private bool HasSpell(uint spell) => script.CastsElsewhere.Contains(spell) || script.Casts.Any(c => c.Spell == spell) || script.Ambient.Any(a => a.Action.Spell == spell);

    // ---- lines which are missing -------------------------------------------------------------------

    private void AddLine(MissingInScript line)
    {
        if (line.Spell is not { } spell)
        {
            if (script.Lines.Count > 0)
                notes.Add($"The script lacks {line.What}: '{line.Text}'. Add it to the event with the other lines");
            return;
        }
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

    /// <returns>null = the event which casts it is not the only one, has no place for the line, or is replaced</returns>
    private TakenLines? LinesFor(uint spell, string text)
    {
        if (known[new ScriptSubject(ScriptSubjectKind.Spell, spell)].ToList() is not [{ } index] || script.EventsWithoutRoom.Contains(index) || taken.Any(t => t.InsteadOf == index))
            return null;
        foreach (var cast in draft.Casts.Where(c => c.Spell == spell))
            if (draft.Lines.Where(l => l.Place == cast.Place).ToList() is { Count: 1 } said && said[0].Texts.Contains(text) && !said[0].Texts.Any(script.Says))
                return new TakenLines(cast.Place.Index, index, said[0].Texts);
        return null;
    }

    // ---- what the events are about -----------------------------------------------------------------

    private static ILookup<int, ScriptSubject> ByEvent(ScriptedCreature script) => SubjectsOf(script).Where(s => s.Event.HasValue).ToLookup(s => s.Event!.Value, s => s.Subject);

    /// <summary>Event null = in the spell list, or in a script which this one starts.</summary>
    private readonly record struct EventSubject(int? Event, ScriptSubject Subject);

    private static IEnumerable<EventSubject> SubjectsOf(ScriptedCreature script)
    {
        static EventSubject Of(ScriptPlace place, ScriptSubjectKind kind, uint id = 0) => new(place.Part == ScriptPart.Event ? place.Index : null, new ScriptSubject(kind, id));
        foreach (var cast in script.Casts)
            yield return Of(cast.Place, ScriptSubjectKind.Spell, cast.Spell);
        // (a timer in and out of fights is the one of the fights, too)
        foreach (var spell in script.CastsElsewhere.Concat(script.Ambient.Where(a => a is { AlsoInFights: true, Action.Kind: AmbientKind.Spell }).Select(a => a.Action.Spell)))
            yield return new EventSubject(null, new ScriptSubject(ScriptSubjectKind.Spell, spell));
        foreach (var line in script.Lines)
            if (line.When is { } when)
                yield return Of(line.Place, when switch { CombatCast.Aggro => ScriptSubjectKind.AggroLine, CombatCast.Spawn => ScriptSubjectKind.SpawnLine, _ => ScriptSubjectKind.DeathLine });
            // (what it says with a spell belongs to the spell)
            else if (line.RepeatInFights != null && !script.Casts.Any(c => c.Place == line.Place))
                yield return Of(line.Place, ScriptSubjectKind.FightLine);
            else if (line.Hit is { } hit)
                yield return Of(line.Place, ScriptSubjectKind.HitLine, hit);
        foreach (var credit in script.Credits)
            yield return Of(credit.Place, ScriptSubjectKind.Credit, credit.Creature);
        foreach (var end in script.EndsOfHits)
            yield return Of(end.Place, ScriptSubjectKind.HitEnd, end.Hit);
        foreach (var flight in script.Flights)
            yield return Of(flight.Place, ScriptSubjectKind.Flight);
        foreach (var answer in script.EmotesOfHits)
            yield return Of(answer.Place, ScriptSubjectKind.AmbientEmotes, answer.Hit);
        foreach (var ambient in script.Ambient)
            yield return Of(ambient.Place, ambient.Action.Kind switch
            {
                AmbientKind.Spell => ScriptSubjectKind.AmbientSpell, AmbientKind.Emotes => ScriptSubjectKind.AmbientEmotes, _ => ScriptSubjectKind.AmbientLines
            }, ambient.Action.Spell);
        foreach (var (place, started) in script.Started)
            if (started is { IsOfTimer: true, Emotes.Count: > 0, Casts.Count: 0, Lines.Count: 0 })
                yield return Of(place, ScriptSubjectKind.AmbientEmotes);
    }
}
