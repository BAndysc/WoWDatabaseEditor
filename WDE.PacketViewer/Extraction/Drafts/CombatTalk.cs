using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Finds the lines of the fights in the events of sniffs.</summary>
public sealed class CombatTalk
{
    /// <summary>The line can come before the packet with the combat flag.</summary>
    private const int BeforeAggroMs = 1000, AfterAggroMs = 1500;
    /// <summary>It sees its enemy, but has to come close before the packet with the combat flag.</summary>
    private const int RunsToEnemyMs = 3000;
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
    /// <summary>From its line to its despawn.</summary>
    private const int LeavesMs = 3000;
    public const string FleeText = "%s attempts to run away in fear!";

    /// <param name="Time">of the spawn</param>
    /// <param name="Line">which came with it, null = none</param>
    /// <param name="IsFighting">from the first moment</param>
    private readonly record struct Appearance(long Time, string? Line, bool IsFighting);

    /// <summary>The usual range of a line on the servers.</summary>
    private const float HeardYards = 40;

    private readonly record struct FinishedFight(Fight Fight, long EndMs);

    private readonly Dictionary<uint, SpokenLines> entries = new();
    internal sealed class Fight
    {
        public long Start;
        public long? Death;
        public bool Spoke, SpokeAtDeath;
        /// <summary>The player was too far away to hear what it says then.</summary>
        public bool IsFarAtStart, IsFarAtDeath;
        public bool IsWithItem;
        /// <summary>The one of the aggro.</summary>
        public SniffEvent? First;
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

    /// <summary>When the last ones died.</summary>
    private readonly Dictionary<string, long> deaths = new();
    /// <summary>The packet of the death can come before the line.</summary>
    private const int AfterKillMs = 1000;

    /// <summary>It speaks to somebody who died just now: a line of the kill.</summary>
    private bool IsOfKill(SniffEvent line) => line.Target is { } target && target != line.Guid && deaths.TryGetValue(target, out var died) && line.TimeMs - died <= AfterKillMs;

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
            or SniffEventType.Despawn or SniffEventType.AiReaction or SniffEventType.GossipSelect or SniffEventType.PlayerSpellClick))
            return;
        if (!entries.TryGetValue(entry, out var data))
            data = entries[entry] = new SpokenLines();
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
                data.SpawnsInFight++;
                if (appeared.Line != null)
                    data.SaidInFightFromSpawn.Add(appeared.Line);
                break;
            case SniffEventType.CombatEnter:
                AddFight(data, guid, e.TimeMs, e.YardsToPlayer > HeardYards);
                break;
            case SniffEventType.CombatExit:
                reactionEnds[guid] = e.TimeMs;
                if (fights.TryGetValue(guid, out var over) && over.Death == null)
                {
                    fights.Remove(guid);
                    finished[guid] = new FinishedFight(over, e.TimeMs);
                }
                break;
            // (something makes it leave, and speak before that)
            case SniffEventType.Despawn when fights.TryGetValue(guid, out var left) && left is { Death: null, First: { } first } && e.TimeMs - first.TimeMs <= LeavesMs:
                data.Lines[CombatCast.Aggro].Remove(first);
                data.CountElsewhere(first.Text!);
                left.First = null;
                break;
            case SniffEventType.Death:
                deaths[guid] = e.TimeMs;
                AddDeath(data, guid, e.TimeMs, e.YardsToPlayer > HeardYards);
                break;
            case SniffEventType.Chat when e.Text == FleeText:
                data.Fled++;
                data.FleeHealth = Math.Max(data.FleeHealth, e.HealthPct ?? 0);
                break;
            // the fight can begin after it, but the gossip makes it speak
            case SniffEventType.Chat when !string.IsNullOrEmpty(e.Text) && IsAnswer(e):
                data.Answers.Add(e.Text);
                Forget(guid);
                data.CountElsewhere(e.Text);
                break;
            case SniffEventType.Chat when !string.IsNullOrEmpty(e.Text) && IsOfKill(e):
                data.CountElsewhere(e.Text);
                break;
            case SniffEventType.Chat when !string.IsNullOrEmpty(e.Text):
                AddLine(data, guid, e);
                break;
        }
    }

    private void AddSpawn(SpokenLines data, string guid, long timeMs)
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

    private void AddFight(SpokenLines data, string guid, long timeMs, bool isFar)
    {
        data.Fights++;
        fights[guid] = new Fight { Start = timeMs, IsWithItem = IsHitByItem(guid, timeMs), IsFarAtStart = isFar };
        if (isFar)
            data.FarFights.Add(fights[guid]);
        if (fights[guid].IsWithItem)
            data.FightsWithItem++;
        var sinceReaction = reactions.TryGetValue(guid, out var reaction) && !reactionEnds.ContainsKey(guid) && timeMs - reaction is >= BeforeAggroMs and <= RunsToEnemyMs ? reaction : timeMs - BeforeAggroMs;
        if (Take(guid, sinceReaction) is { } before)
            AddLine(data, fights[guid], before);
    }

    private void AddDeath(SpokenLines data, string guid, long timeMs, bool isFar)
    {
        data.Deaths++;
        if (finished.Remove(guid, out var last) && timeMs - last.EndMs <= TogetherMs)
            fights.TryAdd(guid, last.Fight);
        // killed by one hit: the combat flag never came
        if (!fights.TryGetValue(guid, out var fight) || fight.Death != null)
        {
            data.Fights++;
            var isOver = reactionEnds.TryGetValue(guid, out var end) && timeMs - end > TogetherMs;
            fight = fights[guid] = new Fight { Start = isOver ? timeMs : reactions.GetValueOrDefault(guid, timeMs), IsFarAtStart = isFar };
        }
        (fight.Death, fight.IsFarAtDeath) = (timeMs, isFar);
        if (isFar && !data.FarFights.Contains(fight))
            data.FarFights.Add(fight);
        if (Take(guid, timeMs - BeforeDeathMs) is { } line)
            AddLine(data, fight, line);
    }

    private void AddLine(SpokenLines data, string guid, SniffEvent e)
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
        deaths.Clear();
    }

    private static void AddLine(SpokenLines data, Fight fight, SniffEvent e)
    {
        // (who sees its enemy speaks at once: later than that, and after its death, it is a line of the death)
        var isSoon = e.TimeMs - fight.Start <= (e.TimeMs >= fight.Death ? AtAggroMs : AfterAggroMs);
        var atStart = !fight.Spoke && isSoon;
        // a second line at the beginning
        if (!atStart && fight.Death == null)
            return;
        fight.Spoke = true;
        fight.SpokeAtDeath |= fight.Death != null;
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
        {
            data.Lines[atStart ? CombatCast.Aggro : CombatCast.Death].Add(e);
            if (atStart)
                fight.First = e;
        }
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
            data.Resolve();
        }
        // (before the unclear ones are counted)
        var onAggro = entries.Values.SelectMany(e => e.Lines[CombatCast.Aggro].Keys).ToHashSet();
        var onDeath = entries.Values.SelectMany(e => e.Lines[CombatCast.Death].Keys).ToHashSet();
        foreach (var data in entries.Values)
            data.ResolveUnclear(onAggro, onDeath);
    }

    private SniffEvent? Take(string guid, long since) => pending.TryGetValue(guid, out var line) && line.TimeMs >= since && pending.Remove(guid) ? line : null;

    private void Forget(string guid)
    {
        var isLate = pendingSince.Remove(guid, out var since);
        if (!pending.Remove(guid, out var line))
            return;
        var data = entries[line.Entry!.Value];
        if (isLate)
            data.Late.Add(new SpokenLines.LateLine(line, (int)(line.TimeMs - since)));
        else
            data.CountElsewhere(line.Text!);
    }

    public int SpawnsOf(uint entry) => entries.TryGetValue(entry, out var data) ? data.Spawns : 0;

    /// <summary>What was said at these moments, no matter if it was said at others, too.</summary>
    public IReadOnlyList<SaidLine> SaidAt(uint entry) => ResolvedLinesOf(entry)?.SaidAt() ?? [];

    public List<CombatLine> LinesOf(uint entry, List<string> notes, IReadOnlySet<string>? ofSpells = null) => ResolvedLinesOf(entry)?.ToCombatLines(entry, notes, ofSpells) ?? [];

    private SpokenLines? ResolvedLinesOf(uint entry)
    {
        if (!entries.TryGetValue(entry, out var data))
            return null;
        Resolve();
        return data;
    }
}
