using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Why a spell is cast in the moment of a death.</summary>
public enum DeathSpellReason
{
    /// <summary>The death makes the creature cast it.</summary>
    Death,
    /// <summary>Not of the creature: many different ones cast it, e.g. what a demon hunter gets from the dead. Or all have it in their scripts.</summary>
    OfMany,
    /// <summary>It comes only with some deaths, so the death doesn't make it: rather it kills the creature, or despawns it.</summary>
    KillsCreature,
    /// <summary>Only those cast it which cast another spell before: that one ends with the death, and casts it.</summary>
    EndOfSpell,
    /// <summary>Only those cast it which died with an aura of somebody else.</summary>
    NeedsAura,
    /// <summary>Nothing tells it: they are too few.</summary>
    Unclear
}

/// <summary>A spell which a creature casts only in the moment it dies.</summary>
public sealed class DeathSpell(uint entry, uint spell)
{
    /// <summary>The creatures in whose death it was cast.</summary>
    private readonly HashSet<string> dead = new();
    private readonly List<int> packets = new();

    public uint Entry => entry;
    public uint Spell => spell;
    public DeathSpellReason Reason { get; internal set; }
    /// <summary>Each death has only one of several spells.</summary>
    public bool IsOneOfSeveral { get; internal set; }

    /// <summary>In so many deaths it was cast, at least once.</summary>
    public int Deaths => dead.Count;

    public IReadOnlyList<int> Packets => packets;
    public bool OnSelf { get; private set; }
    /// <summary>In all of the deaths it was cast on somebody else.</summary>
    public bool IsNeverOnSelf { get; private set; } = true;

    /// <summary>How many of the casts were not in the moment of a death.</summary>
    internal int Others { get; set; }
    /// <summary>The ones of them which came a little earlier.</summary>
    internal int Nearly { get; set; }
    /// <summary>Always in the moment of a death. One of several can be told too early.</summary>
    internal bool IsOnlyOfDeaths => Others == 0 || Others == 1 && Nearly == 1 && Deaths >= SureDeaths;
    private const int SureDeaths = 4;
    /// <summary>How many of the casts are on somebody else, closer to the beginning of the fight than to the death.</summary>
    internal int Openings { get; set; }
    /// <summary>It was killed at once, right after it cast the spell on its enemy.</summary>
    internal bool IsAlwaysOpening => Openings == packets.Count;
    internal bool IsAlwaysTriggered { get; private set; } = true;

    /// <summary>In milliseconds: the client is told about the death that long after the script of it at the latest.</summary>
    private const int ToldMs = 120;
    /// <summary>Each cast came so long before the death that the death did not make it.</summary>
    public bool IsBeforeDeath { get; private set; } = true;

    /// <param name="cast">the event</param>
    /// <param name="guid">of the creature</param>
    /// <param name="deathAfterMs">from the cast to the death, negative = it was dead already</param>
    internal void Add(SniffEvent cast, string guid, long deathAfterMs)
    {
        IsBeforeDeath &= deathAfterMs > ToldMs;
        packets.Add(cast.Packet);
        dead.Add(guid);
        IsAlwaysTriggered &= cast.Triggered == true;
        OnSelf = cast.Target == guid || cast.Target == null && cast.Targets is null or { Count: 0 };
        IsNeverOnSelf &= !OnSelf && !cast.IsOn(guid);
    }

    /// <summary>The spell which casts it when it ends, with <see cref="DeathSpellReason.EndOfSpell"/>.</summary>
    public uint? EndOf { get; internal set; }

    /// <summary>Of a spell which all of the dead cast before which had this one, and none of the others.</summary>
    /// <param name="deadOfEntry">all of them</param>
    /// <param name="castBy">what each creature cast in its life</param>
    internal uint? FindCause(IReadOnlySet<string> deadOfEntry, IReadOnlyDictionary<string, HashSet<uint>> castBy)
    {
        var others = deadOfEntry.Where(guid => !dead.Contains(guid)).ToList();
        if (!IsAlwaysTriggered || others.Count == 0)
            return null;
        foreach (var before in castBy.GetValueOrDefault(dead.First()) ?? [])
            if (before != spell && dead.All(guid => castBy.TryGetValue(guid, out var own) && own.Contains(before)) &&
                !others.Any(guid => castBy.TryGetValue(guid, out var own) && own.Contains(before)))
                return before;
        return null;
    }

    /// <summary>The aura of somebody else without which it does not come, with <see cref="DeathSpellReason.NeedsAura"/>.</summary>
    public uint? Aura { get; internal set; }

    /// <summary>With fewer deaths without the spell it can be an accident that they had not the aura.</summary>
    private const int MinOthers = 2;

    /// <summary>Of an aura which all had which died with the spell, and nobody else.</summary>
    /// <param name="deaths">all of the entry</param>
    internal uint? FindAura(IReadOnlyList<Dying> deaths)
    {
        HashSet<uint>? always = null;
        var others = new HashSet<uint>();
        var without = 0;
        foreach (var death in deaths)
            if (!death.Casts.Contains(spell))
            {
                without++;
                others.UnionWith(death.Auras);
            }
            else if (always == null)
                always = [.. death.Auras];
            else
                always.IntersectWith(death.Auras);
        if (without < MinOthers || always == null)
            return null;
        always.ExceptWith(others);
        return always.Count > 0 ? always.Min() : null;
    }

    /// <summary>In no other death than that one.</summary>
    internal bool ComesOnlyWith(DeathSpell other) => dead.IsSubsetOf(other.dead);
    internal bool NeverComesWith(DeathSpell other) => !dead.Overlaps(other.dead);

    private const int MostDeaths = 80, FewDeaths = 5, ChanceStep = 5;

    /// <summary>In percent, of a script which does it in as many of the deaths. With a few deaths nobody can tell.</summary>
    public int ChanceIn(int deaths) => deaths < FewDeaths || Deaths * CombatSpell.Always >= deaths * MostDeaths ? CombatSpell.Always
        : Math.Max(ChanceStep, (int)Math.Round((double)CombatSpell.Always * Deaths / deaths / ChanceStep) * ChanceStep);
}

/// <summary>One death.</summary>
/// <param name="Auras">of others, which it had then</param>
/// <param name="Casts">what it cast in this moment</param>
internal readonly record struct Dying(IReadOnlySet<uint> Auras, IReadOnlySet<uint> Casts);

/// <summary>The auras which each creature has, or had until a moment ago.</summary>
internal sealed class DyingWatch
{
    private const long HasIt = long.MaxValue;

    private sealed class Life
    {
        /// <summary>By the spell, until when.</summary>
        public readonly Dictionary<uint, long> Auras = new();
        public readonly List<TimedCast> Casts = new();
    }

    private readonly Dictionary<string, Life> lives = new();
    private readonly List<(uint Entry, long TimeMs, Life Life)> deaths = new();

    private Life LifeOf(string guid) => lives.TryGetValue(guid, out var life) ? life : lives[guid] = new Life();

    public void Add(SniffEvent e, string guid, uint entry)
    {
        switch (e)
        {
            case { Type: SniffEventType.AuraApplied, Spell: { } aura }:
                LifeOf(guid).Auras[aura] = HasIt;
                break;
            // (what it loses with its death it had)
            case { Type: SniffEventType.AuraRemoved, Spell: { } gone } when lives.TryGetValue(guid, out var life) && life.Auras.ContainsKey(gone):
                life.Auras[gone] = e.TimeMs;
                break;
            case { Type: SniffEventType.SpellCast, Spell: { } cast }:
                LifeOf(guid).Casts.Add(new TimedCast(cast, e.TimeMs));
                break;
            case { Type: SniffEventType.Death }:
                deaths.Add((entry, e.TimeMs, LifeOf(guid)));
                break;
            case { Type: SniffEventType.Spawn or SniffEventType.InRange }:
                lives.Remove(guid);
                break;
        }
    }

    /// <param name="nearMs">so close to the death is in its moment</param>
    public ILookup<uint, Dying> Deaths(int nearMs) => deaths.ToLookup(d => d.Entry, d => new Dying(
        d.Life.Auras.Where(a => a.Value >= d.TimeMs - nearMs && !d.Life.Casts.Exists(c => c.Spell == a.Key)).Select(a => a.Key).ToHashSet(),
        d.Life.Casts.Where(c => Math.Abs(c.TimeMs - d.TimeMs) <= nearMs).Select(c => c.Spell).ToHashSet()));
}

/// <summary>What creatures cast only in the moment they die.</summary>
public sealed class DeathSpells : IReadOnlyCollection<DeathSpell>
{
    /// <summary>From the cast to the death which made it.</summary>
    private const int DeathMs = 250;
    private const int NearlyDeathMs = 1000;
    /// <summary>Different creatures which cast the same in their death: it comes from the class of the player.</summary>
    private const int FewCreatures = 3;
    /// <summary>So many times it was no accident.</summary>
    private const int ManyDeaths = 3;
    /// <summary>A fight which began so shortly before: the creature can have cast because of its enemy.</summary>
    private const int OpeningMs = 500;

    public static readonly DeathSpells None = new([]);

    private readonly Dictionary<(uint Entry, uint Spell), DeathSpell> spells;

    private DeathSpells(IEnumerable<DeathSpell> spells) => this.spells = spells.ToDictionary(s => (s.Entry, s.Spell));

    public int Count => spells.Count;
    public IEnumerator<DeathSpell> GetEnumerator() => spells.Values.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Contains(uint entry, uint spell) => spells.ContainsKey((entry, spell));

    /// <returns>null = it is not cast in the moment of the death, or for another reason</returns>
    public DeathSpell? Of(uint entry, uint spell, DeathSpellReason reason) => spells.TryGetValue((entry, spell), out var found) && found.Reason == reason ? found : null;

    public IEnumerable<DeathSpell> Because(DeathSpellReason reason) => spells.Values.Where(s => s.Reason == reason);

    public DeathSpells Where(Func<DeathSpell, bool> condition) => new(spells.Values.Where(condition));

    /// <param name="sniffs">the events of each, in the order of time</param>
    /// <param name="isSuicide">the caster kills itself with the spell</param>
    /// <param name="isForTheDead">the dead can cast the spell</param>
    public static DeathSpells Find(IEnumerable<IReadOnlyList<SniffEvent>> sniffs, Func<uint, bool> isSuicide, Func<uint, bool> isForTheDead)
    {
        var seen = new SeenDeaths(isForTheDead);
        foreach (var events in sniffs)
            seen.Add(events);

        var ofDeaths = seen.Spells.Where(s => s.IsOnlyOfDeaths).ToList();
        // (over 40 times as many scripts of the databases cast on the enemy when the fight begins as when they die, but others can tell it is of the death)
        foreach (var openings in ofDeaths.GroupBy(s => s.Spell).Where(ofSpell => ofSpell.All(s => s.IsAlwaysOpening)).ToList())
            ofDeaths.RemoveAll(s => s.Spell == openings.Key);
        foreach (var bySpell in ofDeaths.GroupBy(s => s.Spell))
        {
            var isOfMany = bySpell.Count() >= FewCreatures;
            foreach (var death in bySpell)
                death.Reason = isOfMany ? DeathSpellReason.OfMany : ReasonOf(death, seen.CountOf(death.Entry));
        }
        FindSuicides(ofDeaths, isSuicide);
        FindOneOfSeveral(ofDeaths, seen, isSuicide);
        FindConditions(ofDeaths, seen);
        return new DeathSpells(ofDeaths);
    }

    /// <summary>It kills itself: the spells which come only with that belong to the same event, and not to a death.</summary>
    private static void FindSuicides(List<DeathSpell> ofDeaths, Func<uint, bool> isSuicide)
    {
        foreach (var suicide in ofDeaths.Where(s => s.Reason != DeathSpellReason.OfMany && isSuicide(s.Spell)).ToList())
            foreach (var death in ofDeaths.Where(s => s.Entry == suicide.Entry && s.ComesOnlyWith(suicide)).ToList())
            {
                death.Reason = DeathSpellReason.KillsCreature;
                // another spell of the event casts them
                if (death.IsAlwaysTriggered && death != suicide)
                    ofDeaths.Remove(death);
            }
    }

    /// <summary>Not every death has it, but the ones which have something in common.</summary>
    private static void FindConditions(List<DeathSpell> ofDeaths, SeenDeaths seen)
    {
        foreach (var death in ofDeaths.Where(s => s is { Reason: DeathSpellReason.Death, IsOneOfSeveral: false }))
            if (death.FindCause(seen.DeadOf(death.Entry), seen.CastBy) is { } cause)
                (death.Reason, death.EndOf) = (DeathSpellReason.EndOfSpell, cause);
            else if (death.Deaths >= ManyDeaths && death.FindAura(seen.DyingsOf(death.Entry)) is { } aura)
                (death.Reason, death.Aura) = (DeathSpellReason.NeedsAura, aura);
    }

    /// <summary>The deaths of all sniffs, and every spell with how close to a death it was cast.</summary>
    /// <param name="isForTheDead">the dead can cast the spell</param>
    private sealed class SeenDeaths(Func<uint, bool> isForTheDead)
    {
        private readonly Dictionary<(uint Entry, uint Spell), DeathSpell> spells = new();
        private readonly Dictionary<uint, int> counts = new();
        private readonly Dictionary<uint, HashSet<string>> dead = new();
        private readonly Dictionary<string, HashSet<uint>> castBy = new();
        private readonly List<ILookup<uint, Dying>> dyings = new();

        public IReadOnlyCollection<DeathSpell> Spells => spells.Values;
        /// <summary>What each creature cast in its life.</summary>
        public IReadOnlyDictionary<string, HashSet<uint>> CastBy => castBy;
        public int CountOf(uint entry) => counts[entry];
        public IReadOnlySet<string> DeadOf(uint entry) => dead[entry];
        public IReadOnlyList<Dying> DyingsOf(uint entry) => dyings.SelectMany(d => d[entry]).ToList();

        /// <param name="events">of one sniff</param>
        public void Add(IReadOnlyList<SniffEvent> events)
        {
            var deaths = events.Where(e => e.Type == SniffEventType.Death && e.Guid != null).ToLookup(e => e.Guid!, e => e.TimeMs);
            var reactions = new Dictionary<string, long>();
            var watch = new DyingWatch();
            foreach (var e in events)
            {
                if (e.Guid is not { } guid || e.Entry is not { } entry || !e.IsOfCreature)
                    continue;
                watch.Add(e, guid, entry);
                switch (e)
                {
                    case { Type: SniffEventType.Death }:
                        counts[entry] = counts.GetValueOrDefault(entry) + 1;
                        SetOf(dead, entry).Add(guid);
                        break;
                    case { Type: SniffEventType.AiReaction or SniffEventType.CombatEnter }:
                        reactions[guid] = e.TimeMs;
                        break;
                    case { Type: SniffEventType.SpellCastStart or SniffEventType.SpellCast, Spell: { } spell }:
                        SetOf(castBy, guid).Add(spell);
                        AddCast(e, guid, SpellOf(entry, spell), deaths[guid], reactions.TryGetValue(guid, out var reaction) ? reaction : null);
                        break;
                }
            }
            dyings.Add(watch.Deaths(DeathMs));
        }

        /// <summary>The creature died at <paramref name="deaths"/>, its last fight began at <paramref name="reaction"/>.</summary>
        private void AddCast(SniffEvent cast, string guid, DeathSpell found, IEnumerable<long> deaths, long? reaction)
        {
            // the dead have no cast bar
            if (cast.CastTimeMs is not > 0 && deaths.Select(time => time - cast.TimeMs).DefaultIfEmpty(long.MaxValue).MinBy(Math.Abs) is >= -DeathMs and <= DeathMs and var untilDeath)
            {
                if (cast.Target != null && cast.Target != guid && cast.TimeMs - reaction is <= OpeningMs and var sinceReaction &&
                    (sinceReaction < Math.Abs(untilDeath) || !isForTheDead(found.Spell)))
                    found.Openings++;
                found.Add(cast, guid, untilDeath);
                return;
            }
            found.Others++;
            if (deaths.Any(time => time - cast.TimeMs is > 0 and <= NearlyDeathMs))
                found.Nearly++;
        }

        private DeathSpell SpellOf(uint entry, uint spell) =>
            spells.TryGetValue((entry, spell), out var found) ? found : spells[(entry, spell)] = new DeathSpell(entry, spell);

        private static HashSet<T> SetOf<TKey, T>(Dictionary<TKey, HashSet<T>> sets, TKey key) where TKey : notnull =>
            sets.TryGetValue(key, out var set) ? set : sets[key] = [];
    }

    /// <summary>In percent of the deaths: the casts can be out of sight.</summary>
    private const int NearlyAll = 85;

    /// <summary>Two spells never come together, but nearly every death has one of them: the death draws one.</summary>
    private static void FindOneOfSeveral(List<DeathSpell> ofDeaths, SeenDeaths seen, Func<uint, bool> isSuicide)
    {
        foreach (var ofEntry in ofDeaths.Where(s => s is { Deaths: > 1, Reason: DeathSpellReason.Death or DeathSpellReason.KillsCreature } && !isSuicide(s.Spell)).GroupBy(s => s.Entry))
        {
            var several = new List<DeathSpell>();
            foreach (var death in ofEntry.OrderByDescending(s => s.Deaths))
                if (several.All(death.NeverComesWith))
                    several.Add(death);
            if (several.Count < 2 || several.Sum(s => s.Deaths) * CombatSpell.Always < seen.CountOf(ofEntry.Key) * NearlyAll)
                continue;
            foreach (var one in several)
                (one.Reason, one.IsOneOfSeveral) = (DeathSpellReason.Death, true);
        }
    }

    private static DeathSpellReason ReasonOf(DeathSpell death, int deathsOfEntry) => death.Deaths > 1 && death.Deaths * 2 >= deathsOfEntry ? DeathSpellReason.Death
        : death.Deaths >= ManyDeaths ? DeathSpellReason.KillsCreature : DeathSpellReason.Unclear;
}
