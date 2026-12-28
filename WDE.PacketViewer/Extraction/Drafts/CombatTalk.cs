using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>When a creature says something again and again in its fights, in milliseconds.</summary>
/// <param name="First">from the beginning of each fight</param>
/// <param name="Pauses">between the lines</param>
public sealed record LineTimer(IReadOnlyList<int> First, IReadOnlyList<int> Pauses);

/// <summary>What a creature says when it spawns (Spawn), when a fight begins (Aggro), or when it dies (Death). LowHealth = it runs for help, Timed = again and again.
/// The line has the other texts it says instead, no text = none.</summary>
public sealed record CombatLine(CombatCast When, int Chance, int HealthPct, SceneStep Line)
{
    /// <summary>Only when it is timed.</summary>
    public LineTimer? Timer { get; init; }
    /// <summary>How many times it could say the line, 0 = not counted.</summary>
    public int Occasions { get; init; }
    /// <summary>How many times it said one of the lines then.</summary>
    public int Times { get; init; }
    /// <summary>Lines of creatures which were killed at once: they can be of the aggro or of the death.</summary>
    public int UnclearTimes { get; init; }

    /// <summary>The chance of a script fits what was seen.</summary>
    /// <param name="chance">in percent</param>
    /// <param name="tolerance">in percent</param>
    public bool CanHaveChance(int chance, int tolerance) => Occasions == 0 || UnclearTimes == 0 ? Math.Abs(chance - Chance) <= tolerance
        : chance >= PercentOf(Times - UnclearTimes) - tolerance && chance <= PercentOf(Times + UnclearTimes) + tolerance;

    private float PercentOf(int times) => Math.Clamp(times, 0, Occasions) * 100f / Occasions;

    /// <summary>The moment of a line.</summary>
    public static string NameOf(CombatCast when) => when switch
    {
        CombatCast.Aggro => "at the beginning of a fight", CombatCast.Death => "when it dies", CombatCast.Spawn => "when it spawns", CombatCast.Timed => "again and again in fights", _ => ""
    };
}

/// <param name="When">the moment</param>
/// <param name="Text">the line which was said then</param>
public readonly record struct SaidLine(CombatCast When, string Text);

/// <summary>Finds the lines of the fights in the events of sniffs.</summary>
public sealed class CombatTalk
{
    /// <summary>The line can come before the packet with the combat flag.</summary>
    private const int BeforeAggroMs = 1000, AfterAggroMs = 1500;
    /// <summary>Nearly all lines of the aggro come in this time.</summary>
    private const int AtAggroMs = 700;
    /// <summary>A line which comes so soon after the choice of a gossip option answers to it.</summary>
    private const int AnswerMs = 2000;
    /// <summary>A click rarely starts a fight, and some need longer to get up before they speak.</summary>
    private const int ClickAnswerMs = 5000;
    private const int BeforeDeathMs = 300, AfterDeathMs = 500;
    /// <summary>Two lines of one moment.</summary>
    private const int TogetherMs = 50;
    private const int BeforeSpawnMs = 300, AfterSpawnMs = 1500;
    /// <summary>When nearly each spawn is followed by a line, it can come so late.</summary>
    private const int LongAfterSpawnMs = 3500;
    private const int MinLate = 2, MinOfSpawn = 2;
    /// <summary>In percent of the spawns.</summary>
    private const int NearlyEach = 75;
    /// <summary>With less fights the chance can't be told.</summary>
    private const int FightsToTellChance = 3;
    private const int DefaultFleeHealth = 15;
    public const string FleeText = "%s attempts to run away in fear!";

    private sealed class OfEntry
    {
        public int Fights, Deaths, Spawns, Fled, KilledAtOnce;
        public float FleeHealth;
        public Dictionary<CombatCast, SeenLines> Lines { get; } = new() { [CombatCast.Aggro] = new(), [CombatCast.Death] = new(), [CombatCast.Spawn] = new() };
        /// <summary>What was said right after a spawn, also when a fight began then.</summary>
        public HashSet<string> SaidAfterSpawn { get; } = new();
        /// <summary>The first line after a spawn which came later than the ones at once, and how much later than the spawn.</summary>
        public List<LateLine> Late { get; } = new();
        /// <summary>How long after the spawns such lines came, null = there are none.</summary>
        public TimeRange? LateAfter;
        /// <summary>Lines at the beginning of a fight which began right after the spawn. The other spawns and fights can tell of which one they are.</summary>
        public List<SniffEvent> AfterBoth { get; } = new();
        /// <summary>The lines at other times.</summary>
        public Dictionary<string, int> Elsewhere { get; } = new();
        /// <summary>What it says when a player chooses a gossip option, clicks it or uses an item on it.</summary>
        public HashSet<string> Answers { get; } = new();
        /// <summary>Lines at the beginning of a fight which began with an item of a player: the item, or the fight, makes it speak.</summary>
        public List<SniffEvent> AfterItem { get; } = new();
        /// <summary>The fights which began with an item, and the lines after one without a fight.</summary>
        public int FightsWithItem, LinesOfItem;
        /// <summary>Killed at once: the line can be the one of the aggro or of the death. The other fights can tell which one it is.</summary>
        public List<SniffEvent> Unclear { get; } = new();
        /// <summary>The first and the second one of them which came in the same moment: who is killed at once says what it says to its enemy, and then its last words.</summary>
        public Dictionary<SniffEvent, CombatCast> OfPairs { get; } = new(ReferenceEqualityComparer.Instance);
        public HashSet<string> SaidWhenKilledAtOnce { get; } = new();
        /// <summary>Lines of creatures which appeared in a fight: the spawn and the aggro are the same moment.</summary>
        public HashSet<string> SaidInFightFromSpawn { get; } = new();
    }

    /// <param name="Time">of the spawn</param>
    /// <param name="Line">which came with it, null = none</param>
    /// <param name="IsFighting">from the first moment</param>
    private readonly record struct Appearance(long Time, string? Line, bool IsFighting);

    private readonly record struct FinishedFight(Fight Fight, long EndMs);

    private readonly record struct LateLine(SniffEvent Line, int AfterMs);

    private readonly Dictionary<uint, OfEntry> entries = new();
    private sealed class Fight
    {
        public long Start;
        public long? Death;
        public bool Spoke;
        public bool IsWithItem;
        /// <summary>It was killed at once, and nothing tells if this line is of the aggro or of the death.</summary>
        public SniffEvent? Unclear;
    }

    /// <summary>The last one of each creature.</summary>
    private readonly Dictionary<string, Fight> fights = new();
    /// <summary>The fights which ended without a death, until then: the client can be told about the end of the fight before the death of the same moment.</summary>
    private readonly Dictionary<string, FinishedFight> finished = new();
    /// <summary>When the creatures spawned which did not speak yet.</summary>
    private readonly Dictionary<string, long> spawned = new();
    /// <summary>The last spawn of each creature.</summary>
    private readonly Dictionary<string, Appearance> appearances = new();
    /// <summary>The last line of a creature, when nothing tells yet what it is for.</summary>
    private readonly Dictionary<string, SniffEvent> pending = new();
    /// <summary>When the creature of a pending line spawned, when that was not long before.</summary>
    private readonly Dictionary<string, long> pendingSince = new();
    /// <summary>When the creatures saw their enemy, of the fights without a combat flag.</summary>
    private readonly Dictionary<string, long> reactions = new();
    /// <summary>When these fights were over.</summary>
    private readonly Dictionary<string, long> reactionEnds = new();
    /// <summary>Until then a line answers to the player who chose an option of the gossip, or clicked the creature.</summary>
    private readonly Dictionary<string, long> answersUntil = new();

    /// <summary>The spells of the items which a player used.</summary>
    private readonly HashSet<uint> itemSpells = new();
    /// <summary>When a player used an item on them.</summary>
    private readonly Dictionary<string, long> itemHits = new();

    /// <summary>What players do with their items; not only the events of creatures are needed for that.</summary>
    public void AddItem(SniffEvent e)
    {
        if (e.Spell is not { } spell)
            return;
        if (e.Type == SniffEventType.PlayerUseItem)
            itemSpells.Add(spell);
        else if (e is { Type: SniffEventType.SpellCast, IsOfCreature: false, Target: { } target } && itemSpells.Contains(spell))
            itemHits[target] = e.TimeMs;
    }

    private bool IsHitByItem(string guid, long time) => itemHits.TryGetValue(guid, out var hit) && time - hit <= AnswerMs;

    /// <summary>The player made it speak.</summary>
    public bool IsAnswer(SniffEvent line) => answersUntil.TryGetValue(line.Guid!, out var end) && line.TimeMs <= end;

    public void Add(SniffEvent e)
    {
        if (e.Guid is not { } guid || e.Entry is not { } entry
            || e.Type is not (SniffEventType.Spawn or SniffEventType.Chat or SniffEventType.CombatEnter or SniffEventType.CombatExit or SniffEventType.Death
            or SniffEventType.AiReaction or SniffEventType.GossipSelect or SniffEventType.PlayerSpellClick))
            return;
        if (!entries.TryGetValue(entry, out var data))
            data = entries[entry] = new OfEntry();
        switch (e.Type)
        {
            case SniffEventType.Spawn:
                AddSpawn(data, guid, e.TimeMs);
                break;
            case SniffEventType.GossipSelect or SniffEventType.PlayerSpellClick:
                answersUntil[guid] = e.TimeMs + (e.Type == SniffEventType.PlayerSpellClick ? ClickAnswerMs : AnswerMs);
                break;
            case SniffEventType.AiReaction:
                reactions[guid] = e.TimeMs;
                reactionEnds.Remove(guid);
                break;
            // (it appears in the fight already: what it says then is of the spawn)
            case SniffEventType.CombatEnter when appearances.TryGetValue(guid, out var appeared) && appeared.Time == e.TimeMs:
                appearances[guid] = appeared with { IsFighting = true };
                reactions[guid] = e.TimeMs;
                reactionEnds.Remove(guid);
                if (appeared.Line != null)
                    data.SaidInFightFromSpawn.Add(appeared.Line);
                break;
            case SniffEventType.CombatEnter:
                AddFight(data, guid, e.TimeMs);
                break;
            case SniffEventType.CombatExit:
                reactionEnds[guid] = e.TimeMs;
                if (fights.TryGetValue(guid, out var over) && over.Death == null)
                {
                    fights.Remove(guid);
                    finished[guid] = new FinishedFight(over, e.TimeMs);
                }
                break;
            case SniffEventType.Death:
                AddDeath(data, guid, e.TimeMs);
                break;
            case SniffEventType.Chat when e.Text == FleeText:
                data.Fled++;
                data.FleeHealth = Math.Max(data.FleeHealth, e.HealthPct ?? 0);
                break;
            // the fight can begin after it, but the gossip makes it speak
            case SniffEventType.Chat when !string.IsNullOrEmpty(e.Text) && IsAnswer(e):
                data.Answers.Add(e.Text);
                Forget(guid);
                CountElsewhere(data, e.Text);
                break;
            case SniffEventType.Chat when !string.IsNullOrEmpty(e.Text):
                AddLine(data, guid, e);
                break;
        }
    }

    private void AddSpawn(OfEntry data, string guid, long timeMs)
    {
        data.Spawns++;
        reactions.Remove(guid);
        var early = Take(guid, timeMs - BeforeSpawnMs);
        appearances[guid] = new Appearance(timeMs, early?.Text, false);
        if (early != null)
        {
            data.SaidAfterSpawn.Add(early.Text!);
            data.Lines[CombatCast.Spawn].Add(early);
        }
        else
            spawned[guid] = timeMs;
    }

    private void AddFight(OfEntry data, string guid, long timeMs)
    {
        data.Fights++;
        fights[guid] = new Fight { Start = timeMs, IsWithItem = IsHitByItem(guid, timeMs) };
        if (fights[guid].IsWithItem)
            data.FightsWithItem++;
        if (Take(guid, timeMs - BeforeAggroMs) is { } before)
            AddLine(data, fights[guid], before);
    }

    private void AddDeath(OfEntry data, string guid, long timeMs)
    {
        data.Deaths++;
        if (finished.Remove(guid, out var last) && timeMs - last.EndMs <= TogetherMs)
            fights.TryAdd(guid, last.Fight);
        // killed by one hit: the combat flag never came
        if (!fights.TryGetValue(guid, out var fight) || fight.Death != null)
        {
            data.Fights++;
            var isOver = reactionEnds.TryGetValue(guid, out var end) && timeMs - end > TogetherMs;
            fight = fights[guid] = new Fight { Start = isOver ? timeMs : reactions.GetValueOrDefault(guid, timeMs) };
        }
        fight.Death = timeMs;
        if (Take(guid, timeMs - BeforeDeathMs) is { } line)
            AddLine(data, fight, line);
    }

    private void AddLine(OfEntry data, string guid, SniffEvent e)
    {
        // (a fight can begin with the spawn)
        var isAfterSpawn = spawned.TryGetValue(guid, out var since) && e.TimeMs - since <= AfterSpawnMs;
        if (isAfterSpawn)
            data.SaidAfterSpawn.Add(e.Text!);
        if (isAfterSpawn && fights.TryGetValue(guid, out var begun) && begun is { Spoke: false, Death: null, IsWithItem: false } && begun.Start > since && e.TimeMs - begun.Start <= AfterAggroMs)
        {
            begun.Spoke = true;
            data.AfterBoth.Add(e);
        }
        else if (fights.TryGetValue(guid, out var current) && (e.TimeMs - current.Start <= AfterAggroMs || e.TimeMs - current.Death <= AfterDeathMs))
            AddLine(data, current, e);
        else if (spawned.Remove(guid, out var spawnTime) && e.TimeMs - spawnTime <= AfterSpawnMs)
        {
            data.Lines[CombatCast.Spawn].Add(e);
            if (appearances[guid].IsFighting)
                data.SaidInFightFromSpawn.Add(e.Text!);
        }
        else
        {
            if (IsHitByItem(guid, e.TimeMs))
                data.LinesOfItem++;
            Forget(guid);
            pending[guid] = e;
            if (e.TimeMs - since is > AfterSpawnMs and <= LongAfterSpawnMs && since > 0)
                pendingSince[guid] = since;
        }
    }

    public void EndOfSniff()
    {
        foreach (var guid in pending.Keys.ToList())
            Forget(guid);
        fights.Clear();
        finished.Clear();
        spawned.Clear();
        appearances.Clear();
        reactions.Clear();
        reactionEnds.Clear();
        answersUntil.Clear();
        itemHits.Clear();
    }

    private static void AddLine(OfEntry data, Fight fight, SniffEvent e)
    {
        // (who sees its enemy speaks at once: later than that, and after its death, it is a line of the death)
        var isSoon = e.TimeMs - fight.Start <= (e.TimeMs >= fight.Death ? AtAggroMs : AfterAggroMs);
        var atStart = !fight.Spoke && isSoon;
        // a second line at the beginning
        if (!atStart && fight.Death == null)
            return;
        fight.Spoke = true;
        // some say two lines at once when they see their enemy, but a later one tells that the first one was of the aggro
        var isWithFirst = fight.Unclear is { } together && e.TimeMs - together.TimeMs <= TogetherMs;
        if (!isWithFirst && fight.Unclear is { } first && data.Unclear.Remove(first))
            data.Lines[CombatCast.Aggro].Add(first);
        if (isWithFirst)
        {
            data.Unclear.Add(e);
            data.OfPairs[fight.Unclear!] = CombatCast.Aggro;
            data.OfPairs[e] = CombatCast.Death;
        }
        else if (atStart && fight.Death - fight.Start <= AfterAggroMs)
            data.Unclear.Add(fight.Unclear = e);
        else if (atStart && fight.IsWithItem)
            data.AfterItem.Add(e);
        else
            data.Lines[atStart ? CombatCast.Aggro : CombatCast.Death].Add(e);
    }

    /// <summary>The first lines are of the spawn when nearly all spawns have one, no matter that a pause is before them.</summary>
    private static void ResolveLate(OfEntry data)
    {
        if (data.Late.Count == 0)
            return;
        var lines = data.Lines[CombatCast.Spawn];
        var isOfSpawn = data.Late.Count >= MinLate && Amounts.IsAtLeast(data.Late.Count + lines.Times, data.Spawns, NearlyEach);
        // (each spawn with another line: they are parts of an event)
        var texts = data.Late.Select(l => l.Line.Text!).Concat(lines.Keys).Distinct().Count();
        isOfSpawn &= texts == 1 || texts < data.Late.Count + lines.Times;
        foreach (var (line, _) in data.Late)
            if (isOfSpawn)
                lines.Add(line);
            else
                CountElsewhere(data, line.Text!);
        if (isOfSpawn)
        {
            data.SaidAfterSpawn.UnionWith(data.Late.Select(l => l.Line.Text!));
            data.LateAfter = TimeRange.Of(data.Late.Select(l => l.AfterMs).ToList());
        }
        data.Late.Clear();
    }

    /// <summary>They are of the spawn when it speaks after other spawns, but not at the beginning of other fights.</summary>
    private static void ResolveBoth(OfEntry data)
    {
        var (onSpawn, onAggro) = (data.Lines[CombatCast.Spawn], data.Lines[CombatCast.Aggro]);
        var lines = onSpawn.Count > 0 && onAggro.Count == 0 ? onSpawn : onAggro;
        foreach (var line in data.AfterBoth)
            lines.Add(line);
        data.AfterBoth.Clear();
    }

    /// <summary>The item makes it speak when it does so without a fight, too, or when it says nothing at the beginning of the other fights.</summary>
    private static void ResolveItems(OfEntry data)
    {
        var onAggro = data.Lines[CombatCast.Aggro];
        var isOfItem = onAggro.Count == 0 && (data.LinesOfItem > 0 || data.Fights > data.FightsWithItem);
        foreach (var line in data.AfterItem)
            if (isOfItem)
            {
                data.Answers.Add(line.Text!);
                CountElsewhere(data, line.Text!);
            }
            else
                onAggro.Add(line);
        data.AfterItem.Clear();
    }

    private bool isResolved;

    /// <summary>The longer fights tell when the lines of the creatures which were killed at once are said.</summary>
    private void Resolve()
    {
        if (isResolved)
            return;
        isResolved = true;
        foreach (var data in entries.Values)
        {
            ResolveBoth(data);
            ResolveLate(data);
            ResolveItems(data);
        }
        // (before the unclear ones are counted)
        var onAggro = entries.Values.SelectMany(e => e.Lines[CombatCast.Aggro].Keys).ToHashSet();
        var onDeath = entries.Values.SelectMany(e => e.Lines[CombatCast.Death].Keys).ToHashSet();
        foreach (var data in entries.Values)
            ResolveUnclear(data, onAggro, onDeath);
    }

    /// <summary>It tells what happens to it, and has no health any more, e.g. '%s explodes'.</summary>
    private static bool IsToldOfDead(SniffEvent line) => line.HealthPct == 0 && line.Text!.StartsWith(NameOfSpeaker, StringComparison.Ordinal);

    private const string NameOfSpeaker = "%s";

    /// <summary>What its own fights don't tell can be known from other creatures with the same line, or from its other lines.
    /// What nothing tells is a line of the aggro: 4 to 7 times as many scripts of the databases have one as a line of the death, and both come as fast.</summary>
    private static void ResolveUnclear(OfEntry data, HashSet<string> onAggro, HashSet<string> onDeath)
    {
        var usual = MomentOf(data.Lines[CombatCast.Aggro].Count > 0, data.Lines[CombatCast.Death].Count > 0);
        var known = data.Unclear.ConvertAll(line => IsToldOfDead(line) ? CombatCast.Death : data.Lines[CombatCast.Aggro].ContainsKey(line.Text!) ? CombatCast.Aggro
            : data.Lines[CombatCast.Death].ContainsKey(line.Text!) ? CombatCast.Death : MomentOf(onAggro.Contains(line.Text!), onDeath.Contains(line.Text!))
              ?? (data.OfPairs.TryGetValue(line, out var ofPair) ? ofPair : null));
        usual ??= MomentOf(known.Contains(CombatCast.Aggro), known.Contains(CombatCast.Death));
        foreach (var (line, moment) in data.Unclear.Zip(known))
        {
            var when = moment ?? usual;
            if (when == null)
            {
                data.KilledAtOnce++;
                data.SaidWhenKilledAtOnce.Add(line.Text!);
            }
            data.Lines[when ?? CombatCast.Aggro].Add(line);
        }
        data.Unclear.Clear();
    }

    /// <returns>null = both or none, that tells nothing</returns>
    private static CombatCast? MomentOf(bool isOfAggro, bool isOfDeath) => isOfAggro == isOfDeath ? null : isOfAggro ? CombatCast.Aggro : CombatCast.Death;

    private SniffEvent? Take(string guid, long since) => pending.TryGetValue(guid, out var line) && line.TimeMs >= since && pending.Remove(guid) ? line : null;

    private void Forget(string guid)
    {
        var isLate = pendingSince.Remove(guid, out var since);
        if (!pending.Remove(guid, out var line))
            return;
        var data = entries[line.Entry!.Value];
        if (isLate)
            data.Late.Add(new LateLine(line, (int)(line.TimeMs - since)));
        else
            CountElsewhere(data, line.Text!);
    }

    private static void CountElsewhere(OfEntry data, string text) => data.Elsewhere[text] = data.Elsewhere.GetValueOrDefault(text) + 1;

    /// <summary>What was said at these moments, no matter if it was said at others, too.</summary>
    public IReadOnlyList<SaidLine> SaidAt(uint entry)
    {
        if (!entries.TryGetValue(entry, out var data))
            return [];
        Resolve();
        return [.. data.Lines.SelectMany(l => l.Value.Keys.Select(text => new SaidLine(l.Key, text))), .. data.SaidAfterSpawn.Select(text => new SaidLine(CombatCast.Spawn, text)),
            .. data.SaidInFightFromSpawn.Select(text => new SaidLine(CombatCast.Aggro, text)),
            .. data.SaidWhenKilledAtOnce.SelectMany(text => new SaidLine[] { new(CombatCast.Aggro, text), new(CombatCast.Death, text) })];
    }

    /// <summary>Its fights begin right after the spawn: with an event for both it says the line twice.</summary>
    private static bool IsRatherOfSpawn(OfEntry data, string text) => data.Lines[CombatCast.Spawn] is var onSpawn && onSpawn.ContainsKey(text) &&
        onSpawn.Times >= MinOfSpawn && onSpawn.Times > data.Lines[CombatCast.Aggro].Times;

    public int SpawnsOf(uint entry) => entries.TryGetValue(entry, out var data) ? data.Spawns : 0;

    public List<CombatLine> LinesOf(uint entry, List<string> notes, IReadOnlySet<string>? ofSpells = null)
    {
        var result = new List<CombatLine>();
        if (!entries.TryGetValue(entry, out var data))
            return result;
        Resolve();
        foreach (var (when, times, what) in new[] { (CombatCast.Aggro, data.Fights, "beginnings of fights"), (CombatCast.Death, data.Deaths, "deaths"), (CombatCast.Spawn, data.Spawns, "spawns") })
        {
            // what it says at any time is there by accident
            var said = data.Lines[when].Where(l => l.Value.Count > data.Elsewhere.GetValueOrDefault(l.Key) && !(when == CombatCast.Aggro && (ofSpells?.Contains(l.Key) == true || IsRatherOfSpawn(data, l.Key)))).OrderByDescending(l => l.Value.Count).ToList();
            if (said.Count == 0)
                continue;
            // every time something else, and mostly nothing: events make single ones say something, not the spawn
            if (when == CombatCast.Spawn && said.Count > 1 && said.All(l => l.Value.Count == 1) && said.Count * 2 <= times)
            {
                notes.Add($"{said.Count} of {times} spawns say something, each another line: rather parts of an event, they are not drafted: {string.Join(", ", said.Select(l => $"'{l.Key}'"))}");
                continue;
            }
            var count = Math.Min(said.Sum(l => l.Value.Count), times);
            var chance = times >= FightsToTellChance ? Amounts.RoundPercent(count * 100f / times) : 100;
            result.Add(new CombatLine(when, chance, 0, SceneStep.Saying(entry, said.Select(l => l.Value.First)))
            {
                Occasions = times, Times = count, UnclearTimes = when == CombatCast.Spawn ? 0 : data.KilledAtOnce
            });
            if (when == CombatCast.Spawn && data.LateAfter is { } late)
                notes.Add($"The line comes up to {late.Max.Seconds()} after the spawn: the draft says it at once. " +
                    "When more follows, draft the scene of the spawn (sniff_scene_draft), it has the pauses");
            notes.Add($"Speaks at {count} of {times} {what}{(times < FightsToTellChance ? ", too few to tell the chance" : "")}: {string.Join(", ", said.Select(l => $"'{l.Key}'"))}");
        }
        if (data.Answers.Count > 0)
            notes.Add("Left out, said right after the player chose an option of the gossip, clicked it or used an item on it: " +
                $"{string.Join(", ", data.Answers.Select(text => $"'{text}'"))}. An event of the gossip option, of the click or of the spell says it");
        if (data.KilledAtOnce > 0)
            notes.Add($"It was killed at once {data.KilledAtOnce} times, so these lines can also be the ones of its death, more creatures speak at the beginning of the fight: " +
                $"{string.Join(", ", data.SaidWhenKilledAtOnce.Select(text => $"'{text}'"))}");
        if (data.Fled > 0)
        {
            // the health it had was just below the limit
            var health = data.FleeHealth > 0 ? Math.Max(DefaultFleeHealth, Amounts.RoundPercentUp(data.FleeHealth)) : DefaultFleeHealth;
            result.Add(new CombatLine(CombatCast.LowHealth, 100, health, new SceneStep { Kind = SceneStepKind.Talk, Entry = entry, Time = 0, TargetsSelf = true }));
            notes.Add($"Ran for help {data.Fled} times");
        }
        return result;
    }
}
