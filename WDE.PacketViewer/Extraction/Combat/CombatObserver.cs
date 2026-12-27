using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>A cast of a creature in a fight.</summary>
/// <param name="Spell">the spell</param>
/// <param name="TimeMs">since the beginning of the sniff</param>
/// <param name="Packet">its number</param>
/// <param name="HealthPct">of the creature then</param>
/// <param name="OnSelf">the creature is the target</param>
/// <param name="HasStart">the client was told that the cast begins, not only that it is done. A spell which another one casts has no start</param>
/// <param name="Target">the one it was aimed at, null = nobody, or many</param>
/// <param name="OnCreature">the target is no player</param>
/// <param name="HasBar">it takes time, this is only its start</param>
/// <param name="HitNobody">it missed: the target has no aura of it</param>
/// <param name="Aim">whom it was cast on, next to the one the creature hits with its weapon</param>
/// <param name="HasNoTarget">neither a unit nor a place, and it hit nobody</param>
/// <param name="IsTwice">two events cast it in the same moment</param>
public readonly record struct FightCast(uint Spell, long TimeMs, int Packet, float? HealthPct, bool OnSelf, bool HasStart = true, string? Target = null, bool OnCreature = false, bool HasBar = false, bool HitNobody = false, CastAim Aim = CastAim.Unknown, bool IsTwice = false, bool HasNoTarget = false);

public enum CastAim : byte
{
    /// <summary>It hits nobody with a weapon then, or the cast has no target.</summary>
    Unknown,
    Victim,
    /// <summary>The victim, though others fight with it, too.</summary>
    VictimOfSeveral,
    SomebodyElse
}

/// <summary>How much health it had, in percent.</summary>
public readonly record struct FightHealth(long TimeMs, float Pct);

/// <summary>One fight of one creature, as far as the player saw it.</summary>
public sealed class Fight
{
    public required string Guid { get; init; }
    public required int FirstPacket { get; init; }
    /// <summary>null = it was fighting already when the player came.</summary>
    public required long? StartMs { get; set; }
    /// <summary>It saw its enemy: it can be in a fight of its friends before.</summary>
    internal bool HasReacted { get; set; }
    /// <summary>Since when the player saw it.</summary>
    public required long SeenFromMs { get; init; }
    public long EndMs { get; set; }
    /// <summary>Of the dungeon, null = not known.</summary>
    public DungeonModes? Mode { get; init; }
    /// <summary>It left without a death.</summary>
    public bool EndsWithDespawn { get; set; }
    public List<FightCast> Casts { get; } = new();
    /// <summary>What it says to all.</summary>
    public List<SniffEvent> Lines { get; } = new();
    public List<FightEmote> Emotes { get; } = new();
    /// <summary>Every time the player saw that it has less health than before.</summary>
    public List<FightHealth> Health { get; } = new();
    /// <summary>When it saw a new enemy during the fight, the event of the aggro comes again then.</summary>
    public List<long> Reactions { get; } = new();
    /// <summary>The times of all deaths in the sniff of the fight, in order.</summary>
    internal IReadOnlyList<long> DeathsInSniff { get; init; } = [];
}

/// <summary>What the creatures of one entry did in their fights.</summary>
public sealed class CombatRecord
{
    public required uint Entry { get; init; }
    public List<Fight> Fights { get; } = new();
    public HashSet<string> Units { get; } = new();
    public int Deaths { get; internal set; }
    public int Spawns { get; internal set; }
    /// <summary>All its lines, with how many times it said them.</summary>
    public Dictionary<string, int> Said { get; } = new();
    /// <summary>How many lines it said in a language which the player does not understand.</summary>
    public int UnclearLines { get; internal set; }
    /// <summary>What a script can cast in a fight.</summary>
    public IReadOnlyDictionary<uint, CombatObservation> Spells { get; internal set; } = new Dictionary<uint, CombatObservation>();
    /// <summary>What it casts in the moment of its death.</summary>
    public DeathSpells DeathSpells { get; internal set; } = DeathSpells.None;
    public IReadOnlyList<CombatLine> Lines { get; internal set; } = [];
    /// <summary>All lines of these moments, also the ones which it says at any time.</summary>
    public IReadOnlyList<(CombatCast When, string Text)> SaidAt { get; internal set; } = [];
    public IReadOnlyList<string> LineNotes { get; internal set; } = [];
    /// <summary>What it says in the middle of fights.</summary>
    public SpellLines SpellLines { get; internal set; } = SpellLines.None;
    /// <summary>The ones which other creatures cast in their death, too, but which come with most of its deaths.</summary>
    public IEnumerable<DeathSpell> UsualSpellsOfMany => DeathSpells.Because(DeathSpellReason.OfMany).Where(d => d.Deaths >= MinOfMany && d.Deaths * 2 >= Deaths);
    private const int MinOfMany = 3;
    /// <summary>What it casts only right before it despawns or dies: the end of its event, and not of a fight.</summary>
    public IReadOnlyList<uint> FarewellSpells { get; internal set; } = [];
    /// <summary>The spells which always follow another one at once, with that one: it casts them.</summary>
    public IReadOnlyDictionary<uint, uint> FollowingSpells { get; internal set; } = new Dictionary<uint, uint>();
    /// <summary>The packets of all casts on its own, in fights and outside of them.</summary>
    public SpellPackets AllCasts { get; } = new();
    /// <summary>The packets of the casts which an aura or another spell made.</summary>
    public SpellPackets TriggeredCasts { get; } = new();
    /// <summary>The spell which made it cast the other one, as the packets tell it.</summary>
    public Dictionary<uint, uint> Causes { get; } = new();
    /// <summary>All auras which were on it, of anybody.</summary>
    public HashSet<uint> Auras { get; } = new();
    /// <summary>The ones which it got in the moment of its spawn. (its cast is not in the sniff: nobody saw the creature yet)</summary>
    public HashSet<uint> SpawnAuras { get; } = new();
    public List<Surrender> Surrenders { get; } = new();
    /// <summary>What nothing here compares nor drafts: the scene tools do. null = it never gives up.</summary>
    public string? SurrenderNote => Surrenders is [var first, ..]
        ? $"Gives up in {Surrenders.Count} of {Fights.Count} fights instead of dying: it takes the faction {first.Faction} (packets {string.Join(", ", Surrenders.Take(MaxShownSurrenders).Select(s => s.Packet))}). " +
          $"That is not in this draft, nor checked here: sniff_scene_draft of the packets {first.Packet} - {first.LastPacket} with the actor {first.Guid} drafts what it does then, start it from an event of low health"
        : null;
    private const int MaxShownSurrenders = 3;
    /// <summary>In which moments each spell was cast.</summary>
    internal Dictionary<uint, CastMoments> Moments { get; } = new();
    /// <summary>What it casts only when it spawns: an aura which it always has, or an event of its spawn, and not of a fight.</summary>
    public IReadOnlyDictionary<uint, SpawnSpell> SpawnSpells { get; internal set; } = new Dictionary<uint, SpawnSpell>();
    /// <summary>What it casts in fights, but as often outside of them: the fight is not the reason.</summary>
    public IReadOnlyList<uint> SpellsOfAnyTime { get; internal set; } = [];
    /// <summary>What it casts after a spell of another creature hit it: an event of that hit, and not of a fight.</summary>
    public IReadOnlyDictionary<uint, SpellReaction> Reactions { get; internal set; } = new Dictionary<uint, SpellReaction>();
    internal SpellReactions Hits { get; } = new();
    /// <summary>What the player who controls the creature cast.</summary>
    public HashSet<uint> CastByPlayer { get; } = new();
    /// <summary>Credits of quests and such: no part of the fight.</summary>
    public IReadOnlyList<uint> NoCombatSpells { get; internal set; } = [];
    /// <summary>The spells which the client doesn't have, the sniff is of a newer one.</summary>
    public IReadOnlyList<uint> UnknownSpells { get; internal set; } = [];
    /// <summary>The creatures which a spell was cast on.</summary>
    public Dictionary<uint, HashSet<uint>> TargetEntries { get; } = new();

    /// <summary>So many times it was cast in the moment of a spawn.</summary>
    public int SpawnsWith(uint spell) => Moments.TryGetValue(spell, out var moments) ? moments.AtSpawn : 0;

    /// <returns>null = it is not cast in the moment of its death, or for another reason</returns>
    public DeathSpell? DeathSpellOf(uint spell, DeathSpellReason reason) => DeathSpells.Of(Entry, spell, reason);

    /// <summary>All difficulties the fights were in, null = not known.</summary>
    public DungeonModes? Modes => Fights.Count == 0 || Fights.Any(f => f.Mode == null) ? null : Fights.Aggregate(DungeonModes.None, (all, fight) => all | fight.Mode!.Value);

    /// <summary>The difficulties in which the spell was cast, null = one is not known.</summary>
    public DungeonModes? ModesOf(uint spell)
    {
        DungeonModes modes = DungeonModes.None;
        foreach (var fight in Fights)
            if (fight.Casts.Any(cast => cast.Spell == spell))
            {
                if (fight.Mode is not { } mode)
                    return null;
                modes |= mode;
            }
        return modes;
    }

    public IEnumerable<int> PacketsOf(uint spell) => Fights.SelectMany(f => f.Casts).Where(c => c.Spell == spell).Select(c => c.Packet);
}

/// <summary>A creature gave up in a fight: it changed its faction and did not die.</summary>
/// <param name="Packet">of the change</param>
/// <param name="LastPacket">of its despawn, or the one of the change when it stayed</param>
/// <param name="Faction">the new one</param>
/// <param name="Guid">the creature</param>
public readonly record struct Surrender(int Packet, int LastPacket, uint Faction, string Guid);

/// <summary>What a creature casts only when it spawns.</summary>
/// <param name="Spell">the spell</param>
/// <param name="Times">how many times</param>
/// <param name="IsOfScript">an event of the spawn can do it: on itself, nearly every time, and no buff which has to be renewed</param>
public readonly record struct SpawnSpell(uint Spell, int Times, bool IsOfScript);

/// <summary>How many times a spell was cast in the moments which are no part of a fight.</summary>
internal sealed class CastMoments
{
    public int All;
    /// <summary>Far from any fight, or right after one.</summary>
    public int InPeace;
    public int AtSpawn;
    public int OnSelf;
    /// <summary>Right before the creature despawned or died.</summary>
    public int AtEnd;
}

/// <summary>Finds the fights of the creatures and what they do in them.</summary>
public sealed class CombatObserver
{
    /// <summary>Two casts so close are one, on many targets, or a pulse.</summary>
    private const int SameCastMs = 500;
    /// <summary>The events of a script which are due run in one update of the creature.</summary>
    private const int SameUpdateMs = 10;
    /// <summary>In it a creature has no time for all of its spells.</summary>
    private const int ShortFightMs = 5000;
    /// <summary>A spell which another one casts starts with it.</summary>
    private const int FollowsMs = 100;
    private const int MinFollowing = 3;
    /// <summary>Two timers rarely end in the same update.</summary>
    private const int MinAtOnce = 2;
    /// <summary>In percent: the other spell can be out of sight.</summary>
    private const int MostlyFollows = 80;
    /// <summary>An interrupted cast begins again that soon, when the creature may cast again.</summary>
    private const int RestartMs = 8000;
    /// <summary>A cast can begin the fight.</summary>
    private const int OpensFightMs = 5000;
    /// <summary>What it does so long before the client is told that it fights belongs to the fight.</summary>
    private const int OpeningMs = 500;
    /// <summary>What it does so soon after a fight belongs to its end, also when the next one begins with it.</summary>
    private const int AfterFightMs = 2000;
    /// <summary>A fight which begins again that soon went on: for a moment there was no enemy.</summary>
    private const int SameFightMs = 3000;
    /// <summary>What it does so soon after a player chose an option is the answer to it, and not of the fight which begins with it.</summary>
    private const int AnswerMs = 1000;
    private const int MinInPeace = 2;
    /// <summary>From the start of such a cast to the despawn.</summary>
    private const int FarewellMs = 5000;
    /// <summary>From the start of such a cast to the death.</summary>
    private const int LastCastMs = 500;
    private const int MinFarewells = 2;
    private const int MinAtSpawn = 2;
    /// <summary>The first update of the creature comes about 800 ms after its spawn.</summary>
    private const int AtSpawnMs = 1000;
    /// <summary>In percent of the spawns.</summary>
    private const int MostSpawns = 80;
    /// <summary>In percent of its duration: the aura of the last cast is there until then, the cast time can shorten the rest.</summary>
    private const int SurelyThere = 75;
    /// <summary>A cast which is due comes in this time, also when the creature does something else at first.</summary>
    private const int SurelyFreeMs = 4000;
    private const int ShownLines = 5;
    /// <summary>Every creature dazes a target it hits from behind.</summary>
    public const uint SpellDazed = 1604;

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;

    public CombatObserver(ICachedDatabaseProvider database, IDbcSpellService spells)
    {
        this.database = database;
        this.spells = spells;
    }

    /// <summary>All creatures which fought, spoke or died.</summary>
    public IReadOnlyList<CombatRecord> Observe(IReadOnlyList<SniffEventCollector> sniffs, uint? onlyEntry, CancellationToken token)
    {
        var records = new Dictionary<uint, CombatRecord>();
        var talk = new CombatTalk();
        var deathSpells = DeathSpells.Find(sniffs.Select(sniff => sniff.Events), spells.IsSuicide, spells.IsForTheDead);
        foreach (var sniff in sniffs)
        {
            token.ThrowIfCancellationRequested();
            Record(sniff, onlyEntry, deathSpells, talk, records);
            talk.EndOfSniff();
        }
        foreach (var record in records.Values)
        {
            token.ThrowIfCancellationRequested();
            Summarize(record, deathSpells, talk);
        }
        return records.Values.ToList();
    }

    private void Record(SniffEventCollector sniff, uint? onlyEntry, DeathSpells deathSpells, CombatTalk talk, Dictionary<uint, CombatRecord> records)
    {
        var entryOf = sniff.Objects.GroupBy(o => o.Value.Guid).ToDictionary(o => o.Key, o => o.First().Key.Entry);
        var current = new Dictionary<string, Fight>();
        var ofSniff = new List<Fight>();
        // the casts with a cast bar which are not done yet
        var started = new Dictionary<(string guid, uint spell), long>();

        var fightsOf = sniff.Events.Where(e => e is { Type: SniffEventType.CombatEnter, Guid: not null }).ToLookup(e => e.Guid!, e => e.TimeMs);

        var deaths = sniff.Events.Where(e => e.Type == SniffEventType.Death).Select(e => e.TimeMs).ToList();

        CombatRecord RecordOf(uint entry) => records.TryGetValue(entry, out var record) ? record : records[entry] = new CombatRecord { Entry = entry };

        Fight Begin(string guid, uint entry, SniffEvent e, long? start)
        {
            var record = RecordOf(entry);
            foreach (var cast in started.Keys.Where(s => s.guid == guid).ToList())
                started.Remove(cast);
            record.Units.Add(guid);
            var fight = current[guid] = new Fight { Guid = guid, FirstPacket = e.Packet, StartMs = start, SeenFromMs = start ?? e.TimeMs, EndMs = e.TimeMs, DeathsInSniff = deaths, Mode = sniff.ModeOf(e) };
            record.Fights.Add(fight);
            ofSniff.Add(fight);
            return fight;
        }

        var spawnedAt = new Dictionary<string, long>();
        // when they began the casts which are not done yet
        var begun = new Dictionary<(string Guid, uint Spell), long>();
        var foughtUntil = new Dictionary<string, long>();
        var lastFights = new Dictionary<string, Fight>();
        // when a player chose an option of theirs
        var answered = new Dictionary<string, long>();
        // who changed its faction in a fight
        var surrendered = new Dictionary<string, Surrender>();
        // when they saw an enemy the last time
        var reactedAt = new Dictionary<string, long>();
        // what they cast lately: some of it can be the end
        var lastCasts = new Dictionary<string, List<(uint Spell, long TimeMs)>>();

        // when they saw an enemy and what they cast outside of fights: the last of it can begin the next fight
        var openings = new Dictionary<string, List<SniffEvent>>();
        void AddToOpening(SniffEvent e)
        {
            if (!openings.TryGetValue(e.Guid!, out var opening))
                opening = openings[e.Guid!] = [];
            if (opening.Count > 0 && e.TimeMs - opening[^1].TimeMs > OpeningMs)
                opening.Clear();
            opening.Add(e);
        }

        // an aura or another spell casts them too, a script must not
        void Cast(Fight fight, uint entry, SniffEvent e)
        {
            if (e is not { Spell: { } spell and not SpellDazed, Guid: { } guid } || e.ByPlayer == true || deathSpells.Contains(entry, spell))
                return;
            if (e.Triggered == true)
            {
                // only the end of the cast tells it
                if (e.Type == SniffEventType.SpellCast && started.Remove((guid, spell)) && fight.Casts.FindLastIndex(c => c.Spell == spell) is >= 0 and var wrong)
                    fight.Casts.RemoveAt(wrong);
                return;
            }
            // a cast with a cast bar comes twice, at its start and when it is done. So does one which waits for the next swing
            if (e.Type == SniffEventType.SpellCast)
            {
                if (!started.Remove((guid, spell)))
                    AddCast(RecordOf(entry), fight, e, spell, entryOf);
                else if (fight.Casts.FindLastIndex(c => c.Spell == spell) is >= 0 and var index)
                    fight.Casts[index] = WithEnd(RecordOf(entry), fight.Casts[index], e, spell, entryOf);
                return;
            }
            // it is started again when it was interrupted, or when the swing it waits for doesn't come
            if (started.TryGetValue((guid, spell), out var before) && (e.CastTimeMs == 0 || e.TimeMs - before <= RestartMs))
                return;
            started[(guid, spell)] = e.TimeMs;
            AddCast(RecordOf(entry), fight, e, spell, entryOf);
        }

        void AddAims(Fight fight)
        {
            for (int i = 0; i < fight.Casts.Count; ++i)
                if (fight.Casts[i] is { OnSelf: false, Target: { } target, TimeMs: var time } cast && sniff.Melee.VictimAt(fight.Guid, time) is { } victim)
                    fight.Casts[i] = cast with { Aim = target != victim ? CastAim.SomebodyElse : sniff.Melee.HasSeveralEnemies(fight.Guid, time) ? CastAim.VictimOfSeveral : CastAim.Victim };
        }

        var hits = new SpellHits(entryOf, entry => onlyEntry == null || entry == onlyEntry ? RecordOf(entry).Hits : null);
        bool IsAtReaction(SniffEvent e) => e.Type is SniffEventType.SpellCastStart or SniffEventType.SpellCast && reactedAt.TryGetValue(e.Guid!, out var reacted) && e.TimeMs - reacted <= SameUpdateMs;

        foreach (var e in sniff.Events)
        {
            hits.Add(e);
            if (e.Guid == null || e.Entry is not { } entry || !e.IsOfCreature || onlyEntry.HasValue && entry != onlyEntry)
                continue;
            talk.Add(e);
            if (current.TryGetValue(e.Guid, out var fight))
            {
                fight.EndMs = e.TimeMs;
                fight.EndsWithDespawn = e.Type == SniffEventType.Despawn;
                if (e.HealthPct is > 0 and var health && (fight.Health.Count == 0 || health < fight.Health[^1].Pct))
                    fight.Health.Add(new FightHealth(e.TimeMs, health));
            }
            else if (e.InCombat == true)
                fight = Begin(e.Guid, entry, e, null);
            if (e.Type == SniffEventType.Death)
                RecordOf(entry).Deaths++;
            if (e is { Type: SniffEventType.FactionChanged, Id: { } faction } && fight is { StartMs: { } fightStart } && e.TimeMs - fightStart > OpeningMs)
                surrendered.TryAdd(e.Guid, new Surrender(e.Packet, e.Packet, faction, e.Guid));
            else if (e.Type is SniffEventType.Death or SniffEventType.Despawn && surrendered.Remove(e.Guid, out var gaveUp) && e.Type == SniffEventType.Despawn)
                RecordOf(entry).Surrenders.Add(gaveUp with { LastPacket = e.Packet });
            var begunAt = e.TimeMs;
            if (e is { Type: SniffEventType.SpellCastStart, Spell: { } beginning })
                begun[(e.Guid, beginning)] = e.TimeMs;
            else if (e is { Type: SniffEventType.SpellCast, Spell: { } done } && begun.Remove((e.Guid, done), out var since))
                begunAt = since;
            if (e is { Type: SniffEventType.SpellCast, Spell: { } any } && e.Triggered != true)
            {
                var ofEntry = RecordOf(entry);
                if (e.ByPlayer == true)
                    ofEntry.CastByPlayer.Add(any);
                else
                {
                    ofEntry.AllCasts.Add(any, e.Packet);
                    ofEntry.Hits.AddCast(e.Guid, any, e.TimeMs);
                    if (!ofEntry.Moments.TryGetValue(any, out var moments))
                        moments = ofEntry.Moments[any] = new();
                    moments.All++;
                    if (fight == null && !IsAtReaction(e) && (foughtUntil.TryGetValue(e.Guid, out var until) && e.TimeMs - until <= AfterFightMs && IsOnSelf(e) || !fightsOf[e.Guid].Any(start => start >= e.TimeMs && start - e.TimeMs <= OpensFightMs)))
                        moments.InPeace++;
                    if (spawnedAt.TryGetValue(e.Guid, out var spawned) && begunAt - spawned <= AtSpawnMs)
                        moments.AtSpawn++;
                    if (IsOnSelf(e))
                        moments.OnSelf++;
                    if (!lastCasts.TryGetValue(e.Guid, out var lately))
                        lately = lastCasts[e.Guid] = [];
                    lately.RemoveAll(c => e.TimeMs - c.TimeMs > FarewellMs);
                    lately.Add((any, e.TimeMs));
                }
            }
            else if (e is { Type: SniffEventType.SpellCast, Spell: { } effect })
            {
                RecordOf(entry).TriggeredCasts.Add(effect, e.Packet);
                if (e.TriggeredBy is { } cause)
                    RecordOf(entry).Causes[effect] = cause;
            }
            if (e.Type is SniffEventType.Despawn or SniffEventType.Death && lastCasts.Remove(e.Guid, out var ending))
                foreach (var (spell, time) in ending)
                    if (e.TimeMs - time <= (e.Type == SniffEventType.Death ? LastCastMs : FarewellMs))
                        RecordOf(entry).Moments[spell].AtEnd++;
            switch (e.Type)
            {
                case SniffEventType.Chat when e.UnclearText != null:
                    RecordOf(entry).UnclearLines++;
                    break;
                case SniffEventType.Chat when !string.IsNullOrEmpty(e.Text):
                    var said = RecordOf(entry).Said;
                    said[e.Text] = said.GetValueOrDefault(e.Text) + 1;
                    if (SpellLines.IsForAll(e) && e.Text != CombatTalk.FleeText && !talk.IsAnswer(e))
                        fight?.Lines.Add(e);
                    break;
                case SniffEventType.Emote when e.Emote is > 0 and var emote:
                    fight?.Emotes.Add(new FightEmote((uint)emote, e.TimeMs, e.Packet));
                    break;
                case SniffEventType.AuraApplied when e.Spell is { } aura:
                    RecordOf(entry).Auras.Add(aura);
                    if (spawnedAt.TryGetValue(e.Guid, out var appeared) && e.TimeMs - appeared <= AtSpawnMs)
                        RecordOf(entry).SpawnAuras.Add(aura);
                    break;
                case SniffEventType.Spawn:
                    spawnedAt[e.Guid] = e.TimeMs;
                    break;
                // the aggro comes only now
                case SniffEventType.AiReaction when fight is { HasReacted: false, StartMs: not null, Casts.Count: 0 }:
                    reactedAt[e.Guid] = e.TimeMs;
                    fight.HasReacted = true;
                    fight.StartMs = e.TimeMs;
                    break;
                case SniffEventType.AiReaction when fight != null:
                    reactedAt[e.Guid] = e.TimeMs;
                    fight.HasReacted = true;
                    fight.Reactions.Add(e.TimeMs);
                    break;
                case SniffEventType.AiReaction:
                    reactedAt[e.Guid] = e.TimeMs;
                    AddToOpening(e);
                    break;
                case SniffEventType.CombatEnter:
                    var opening = openings.Remove(e.Guid, out var before) ? OpeningOf(before, e.TimeMs) : [];
                    if (lastFights.Remove(e.Guid, out var previous) && e.TimeMs - foughtUntil[e.Guid] <= SameFightMs)
                        fight = current[e.Guid] = previous;
                    else
                        fight = Begin(e.Guid, entry, e, opening.Count > 0 ? opening[0].TimeMs : e.TimeMs);
                    fight.HasReacted |= opening.Any(o => o.Type == SniffEventType.AiReaction);
                    foreach (var cast in opening)
                        Cast(fight, entry, cast);
                    break;
                // killed at once: the client was never told that it fights
                case SniffEventType.Death when fight == null && openings.Remove(e.Guid, out var only) && OpeningOf(only, e.TimeMs) is { Count: > 0 } last && (last.Any(IsCastOnOther) || last.Any(IsAtReaction)):
                    fight = Begin(e.Guid, entry, e, last[0].TimeMs);
                    foreach (var cast in last)
                        Cast(fight, entry, cast);
                    current.Remove(e.Guid);
                    break;
                case SniffEventType.CombatExit or SniffEventType.Death or SniffEventType.Despawn or SniffEventType.OutOfRange:
                    if (e.Type == SniffEventType.CombatExit && fight != null)
                        (foughtUntil[e.Guid], lastFights[e.Guid]) = (e.TimeMs, fight);
                    else
                        lastFights.Remove(e.Guid);
                    current.Remove(e.Guid);
                    openings.Remove(e.Guid);
                    break;
                // (a cast can fail in the moment in which it starts, e.g. when the creature dies)
                case SniffEventType.SpellCastStart or SniffEventType.SpellCast or SniffEventType.SpellCastFailed:
                    if (fight != null)
                        Cast(fight, entry, e);
                    else if (!answered.TryGetValue(e.Guid, out var answer) || e.TimeMs - answer > AnswerMs)
                        AddToOpening(e);
                    break;
                case SniffEventType.GossipSelect:
                    answered[e.Guid] = e.TimeMs;
                    break;
            }
        }
        foreach (var gaveUp in surrendered.Values)
            RecordOf(entryOf[gaveUp.Guid]).Surrenders.Add(gaveUp);
        foreach (var done in ofSniff)
            AddAims(done);
    }

    /// <summary>What belongs to the fight: it begins when the creature sees the enemy, or with a cast on somebody.</summary>
    private static List<SniffEvent> OpeningOf(List<SniffEvent> before, long fightMs)
    {
        var first = before.FindIndex(e => fightMs - e.TimeMs <= OpeningMs && (e.Type == SniffEventType.AiReaction || IsCastOnOther(e)));
        return first == -1 ? [] : before.GetRange(first, before.Count - first);
    }

    /// <summary>What hits the caster, too, is no attack.</summary>
    private static bool IsCastOnOther(SniffEvent e) => e.Type is SniffEventType.SpellCastStart or SniffEventType.SpellCast && !IsOnSelf(e) && e.Targets?.Contains(e.Guid!) != true;

    private static bool IsOnSelf(SniffEvent cast) => cast.Target == null ? cast.Targets is not { Count: > 0 } targets || targets is [var only] && only == cast.Guid : cast.Target == cast.Guid;

    private void AddCast(CombatRecord record, Fight fight, SniffEvent e, uint spell, IReadOnlyDictionary<string, uint> entryOf)
    {
        for (int i = fight.Casts.Count - 1; i >= 0 && e.TimeMs - fight.Casts[i].TimeMs < SameCastMs; --i)
            if (fight.Casts[i] is var before && before.Spell == spell)
            {
                // (more targets of one cast come without a start of their own)
                if (e.TimeMs - before.TimeMs <= SameUpdateMs && before.HasStart && e.Type == SniffEventType.SpellCastStart)
                    fight.Casts[i] = before with { IsTwice = true };
                return;
            }
        var target = TargetOf(record, e, spell, entryOf);
        fight.Casts.Add(new FightCast(spell, e.TimeMs, e.Packet, e.HealthPct, target.IsSelf, e.Type != SniffEventType.SpellCast, target.Guid, target.IsCreature, e.CastTimeMs > 0, e.HitNobody == true, HasNoTarget: IsWithoutTarget(e)));
    }

    /// <summary>Only the end of a cast tells it.</summary>
    private static bool IsWithoutTarget(SniffEvent e) => e is { Type: SniffEventType.SpellCast, Target: null, Targets: not { Count: > 0 }, Position: null };

    /// <summary>With old clients only the end of a cast tells whom it hits.</summary>
    private FightCast WithEnd(CombatRecord record, FightCast cast, SniffEvent end, uint spell, IReadOnlyDictionary<string, uint> entryOf)
    {
        cast = cast with { HitNobody = cast.HitNobody || end.HitNobody == true, HasNoTarget = cast.Target == null && !cast.OnSelf && IsWithoutTarget(end) };
        if (cast.Target != null || cast.OnSelf)
            return cast;
        var target = TargetOf(record, end, spell, entryOf);
        return cast with { OnSelf = target.IsSelf, Target = target.Guid, OnCreature = target.IsCreature };
    }

    /// <summary>The guid is null when there is none, or several.</summary>
    private readonly record struct CastTarget(string? Guid, bool IsSelf, bool IsCreature);

    /// <summary>The creatures among the targets are added to the record.</summary>
    private CastTarget TargetOf(CombatRecord record, SniffEvent e, uint spell, IReadOnlyDictionary<string, uint> entryOf)
    {
        var target = e.Target ?? (e.Targets is [var only] ? only : null);
        if (target != null && target == e.Guid)
            return new CastTarget(target, true, false);
        foreach (var other in e.Target != null ? [e.Target] : e.Targets ?? [])
            if (other != e.Guid && IsCreature(other))
            {
                var creature = entryOf[other];
                if (!record.TargetEntries.TryGetValue(spell, out var creatures))
                    creatures = record.TargetEntries[spell] = new();
                creatures.Add(creature);
            }
        return new CastTarget(target, false, target != null && IsCreature(target));

        bool IsCreature(string guid) => entryOf.TryGetValue(guid, out var entry) && database.GetCachedCreatureTemplate(entry) != null;
    }

    private void Summarize(CombatRecord record, DeathSpells deathSpells, CombatTalk talk)
    {
        var cast = record.Fights.SelectMany(f => f.Casts).Select(c => c.Spell).ToHashSet();
        var triggered = cast.SelectMany(spells.TriggeredSpells).ToHashSet();
        record.FollowingSpells = FindFollowing(record.Fights);
        triggered.UnionWith(record.FollowingSpells.Keys);
        record.NoCombatSpells = cast.Where(spells.IsNoCombatSpell).ToList();
        cast.ExceptWith(triggered);
        record.Reactions = record.Hits.Find().Where(r => cast.Contains(r.Spell)).ToDictionary(r => r.Spell);
        cast.ExceptWith(record.Reactions.Keys);
        record.SpellsOfAnyTime = cast.Where(s => record.Moments.GetValueOrDefault(s)?.InPeace is >= MinInPeace and var inPeace && inPeace >= record.PacketsOf(s).Count()).ToList();
        record.Spawns = talk.SpawnsOf(record.Entry);
        record.SpawnSpells = FindSpawnSpells(record);
        cast.ExceptWith(record.SpawnSpells.Keys);
        cast.ExceptWith(record.SpellsOfAnyTime);
        cast.ExceptWith(record.NoCombatSpells);
        record.FarewellSpells = cast.Where(s => IsFarewell(record, s)).ToList();
        cast.ExceptWith(record.FarewellSpells);
        record.UnknownSpells = spells.SpellCount > 0 ? cast.Where(s => !spells.Exists(s)).ToList() : [];
        cast.ExceptWith(record.UnknownSpells);
        record.Spells = cast.ToDictionary(spell => spell, spell => Observe(record.Fights, spell));
        record.DeathSpells = deathSpells.Where(d => d.Entry == record.Entry &&
            (d.Reason == DeathSpellReason.OfMany || !triggered.Contains(d.Spell) && (spells.SpellCount == 0 || spells.Exists(d.Spell))));
        var notes = new List<string>();
        record.Lines = talk.LinesOf(record.Entry, notes);
        record.SaidAt = talk.SaidAt(record.Entry);
        record.SpellLines = SpellLines.Find(record.Entry, record.Fights, record.Spells.Keys.ToList(), record.Lines.SelectMany(l => l.Line.Texts).ToHashSet());
        var chatter = FightChatter.Find(record.Entry, record.Fights, record.Lines.SelectMany(l => l.Line.Texts).Concat(record.SpellLines.OfSpells.SelectMany(l => l).SelectMany(line => line.Texts)).ToHashSet());
        if (chatter?.Timer is { } timer)
        {
            record.Lines = [.. record.Lines, chatter];
            record.SpellLines = record.SpellLines with { Others = [] };
            notes.Add($"Speaks in fights every {timer.Pauses.Min() / 1000f:0.#} - {timer.Pauses.Max() / 1000f:0.#} s ({timer.Pauses.Count} pauses), so rather a timer with a random line than its health: {string.Join(", ", chatter.Line.Texts.Select(text => $"'{text}'"))}");
        }
        foreach (var lines in record.SpellLines.OfSpells)
            notes.Add($"Says {string.Join(" and ", lines.Select(line => string.Join(" or ", line.Texts.Select(t => $"'{t}'"))))} when it casts {spells.Named(lines.Key)}");
        if (record.SpellLines.Others.Count > 0)
            notes.Add($"Says in the middle of fights, nothing tells for sure why: {string.Join(", ", record.SpellLines.Others.Take(ShownLines))}. See sniff_events: health, a timer, an answer to another creature?");
        foreach (var spell in record.FarewellSpells)
            notes.Add($"{spells.Named(spell)} is cast only right before it despawns or dies (packet {record.PacketsOf(spell).First()}): it belongs to what makes the creature leave, and not to the fight");
        foreach (var reaction in record.Reactions.Values)
            notes.Add($"{spells.Named(reaction.Spell)} always comes {reaction.After} after {spells.Named(reaction.To)} of {reaction.Caster} hits it ({reaction.Count} times, packet {record.AllCasts.Of(reaction.Spell)?[0]}): an event of that hit casts it, and not a timer of the fight");
        foreach (var (spell, times, isOfScript) in record.SpawnSpells.Values)
            notes.Add($"{spells.Named(spell)} is cast only when it spawns ({times} of {record.Spawns} times, packet {record.AllCasts.Of(spell)![0]}): " +
                      (isOfScript ? "the draft has an event of the spawn" : "an aura which it always has (creature_template_addon), or an event of the spawn, and not of the fight"));
        notes.AddRange(FightEmotes.Describe(record.Fights, spells));
        foreach (var death in record.DeathSpells.Because(DeathSpellReason.Unclear))
            notes.Add($"{spells.Named(death.Spell)} was cast only in the moment of a death (packet {death.Packets[0]}), too few times or too early in the fight to tell if the death makes it: it is not drafted");
        record.LineNotes = notes;
    }

    private Dictionary<uint, SpawnSpell> FindSpawnSpells(CombatRecord record)
    {
        var ofOthers = record.Moments.Keys.SelectMany(spells.TriggeredSpells).ToHashSet();
        var result = new Dictionary<uint, SpawnSpell>();
        foreach (var (spell, moments) in record.Moments)
            if (moments.AtSpawn == moments.All && moments.AtSpawn is > 0 and var times && (times >= MinAtSpawn || moments.OnSelf == times) && !ofOthers.Contains(spell) && (spells.SpellCount == 0 || spells.Exists(spell)))
                result[spell] = new SpawnSpell(spell, times, times >= MinAtSpawn && moments.OnSelf == times && times * 100 >= record.Spawns * MostSpawns && spells.BuffDurationOf(spell) == null);
        return result;
    }

    private static bool IsFarewell(CombatRecord record, uint spell)
    {
        if (record.Moments.GetValueOrDefault(spell) is { AtEnd: >= MinFarewells } moments && moments.AtEnd == moments.All)
            return true;
        int casts = 0;
        foreach (var fight in record.Fights)
            foreach (var cast in fight.Casts)
                if (cast.Spell != spell)
                    continue;
                else if (fight.EndsWithDespawn && fight.EndMs - cast.TimeMs <= FarewellMs)
                    casts++;
                else
                    return false;
        return casts >= MinFarewells;
    }

    private static Dictionary<uint, uint> FindFollowing(IReadOnlyList<Fight> fights)
    {
        var count = new Dictionary<uint, int>();
        var after = new Dictionary<(uint Spell, uint First), int>();
        // in the same update of the creature, and not at the beginning of the fight: an event of the aggro can cast both
        var atOnce = new Dictionary<(uint Spell, uint First), int>();
        foreach (var fight in fights)
        {
            var casts = fight.Casts;
            for (int i = 0; i < casts.Count; ++i)
            {
                var cast = casts[i];
                count[cast.Spell] = count.GetValueOrDefault(cast.Spell) + 1;
                for (int j = i - 1; j >= 0 && cast.TimeMs - casts[j].TimeMs <= FollowsMs; --j)
                {
                    var pair = (cast.Spell, casts[j].Spell);
                    after[pair] = after.GetValueOrDefault(pair) + 1;
                    if (cast.TimeMs - casts[j].TimeMs <= SameUpdateMs && casts[j].Spell != cast.Spell && cast.TimeMs - (fight.StartMs ?? fight.SeenFromMs) > OpeningMs)
                        atOnce[pair] = atOnce.GetValueOrDefault(pair) + 1;
                }
            }
        }
        var result = new Dictionary<uint, uint>();
        foreach (var ((spell, first), times) in after.OrderByDescending(a => a.Value))
            if (times >= MinFollowing && times * 100 >= count[spell] * MostlyFollows && !result.ContainsKey(first))
                result.TryAdd(spell, first);
        foreach (var ((spell, first), times) in atOnce)
            if (times >= MinAtOnce && times == count[spell] && !result.ContainsKey(first))
                result.TryAdd(spell, first);
        AddWithoutStart(fights, result);
        return result;
    }

    /// <summary>Never told to begin, and always in the moment in which another cast begins: that spell casts it, no matter
    /// which of them comes first. Once is enough to know it. (With a cast bar it casts nothing when it begins.)</summary>
    private static void AddWithoutStart(IReadOnlyList<Fight> fights, Dictionary<uint, uint> following)
    {
        var parents = new Dictionary<uint, uint>();
        var others = new HashSet<uint>();
        foreach (var casts in fights.Select(f => f.Casts))
            for (int i = 0; i < casts.Count; ++i)
                if (others.Contains(casts[i].Spell))
                    continue;
                else if (!casts[i].HasStart && FindStarted(casts, i) is { } parent && parents.GetValueOrDefault(casts[i].Spell, parent) == parent)
                    parents[casts[i].Spell] = parent;
                else
                    others.Add(casts[i].Spell);
        foreach (var (spell, parent) in parents)
            if (!others.Contains(spell) && !following.ContainsKey(parent))
                following.TryAdd(spell, parent);
    }

    /// <returns>the spell which begins in the moment of the cast</returns>
    private static uint? FindStarted(List<FightCast> casts, int index)
    {
        var time = casts[index].TimeMs;
        for (int i = index - 1; i >= 0 && time - casts[i].TimeMs <= FollowsMs; --i)
            if (casts[i] is { HasStart: true, HasBar: false })
                return casts[i].Spell;
        for (int i = index + 1; i < casts.Count && casts[i].TimeMs - time <= FollowsMs; ++i)
            if (casts[i] is { HasStart: true, HasBar: false })
                return casts[i].Spell;
        return null;
    }

    private CombatObservation Observe(IReadOnlyList<Fight> fights, uint spell)
    {
        var seen = new CombatObservation
        {
            Spell = spell, IsHeal = spells.IsHeal(spell), IsForFriends = spells.IsForFriends(spell), IsAroundCaster = spells.IsAroundCaster(spell), IsShot = spells.IsShot(spell), IsRangedAttack = spells.IsRangedAttack(spell), Range = spells.GetSpellRange(spell),
            IsEndlessAura = spells.IsEndlessAura(spell),
            DurationMs = spells.GetSpellDuration(spell) is { TotalMilliseconds: > 0 and < int.MaxValue } duration ? (int)duration.TotalMilliseconds : 0
        };
        var lastOn = new Dictionary<string, long>();
        foreach (var fight in fights)
        {
            long? last = null;
            lastOn.Clear();
            foreach (var cast in fight.Casts)
            {
                if (cast.Spell != spell)
                    continue;
                if (cast.IsTwice)
                    seen.Twice++;
                if (cast.Target != null)
                {
                    if (lastOn.TryGetValue(cast.Target, out var on) && (cast.TimeMs - on) * 100 < seen.DurationMs * SurelyThere)
                        seen.OverOwnAura++;
                    if (!cast.HitNobody)
                        lastOn[cast.Target] = cast.TimeMs;
                }
                if (last is { } before)
                    seen.Repeat.Add((int)(cast.TimeMs - before));
                else
                {
                    if (fight.StartMs is { } start)
                        seen.AddFirst((int)(cast.TimeMs - start), (int)(cast.TimeMs - fight.Reactions.Where(reacted => reacted <= cast.TimeMs).Append(start).Max()));
                    // it goes down only, so the last one is the lowest
                    if (fight.Health.FindLastIndex(h => cast.TimeMs - h.TimeMs >= SurelyFreeMs) is >= 0 and var known)
                        seen.HealthBefore.Add(fight.Health[known].Pct);
                }
                last = cast.TimeMs;
                if (cast.HealthPct is { } health)
                    seen.Health.Add(health);
                if (cast.OnSelf)
                    seen.OnSelf++;
                else
                    seen.OnOthers++;
                if (cast.HasNoTarget)
                    seen.WithoutTarget++;
                if (cast.OnCreature)
                    seen.OnCreatures++;
                if (cast.HasBar)
                    seen.WithBar++;
                switch (cast.Aim)
                {
                    case CastAim.Victim:
                        seen.OnVictim++;
                        break;
                    case CastAim.VictimOfSeveral:
                        seen.OnVictim++;
                        seen.OnVictimOfSeveral++;
                        break;
                    case CastAim.SomebodyElse:
                        seen.OnOtherEnemy++;
                        break;
                }
            }
            if (last is { } end)
                seen.LongestWithout = Math.Max(seen.LongestWithout, (int)(fight.EndMs - end));
            if (last != null)
            {
                seen.FightsWith++;
                if (fight.StartMs != null)
                    seen.WholeFightsWith++;
            }
            else if (fight.EndMs - fight.SeenFromMs >= ShortFightMs)
            {
                seen.FightsWithout++;
                seen.WithoutMs.Add((int)(fight.EndMs - fight.SeenFromMs));
                if (fight.StartMs != null)
                    seen.WholeWithoutMs.Add((int)(fight.EndMs - fight.SeenFromMs));
            }
        }
        return seen;
    }
}
