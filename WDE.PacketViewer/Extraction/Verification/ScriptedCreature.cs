using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Where the script came from.</summary>
public enum ScriptOrigin
{
    /// <summary>There is no script.</summary>
    None,
    Draft,
    /// <summary>The document in the editor, saved or not.</summary>
    OpenDocument,
    Database
}

/// <summary>The part of the script which does something.</summary>
public enum ScriptPart
{
    /// <summary>An event of the script of the creature.</summary>
    Event,
    /// <summary>The spell list of the creature.</summary>
    SpellList
}

/// <summary>Where in the script, the index is from 0.</summary>
public readonly record struct ScriptPlace(ScriptPart Part, int Index);

/// <summary>A spell which the script casts, with the chance in percent. No How = the event tells nothing which a sniff could show,
/// e.g. it is in a phase of the fight. The target is not known when the script chooses it in a way which is not compared.</summary>
public sealed record ScriptedCast(ScriptPlace Place, int Chance, uint Spell, CombatSpell? How, bool TargetIsKnown = true)
{
    /// <summary>The script chooses only players.</summary>
    public bool IsOnPlayers { get; init; }
    /// <summary>The script names the entry of its target.</summary>
    public uint? OnCreature { get; init; }
    /// <summary>How it is cast in a phase of the fight. Nobody knows when that is, but the timer can't be faster in it.</summary>
    public CombatSpell? InPhase { get; init; }
    /// <summary>The hit of a spell makes it cast that, null = something else does.</summary>
    public SpellAnswer? Answers { get; init; }
}

/// <summary>One of the texts is said. No When = at another time than the beginning of a fight or a death.</summary>
public sealed record ScriptedLine(ScriptPlace Place, int Chance, CombatCast? When, IReadOnlyList<string> Texts)
{
    /// <summary>The pauses when it is said again and again in fights, null = it is not, or in a way which is not compared.</summary>
    public TimeRange? RepeatInFights { get; init; }
    /// <summary>It is said when the health is in between, null = its event has nothing to do with the health.</summary>
    public HealthRange? Health { get; init; }
    /// <summary>It is said when the spell hits the creature, null = its event has nothing to do with a hit.</summary>
    public uint? Hit { get; init; }
}

/// <summary>In percent.</summary>
public readonly record struct HealthRange(int Min, int Max)
{
    public override string ToString() => Min > 0 ? $"from {Min} to {Max}% health" : $"below {Max}% health";
}

/// <summary>It runs for help below the health, 0 = the event is not one of the health.</summary>
public sealed record ScriptedFlight(ScriptPlace Place, int HealthPct);

/// <summary>An action repeated outside of fights. Not regular = the timer is in a phase or has a chance: only that it happens is compared.</summary>
public sealed record ScriptedAmbient(ScriptPlace Place, AmbientAction Action, bool IsRegular)
{
    /// <summary>The target is the one of the action. Otherwise only the server can find it.</summary>
    public bool KnowsTarget { get; init; }
    /// <summary>In percent. 0 = something else than a chance can stop it, too.</summary>
    public int Chance { get; init; }
    /// <summary>The timer does not stop in combat.</summary>
    public bool AlsoInFights { get; init; }
    /// <summary>From the event to the action, when the timer starts a list. null = no list, or not known.</summary>
    public int? AtMs { get; init; }

    public static AmbientAction Saying(IReadOnlyList<string> texts, int repeatMin, int repeatMax) => new()
    {
        Kind = AmbientKind.Lines, RepeatMin = repeatMin, RepeatMax = repeatMax,
        Line = new SceneStep { Kind = SceneStepKind.Talk, Entry = 0, Time = 0, Text = texts[0], Others = [.. texts.Skip(1).Select(text => new SpokenLine(text))] }
    };
}

/// <summary>It plays one of the emotes when the spell hits it.</summary>
public readonly record struct ScriptedEmoteAnswer(ScriptPlace Place, uint Hit, IReadOnlyList<uint> Emotes);

/// <summary>An action which is not compared.</summary>
/// <param name="Place">the event</param>
/// <param name="Name">of the action</param>
/// <param name="EndsFightAfterMs">the creature dies, leaves or stops to fight at the latest so long after the beginning of each fight, null = it does not</param>
public readonly record struct ScriptedOther(ScriptPlace Place, string Name, int? EndsFightAfterMs = null);

/// <summary>It despawns when the spell hits it.</summary>
/// <param name="Place">the event</param>
/// <param name="Hit">the spell</param>
/// <param name="AfterMs">from the hit to the despawn</param>
public readonly record struct ScriptedHitEnd(ScriptPlace Place, uint Hit, int AfterMs);

/// <summary>The player gets the credit for a creature, without a spell.</summary>
public readonly record struct ScriptedCredit(ScriptPlace Place, uint Creature);

/// <summary>Nothing in the script lets the event run.</summary>
/// <param name="Index">of the event</param>
/// <param name="Reason">why</param>
public readonly record struct DeadEvent(int Index, DeadEventReason Reason);

/// <summary>Why an event never runs.</summary>
public enum DeadEventReason
{
    /// <summary>It waits for a phase which the script never comes to.</summary>
    Phase,
    /// <summary>It waits for a phase, and nothing in the script sets one.</summary>
    NoPhases,
    /// <summary>It waits for the ranged mode, which the script never turns on.</summary>
    RangedMode,
    /// <summary>It waits for a timed event, which the script never creates.</summary>
    TimedEvent,
    /// <summary>It is only for debug builds of the server.</summary>
    DebugOnly,
    /// <summary>The highest value of its range is less than the lowest one.</summary>
    EmptyRange,
    /// <summary>The server allows it only in the scripts of quests.</summary>
    QuestOnly,
    /// <summary>It only says a text which does not exist.</summary>
    NoText
}

public static class DeadEventReasons
{
    public static string Describe(this DeadEventReason reason) => reason switch
    {
        DeadEventReason.NoPhases => "It never runs: it is only for a phase, and nothing in the script sets one",
        DeadEventReason.RangedMode => "It never runs: it is only for the ranged mode, which the script never turns on",
        DeadEventReason.DebugOnly => "It never runs on a usual server: its flags allow it only in debug builds",
        DeadEventReason.QuestOnly => "It never runs: the server allows this event only in the scripts of quests, a creature has the ones for its quest giver (19 accepted, 20 rewarded)",
        DeadEventReason.EmptyRange => "It never runs: the highest health of its range is less than the lowest one, maybe they are swapped",
        DeadEventReason.NoText => "It does nothing: it only says a group which is not in creature_text",
        DeadEventReason.TimedEvent => "It never runs: it waits for a timed event with an id which the script never creates",
        _ => "It never runs: its phases leave out every one which the script comes to"
    };
}

/// <summary>What the scripts do which an event starts: relays and timed lists. Also what a timer does once.</summary>
public sealed class StartedScript
{
    /// <summary>From the spawn, when only that starts it. null = another event does</summary>
    public TimeRange? AfterSpawn { get; set; }
    /// <summary>A timer outside of fights starts one of them again and again.</summary>
    public bool IsOfTimer { get; set; }
    public HashSet<uint> Casts { get; } = new();
    public HashSet<uint> Emotes { get; } = new();
    public List<string> Lines { get; } = new();
    public bool IsEmpty => Casts.Count == 0 && Emotes.Count == 0 && Lines.Count == 0;
}

/// <summary>What the script of a creature does on its own: in fights, and again and again outside of them.</summary>
public sealed class ScriptedCreature
{
    public ScriptOrigin Origin { get; init; }
    public int Events { get; init; }
    public List<ScriptedCast> Casts { get; } = new();
    public List<ScriptedLine> Lines { get; } = new();
    public List<ScriptedFlight> Flights { get; } = new();
    public List<ScriptedAmbient> Ambient { get; } = new();
    public List<ScriptedEmoteAnswer> EmotesOfHits { get; } = new();
    /// <summary>The scripts which this one starts. When they do it is not compared.</summary>
    public Dictionary<ScriptPlace, StartedScript> Started { get; } = new();
    /// <summary>The auras it has always.</summary>
    public HashSet<uint> Auras { get; } = new();
    public List<ScriptedOther> Others { get; } = new();
    public List<ScriptedCredit> Credits { get; } = new();
    public List<ScriptedHitEnd> EndsOfHits { get; } = new();
    /// <summary>The creatures which the script makes of it.</summary>
    public HashSet<uint> Becomes { get; } = new();
    /// <summary>The spells whose hits its events wait for, by the event.</summary>
    public Dictionary<int, uint> AwaitedHits { get; } = new();
    public Dictionary<int, DeadEventReason> EventsWhichNeverRun { get; } = new();
    /// <summary>The events which run only under conditions or in some difficulties: two of them can do the same.</summary>
    public HashSet<int> LimitedEvents { get; } = new();
    /// <summary>The ones of them with conditions.</summary>
    public HashSet<int> ConditionalEvents { get; } = new();
    /// <summary>The events which run only when something summons the creature, and not at every spawn.</summary>
    public HashSet<int> SummonEvents { get; } = new();
    /// <summary>The events which run only in these difficulties of dungeons. The others run everywhere.</summary>
    public Dictionary<int, DungeonModes> EventModes { get; } = new();
    /// <summary>What it casts only in other difficulties than the one of this part.</summary>
    public HashSet<uint> CastsInOtherModes { get; } = new();
    /// <summary>The events which do something that is not compared. They must not be replaced as a whole.</summary>
    public HashSet<int> EventsWithMore { get; } = new();
    /// <summary>The events which can't do one more thing at the same moment.</summary>
    public HashSet<int> EventsWithoutRoom { get; } = new();
    /// <summary>Neither events nor a spell list.</summary>
    public bool IsEmpty => Events == 0 && Casts.Count == 0;
    /// <summary>The script, or one which it starts, says the line of a sniff at some time.</summary>
    public bool Says(string sniffed) => Lines.SelectMany(l => l.Texts).Concat(Started.Values.SelectMany(s => s.Lines)).Any(text => SceneText.IsSameLine(text, sniffed));
    /// <summary>All events with the spell cast it on the creature itself, when it is hurt.</summary>
    public bool HealsOnlyItself(uint spell) => !CastsElsewhere.Contains(spell) && Casts.Where(c => c.Spell == spell).ToList() is { Count: > 0 } casts &&
                                               casts.All(c => c.How is { Cast: CombatCast.LowHealth, Target: CombatTarget.Self });
    /// <summary>Lines which scripts say that no event of the creature starts, e.g. the one of its death.</summary>
    public Dictionary<string, SniffScriptUse> LinesOfOthers { get; } = new();
    /// <summary>What such scripts make it cast.</summary>
    public Dictionary<uint, SniffScriptUse> CastsOfOthers { get; } = new();

    /// <summary>Whenever one of the events runs, the other one runs too, as far as conditions and difficulties go.</summary>
    public bool AlwaysRunTogether(ScriptPlace a, ScriptPlace b) =>
        a.Part == b.Part && (a.Part != ScriptPart.Event || !ConditionalEvents.Contains(a.Index) && !ConditionalEvents.Contains(b.Index) && ModesOf(a) == ModesOf(b));

    private DungeonModes? ModesOf(ScriptPlace place) => EventModes.TryGetValue(place.Index, out var modes) ? modes : null;

    /// <summary>Another event with the same cast makes a second one.</summary>
    /// <summary>A script can cast the spell of one difficulty itself: it is the same as the normal one, which was seen.</summary>
    /// <param name="normal">by the ones of the other difficulties</param>
    /// <param name="seen">what the creature cast</param>
    internal void UseNormalSpells(IReadOnlyDictionary<uint, uint> normal, IReadOnlyDictionary<uint, CombatObservation> seen)
    {
        for (int i = 0; i < Casts.Count; ++i)
            if (!seen.ContainsKey(Casts[i].Spell) && normal.TryGetValue(Casts[i].Spell, out var spell) && seen.ContainsKey(spell))
                Casts[i] = Casts[i] with { Spell = spell };
    }

    public bool IsAlwaysCast(ScriptedCast cast) => cast.Place.Part != ScriptPart.Event || !LimitedEvents.Contains(cast.Place.Index);
    /// <summary>The event can run in one of the difficulties, null = nobody knows in which one.</summary>
    public bool RunsIn(ScriptPlace place, DungeonModes? modes) =>
        modes is not { } known || place.Part != ScriptPart.Event || !EventModes.TryGetValue(place.Index, out var own) || own.Overlaps(known);

    /// <summary>The script without the events of the other difficulties. The places stay the same.</summary>
    public ScriptedCreature In(DungeonModes? modes)
    {
        if (EventModes.Keys.All(index => RunsIn(new ScriptPlace(ScriptPart.Event, index), modes)))
            return this;
        var part = new ScriptedCreature { Origin = Origin, Events = Events };
        part.Casts.AddRange(Casts.Where(c => RunsIn(c.Place, modes)));
        part.CastsInOtherModes.UnionWith(Casts.Where(c => !RunsIn(c.Place, modes)).Select(c => c.Spell));
        part.CastsInOtherModes.ExceptWith(part.Casts.Select(c => c.Spell));
        part.Lines.AddRange(Lines.Where(l => RunsIn(l.Place, modes)));
        part.Flights.AddRange(Flights.Where(f => RunsIn(f.Place, modes)));
        part.Ambient.AddRange(Ambient.Where(a => RunsIn(a.Place, modes)));
        part.EmotesOfHits.AddRange(EmotesOfHits.Where(e => RunsIn(e.Place, modes)));
        part.Others.AddRange(Others.Where(o => RunsIn(o.Place, modes)));
        part.Credits.AddRange(Credits.Where(c => RunsIn(c.Place, modes)));
        part.EndsOfHits.AddRange(EndsOfHits.Where(e => RunsIn(e.Place, modes)));
        foreach (var (index, hit) in AwaitedHits)
            part.AwaitedHits[index] = hit;
        foreach (var (place, started) in Started.Where(s => RunsIn(s.Key, modes)))
            part.Started[place] = started;
        foreach (var (index, reason) in EventsWhichNeverRun)
            part.EventsWhichNeverRun[index] = reason;
        foreach (var (index, own) in EventModes)
            part.EventModes[index] = own;
        part.Auras.UnionWith(Auras);
        part.Becomes.UnionWith(Becomes);
        part.LimitedEvents.UnionWith(LimitedEvents);
        part.ConditionalEvents.UnionWith(ConditionalEvents);
        part.SummonEvents.UnionWith(SummonEvents);
        foreach (var (text, other) in LinesOfOthers)
            part.LinesOfOthers[text] = other;
        foreach (var (spell, other) in CastsOfOthers)
            part.CastsOfOthers[spell] = other;
        part.EventsWithMore.UnionWith(EventsWithMore);
        part.EventsWithoutRoom.UnionWith(EventsWithoutRoom);
        part.Notes.AddRange(Notes);
        return part;
    }

    public IEnumerable<uint> AllCasts => Casts.Select(c => c.Spell).Concat(Ambient.Where(a => a.Action.Kind == AmbientKind.Spell).Select(a => a.Action.Spell)).Concat(CastsElsewhere).Distinct();
    /// <summary>What is cast by the scripts which this one starts, and the auras.</summary>
    public IEnumerable<uint> CastsElsewhere => Started.Values.SelectMany(s => s.Casts).Concat(Auras);
    public IEnumerable<uint> EmotesElsewhere => Started.Values.SelectMany(s => s.Emotes);
    /// <summary>Remembers the time of what the event does only once.</summary>
    internal void AddStart(ScriptPlace place, ScriptedStart? start)
    {
        if (start is { Kind: ScriptedStartKind.Timer, Repeats: false, After: var after } && Started.TryGetValue(place, out var started))
            started.AfterSpawn = after;
    }

    public StartedScript StartedBy(ScriptPlace place) => Started.TryGetValue(place, out var started) ? started : Started[place] = new StartedScript();
    /// <summary>An action kills it, at any time.</summary>
    public bool Dies { get; set; }
    /// <summary>What the reader could not follow.</summary>
    public List<string> Notes { get; } = new();
}
