using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Finds the fights of the creatures of one sniff, and what they do in the moments around them.</summary>
/// <param name="sniff">the events</param>
/// <param name="onlyEntry">null = all creatures</param>
/// <param name="deathSpells">they are no part of the fights</param>
/// <param name="talk">gets all events, too</param>
/// <param name="records">of the entries, new ones are added</param>
/// <param name="database">tells which targets are creatures</param>
/// <param name="spells">how fast their missiles are</param>
internal sealed class FightRecorder(SniffEventCollector sniff, uint? onlyEntry, DeathSpells deathSpells, CombatTalk talk, Dictionary<uint, CombatRecord> records,
    ICachedDatabaseProvider database, IDbcSpellService spells)
{
    /// <summary>Two casts so close are one, on many targets, or a pulse.</summary>
    private const int SameCastMs = 500;
    /// <summary>The events of a script which are due run in one update of the creature.</summary>
    public const int SameUpdateMs = 10;
    /// <summary>An interrupted cast begins again that soon, when the creature may cast again.</summary>
    private const int RestartMs = 8000;
    /// <summary>A cast can begin the fight.</summary>
    private const int OpensFightMs = 5000;
    /// <summary>What it does so long before the client is told that it fights belongs to the fight.</summary>
    public const int OpeningMs = 500;
    /// <summary>What it does so soon after a fight belongs to its end, also when the next one begins with it.</summary>
    private const int AfterFightMs = 2000;
    /// <summary>A fight which begins again that soon went on: for a moment there was no enemy. But who sees its enemy as a new one began a new fight, with new timers.</summary>
    private const int SameFightMs = 3000;
    /// <summary>What it does so soon after a player chose an option is the answer to it, and not of the fight which begins with it.</summary>
    private const int AnswerMs = 1000;
    /// <summary>From the start of such a cast to the despawn.</summary>
    public const int FarewellMs = 5000;
    /// <summary>From the start of such a cast to the death.</summary>
    private const int LastCastMs = 500;
    /// <summary>The first update of the creature comes about 800 ms after its spawn.</summary>
    private const int AtSpawnMs = 1000;
    /// <summary>What it keeps forever, e.g. to see somebody hidden, is no spell of the fight, also when it comes a little later.</summary>
    private const int KeptAtSpawnMs = 3000;

    /// <summary>What is cast until then comes with the spawn, later ones are of a timer. In milliseconds.</summary>
    public static int TimeOfSpawnSpell(IDbcSpellService spells, uint spell, bool isOnSelf) => isOnSelf && spells.IsEndlessAura(spell) ? KeptAtSpawnMs : AtSpawnMs;

    private readonly record struct LastCast(uint Spell, long TimeMs, bool IsOnSelf);

    /// <summary>What has to be known about a creature to understand its next event.</summary>
    private sealed class Unit(uint entry)
    {
        public uint Entry => entry;
        public Fight? Fight;
        /// <summary>It can go on.</summary>
        public Fight? LastFight;
        public long? FoughtUntil;
        /// <summary>When its last fight went on after a short break.</summary>
        public long? WentOnAt;
        public long? SpawnedAt;
        /// <summary>Since then the player sees it: what it began before is not known. null = it was seen since its spawn, or since the beginning of the sniff.</summary>
        public long? SeenSince;
        /// <summary>When a player chose an option of its gossip.</summary>
        public long? AnsweredAt;
        /// <summary>When it said something the last time.</summary>
        public long? SpokeAt;
        /// <summary>When it saw an enemy the last time.</summary>
        public long? ReactedAt;
        /// <summary>When a script changed what it is the last time.</summary>
        public long? ChangedAt;
        /// <summary>The one before the first change, null = it did not change yet.</summary>
        public uint? FirstFaction;
        public FightEnablers.Pending Changes { get; } = new();
        public AurasUntilFight.Pending Auras { get; } = new();
        /// <summary>When it got the auras without an end in the current fight, by the spell.</summary>
        public Dictionary<uint, long> AurasOfFight { get; } = new();
        /// <summary>It changed its faction in a fight, or could not be attacked any more.</summary>
        public Surrender? Surrender;
        /// <summary>The casts with a cast bar in the fight which are not done yet.</summary>
        public Dictionary<uint, long> Started { get; } = new();
        /// <summary>When it began the casts which are not done yet, in fights and outside of them.</summary>
        public Dictionary<uint, long> Begun { get; } = new();
        /// <summary>What it cast lately: some of it can be the end.</summary>
        public List<LastCast> LastCasts { get; } = new();
        /// <summary>When it saw an enemy and what it cast outside of fights: the last of it can begin the next fight.</summary>
        public List<SniffEvent> Opening { get; } = new();

        public bool IsAtReaction(SniffEvent e) => e.Type is SniffEventType.SpellCastStart or SniffEventType.SpellCast && e.TimeMs - ReactedAt <= SameUpdateMs;

        public void AddToOpening(SniffEvent e)
        {
            if (Opening.Count > 0 && e.TimeMs - Opening[^1].TimeMs > OpeningMs)
                Opening.Clear();
            Opening.Add(e);
        }

        /// <summary>What belongs to the fight: it begins when the creature sees the enemy, or with a cast on somebody.</summary>
        public List<SniffEvent> TakeOpening(long fightMs)
        {
            var first = Opening.FindIndex(e => fightMs - e.TimeMs <= OpeningMs && (e.Type == SniffEventType.AiReaction || IsCastOnOther(e) || fightMs - e.TimeMs <= SameUpdateMs));
            var taken = first == -1 ? [] : Opening.GetRange(first, Opening.Count - first);
            Opening.Clear();
            return taken;
        }
    }

    private readonly Dictionary<string, uint> entryOf = sniff.Objects.GroupBy(o => o.Value.Guid).ToDictionary(o => o.Key, o => o.First().Key.Entry);
    private readonly Dictionary<string, Unit> units = new();
    private readonly List<Fight> fights = new();
    private readonly ILookup<string, long> fightsOf = sniff.Events.Where(e => e is { Type: SniffEventType.CombatEnter, Guid: not null }).ToLookup(e => e.Guid!, e => e.TimeMs);
    private readonly List<long> deaths = sniff.Events.Where(e => e.Type == SniffEventType.Death).Select(e => e.TimeMs).ToList();

    private CombatRecord RecordOf(uint entry) => records.TryGetValue(entry, out var record) ? record : records[entry] = new CombatRecord { Entry = entry };

    public void Run()
    {
        var hits = new SpellHitObserver(sniff.ObjectsByGuid(), entry => onlyEntry == null || entry == onlyEntry ? RecordOf(entry).Hits : null, spells, withPlayers: false);
        foreach (var e in sniff.Events)
        {
            hits.Add(e);
            talk.AddItem(e);
            if (e.Guid == null || e.Entry is not { } entry || !e.IsOfCreature)
                continue;
            // (the lines of the others tell what a line is for)
            talk.Add(e);
            if (onlyEntry.HasValue && entry != onlyEntry)
                continue;
            if (!units.TryGetValue(e.Guid, out var unit))
                unit = units[e.Guid] = new Unit(entry);
            FollowFight(unit, entry, e);
            FollowSurrender(unit, entry, e);
            if (e.Type is SniffEventType.CombatEnter or SniffEventType.UnitFlagsChanged or SniffEventType.FactionChanged)
                RecordOf(entry).Enablers.Add(unit.Changes, e);
            if (e.Type is SniffEventType.AuraApplied or SniffEventType.AuraRemoved or SniffEventType.AiReaction or SniffEventType.CombatEnter)
                RecordOf(entry).AurasUntilFight.Add(unit.Auras, e, spells);
            if (e is { Type: SniffEventType.SpellCastStart, Spell: { } beginning })
                unit.Begun[beginning] = e.TimeMs;
            else if (e is { Type: SniffEventType.SpellCast, Spell: { } done })
                CountCast(unit, entry, e, done);
            else if (e.Type is SniffEventType.Despawn or SniffEventType.Death)
                CountLastCasts(unit, entry, e);
            AddEvent(unit, entry, e);
        }
        foreach (var unit in units.Values)
            if (unit.Surrender is { } gaveUp)
                RecordOf(unit.Entry).Surrenders.Add(gaveUp);
        foreach (var fight in fights)
        {
            AddAims(fight);
            KeepRealBreaks(fight);
            // (whom it attacks in the fight, too, is an enemy)
            foreach (var cast in fight.OnBystanders)
                if (!fight.Casts.Exists(c => c.Target == cast.Target && c.Packet > cast.FightPacket))
                    RecordOf(cast.Caster).CastsOnBystanders.Add(cast.Spell, cast.Packet);
        }
    }

    private Fight Begin(Unit unit, uint entry, SniffEvent e, long? start)
    {
        var record = RecordOf(entry);
        unit.Started.Clear();
        unit.AurasOfFight.Clear();
        record.Units.Add(e.Guid!);
        var fight = unit.Fight = new Fight { Guid = e.Guid!, FirstPacket = e.Packet, StartMs = start, SeenFromMs = start ?? e.TimeMs, EndMs = e.TimeMs,
            DeathsInSniff = deaths, Mode = sniff.ModeOf(e) };
        record.Fights.Add(fight);
        fights.Add(fight);
        return fight;
    }

    private void FollowFight(Unit unit, uint entry, SniffEvent e)
    {
        if (unit.Fight is { } fight)
        {
            fight.EndMs = e.TimeMs;
            fight.EndsWithDespawn = e.Type == SniffEventType.Despawn;
            if (e.HealthPct is > 0 and var health && (fight.Health.Count == 0 || health < fight.Health[^1].Pct))
                fight.Health.Add(new FightHealth(e.TimeMs, health));
        }
        else if (e.InCombat == true)
            Begin(unit, entry, e, null);
    }

    private void FollowSurrender(Unit unit, uint entry, SniffEvent e)
    {
        if (e.Type == SniffEventType.FactionChanged)
            unit.FirstFaction ??= (uint?)e.OldValue;
        switch (e)
        {
            case { Type: SniffEventType.FactionChanged, Id: { } changed } when unit.SpawnedAt is { } spawned && e.TimeMs - spawned <= ReadyMs:
                RecordOf(entry).FactionsAfterSpawn.Add(new FactionAfterSpawn(e.Guid!, changed, (int)(e.TimeMs - spawned), e.Packet));
                break;
            case { Type: SniffEventType.FactionChanged, Id: { } faction } when IsInMiddleOfFight(unit, e) && faction != unit.FirstFaction:
                unit.Surrender ??= new Surrender(e.Packet, e.Packet, faction, e.Guid!);
                break;
            case { Type: SniffEventType.UnitFlagsChanged } when SceneTrigger.StopsAttacks(e) && IsInMiddleOfFight(unit, e) && unit.Fight!.Health is [.., { Pct: <= SceneTrigger.BeatenHealth }]:
                unit.Surrender ??= new Surrender(e.Packet, e.Packet, null, e.Guid!);
                break;
            case { Type: SniffEventType.FactionChanged, Id: { } fighting } when unit.Fight is { StartMs: { } start } && e.TimeMs - start <= OpeningMs:
                RecordOf(entry).FactionsOfFights.Add(fighting);
                break;
            // (it was only for a moment, e.g. for the next phase of the fight)
            case { Type: SniffEventType.UnitFlagsChanged } when unit.Surrender is { Faction: null } && !SceneTrigger.IsAttackImpossible(e):
                unit.Surrender = null;
                break;
            case { Type: SniffEventType.Death }:
                unit.Surrender = null;
                break;
            case { Type: SniffEventType.Despawn } when unit.Surrender is { } gaveUp:
                RecordOf(entry).Surrenders.Add(gaveUp with { LastPacket = e.Packet });
                unit.Surrender = null;
                break;
        }
    }

    private void AddChannel(uint entry, SniffEvent e)
    {
        if (e is { Channels: { } channelling, InCombat: not true })
            RecordOf(entry).ChannelsInPeace.Add(channelling.Spell);
    }

    /// <summary>What a creature becomes when it spawns it is by then.</summary>
    private const int ReadyMs = 3000;

    private static bool IsInMiddleOfFight(Unit unit, SniffEvent e) => unit.Fight is { StartMs: { } start } && e.TimeMs - start > OpeningMs;

    /// <summary>In which moment the spell was cast.</summary>
    private void CountCast(Unit unit, uint entry, SniffEvent e, uint spell)
    {
        var begunAt = unit.Begun.Remove(spell, out var since) ? since : e.TimeMs;
        var record = RecordOf(entry);
        if (e.Triggered == true)
        {
            record.TriggeredCasts.Add(spell, e.Packet);
            if (e.TriggeredBy is { } cause)
                record.Causes[spell] = cause;
            return;
        }
        if (e.ByPlayer == true)
        {
            record.CastByPlayer.Add(spell);
            return;
        }
        if (e.WhileControlled == true)
        {
            record.CastWhileControlled.Add(spell, e.Packet);
            return;
        }
        record.AllCasts.Add(spell, e.Packet);
        record.Hits.AddCast(e.Guid!, spell, e.TimeMs);
        if (!record.Moments.TryGetValue(spell, out var moments))
            moments = record.Moments[spell] = new CastMoments();
        moments.All++;
        if (begunAt - unit.SpokeAt is <= SoonAfterLineMs and var sinceLine)
            moments.SinceLine.Add((int)Math.Max(0, sinceLine)); // (it can speak while it casts)
        if (unit.Fight == null && !unit.IsAtReaction(e) && (e.TimeMs - unit.FoughtUntil <= AfterFightMs && IsOnSelf(e) || !IsRightBeforeFight(e)))
            moments.InPeace++;
        if (unit.Fight == null && !unit.IsAtReaction(e) && IsOnSelf(e) && NextFight(e) - e.TimeMs is >= OpeningMs and <= OpensFightMs)
            moments.BeforeFight++;
        if (begunAt - unit.SpawnedAt <= TimeOfSpawnSpell(spells, spell, IsOnSelf(e)))
            moments.AtSpawn++;
        if (IsOnSelf(e))
            moments.OnSelf++;
        if (unit.Surrender != null)
            moments.AfterSurrender++;
        if (IsOnSelf(e) && e.TimeMs - unit.ChangedAt <= SameUpdateMs)
            moments.WithChange++;
        unit.LastCasts.RemoveAll(c => e.TimeMs - c.TimeMs > FarewellMs);
        unit.LastCasts.Add(new LastCast(spell, e.TimeMs, IsOnSelf(e)));
    }

    private const int SoonAfterLineMs = 5000;

    private bool IsRightBeforeFight(SniffEvent e) => NextFight(e) - e.TimeMs <= OpensFightMs;

    /// <returns>when the next fight begins, null = there is none</returns>
    private long? NextFight(SniffEvent e)
    {
        foreach (var start in fightsOf[e.Guid!])
            if (start >= e.TimeMs)
                return start;
        return null;
    }

    private void CountLastCasts(Unit unit, uint entry, SniffEvent end)
    {
        foreach (var (spell, time, _) in unit.LastCasts)
            if (end.TimeMs - time <= (end.Type == SniffEventType.Death ? LastCastMs : FarewellMs))
                RecordOf(entry).Moments[spell].AtEnd++;
        unit.LastCasts.Clear();
        if (end.Type == SniffEventType.Death)
            RecordOf(entry).Deaths++;
    }

    private void AddEvent(Unit unit, uint entry, SniffEvent e)
    {
        var fight = unit.Fight;
        if (e.Type == SniffEventType.Chat)
            unit.SpokeAt = e.TimeMs;
        switch (e.Type)
        {
            case SniffEventType.Chat when e.UnclearText != null:
                var record = RecordOf(entry);
                if (record.UnclearLines++ == 0)
                    record.FirstUnclearLine = e.Packet;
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
                AddAura(unit, RecordOf(entry), aura, e);
                break;
            case SniffEventType.AuraRemoved when e.Spell is { } removed && unit.AurasOfFight.Remove(removed, out var since) && fight != null && e.TimeMs - since >= MinBreakMs:
                fight.Breaks.Add(new FightBreak(removed, since, e.TimeMs));
                break;
            case SniffEventType.Spawn:
                unit.SpawnedAt = e.TimeMs;
                unit.SeenSince = null;
                AddChannel(entry, e);
                break;
            case SniffEventType.InRange:
                unit.SeenSince = e.TimeMs;
                AddChannel(entry, e);
                break;
            case SniffEventType.AiReaction:
                SeeEnemy(unit, entry, e);
                break;
            case SniffEventType.CombatEnter:
                EnterCombat(unit, entry, e);
                break;
            case SniffEventType.CombatExit or SniffEventType.Death or SniffEventType.Despawn or SniffEventType.OutOfRange:
                LeaveCombat(unit, entry, e);
                break;
            // (a cast can fail in the moment in which it starts, e.g. when the creature dies)
            case SniffEventType.SpellCastStart or SniffEventType.SpellCast or SniffEventType.SpellCastFailed:
                if (fight != null)
                    AddToFight(unit, fight, entry, e);
                else if (!(e.TimeMs - unit.AnsweredAt <= AnswerMs))
                    unit.AddToOpening(e);
                break;
            case SniffEventType.GossipSelect:
                unit.AnsweredAt = e.TimeMs;
                break;
            case SniffEventType.FactionChanged or SniffEventType.VehicleExit:
                foreach (var cast in unit.LastCasts)
                    if (cast.IsOnSelf && e.TimeMs - cast.TimeMs <= SameUpdateMs && !(cast.TimeMs - unit.ChangedAt <= SameUpdateMs))
                        RecordOf(entry).Moments[cast.Spell].WithChange++;
                unit.ChangedAt = e.TimeMs;
                break;
        }
    }

    private void AddAura(Unit unit, CombatRecord record, uint aura, SniffEvent e)
    {
        record.Auras.Add(aura);
        if (e.Target != null && e.Target != e.Guid)
            return;
        if (e.TimeMs - unit.SpawnedAt <= AtSpawnMs)
            record.SpawnAuras.Add(aura, e.Packet);
        if (e.DurationMs != null)
            return;
        if (unit.Fight == null && e.TimeMs - unit.SeenSince <= SameUpdateMs)
            record.AurasInPeace.Add(aura, e.Packet);
        if (unit.Fight != null && !spells.HasEnd(aura))
            unit.AurasOfFight[aura] = e.TimeMs;
    }

    private void SeeEnemy(Unit unit, uint entry, SniffEvent e)
    {
        unit.ReactedAt = e.TimeMs;
        if (unit.Fight != null && e.TimeMs - unit.WentOnAt <= OpeningMs)
            Begin(unit, entry, e, e.TimeMs);
        if (unit.Fight is not { } fight)
        {
            unit.AddToOpening(e);
            return;
        }
        if (fight is { HasReacted: false, StartMs: { } flagged, Casts.Count: 0 })
            (fight.StartMs, fight.FlaggedMs) = (e.TimeMs, flagged); // the aggro comes only now
        else
            fight.Reactions.Add(e.TimeMs);
        fight.HasReacted = true;
    }

    private void EnterCombat(Unit unit, uint entry, SniffEvent e)
    {
        var opening = unit.TakeOpening(e.TimeMs);
        var goesOn = unit.LastFight != null && e.TimeMs - unit.FoughtUntil <= SameFightMs && !(unit.ReactedAt >= unit.FoughtUntil);
        var fight = goesOn ? unit.Fight = unit.LastFight! : Begin(unit, entry, e, opening.Count > 0 ? opening[0].TimeMs : e.TimeMs);
        unit.WentOnAt = goesOn ? e.TimeMs : null;
        if (goesOn)
            fight.WentOn.Add(e.TimeMs);
        unit.LastFight = null;
        fight.HasReacted |= opening.Any(o => o.Type == SniffEventType.AiReaction);
        foreach (var cast in opening)
        {
            // (who saw an enemy already casts because of it)
            if (BystanderOf(cast) is { } bystander && !(cast.TimeMs - unit.ReactedAt is >= 0 and <= OpensFightMs))
                fight.OnBystanders.Add(new BystanderCast(entry, cast.Spell!.Value, cast.Packet, bystander, e.Packet));
            AddToFight(unit, fight, entry, cast);
        }
    }

    private void LeaveCombat(Unit unit, uint entry, SniffEvent e)
    {
        // killed at once: the client was never told that it fights
        if (e.Type == SniffEventType.Death && unit.Fight == null && unit.TakeOpening(e.TimeMs) is { Count: > 0 } opening && (opening.Any(IsCastOnOther) || opening.Any(unit.IsAtReaction)))
        {
            var fight = Begin(unit, entry, e, opening[0].TimeMs);
            foreach (var cast in opening)
                AddToFight(unit, fight, entry, cast);
        }
        unit.LastFight = e.Type == SniffEventType.CombatExit ? unit.Fight : null;
        if (unit.LastFight is { } left)
        {
            unit.FoughtUntil = e.TimeMs;
            CountCastsAtExit(left, entry, e.TimeMs);
        }
        unit.Fight = null;
        unit.Opening.Clear();
    }

    private void CountCastsAtExit(Fight fight, uint entry, long timeMs)
    {
        for (int i = fight.Casts.Count - 1; i >= 0 && timeMs - fight.Casts[i].TimeMs <= SameUpdateMs; --i)
            if (fight.Casts[i].OnSelf && RecordOf(entry).Moments.TryGetValue(fight.Casts[i].Spell, out var moments))
                moments.AtExit++;
    }

    /// <summary>An aura or another spell casts them too, a script must not.</summary>
    private void AddToFight(Unit unit, Fight fight, uint entry, SniffEvent e)
    {
        if (e is not { Spell: { } spell and not CombatObserver.SpellDazed } || e.ByPlayer == true || e.WhileControlled == true)
            return;
        if (deathSpells.Contains(entry, spell))
        {
            // (the creatures among the targets are known then)
            if (TargetOf(RecordOf(entry), e, spell) is { Guid: { } target, IsSelf: false } && sniff.Melee.VictimAt(e.Guid!, e.TimeMs) == target)
                RecordOf(entry).DeathSpellsOnEnemy.Add(spell);
            return;
        }
        if (e.Triggered == true)
        {
            // only the end of the cast tells it
            if (e.Type == SniffEventType.SpellCast && unit.Started.Remove(spell) && fight.Casts.FindLastIndex(c => c.Spell == spell) is >= 0 and var wrong)
                fight.Casts.RemoveAt(wrong);
            return;
        }
        // a cast with a cast bar comes twice, at its start and when it is done. So does one which waits for the next swing
        if (e.Type == SniffEventType.SpellCast)
        {
            if (!unit.Started.Remove(spell))
                AddCast(RecordOf(entry), fight, e, spell, StartOf(unit, fight, e, spell));
            else if (fight.Casts.FindLastIndex(c => c.Spell == spell) is >= 0 and var index)
                fight.Casts[index] = WithEnd(RecordOf(entry), fight.Casts[index], e, spell);
            return;
        }
        // it is started again when it was interrupted, or when the swing it waits for doesn't come
        if (unit.Started.TryGetValue(spell, out var before) && (e.CastTimeMs == 0 || e.TimeMs - before <= RestartMs))
            return;
        unit.Started[spell] = e.TimeMs;
        AddCast(RecordOf(entry), fight, e, spell, e.TimeMs);
    }

    /// <summary>Shorter ones are e.g. a stun.</summary>
    private const int MinBreakMs = 8000;
    /// <summary>The last swing can hit after the start of the break.</summary>
    private const int SwingMs = 500;

    /// <summary>The client data has much more for some spells, which means something else.</summary>
    private const int LongestBarMs = 10000;

    /// <summary>When a cast began whose end was seen: before the player came close enough to see it, or before the fight.</summary>
    private long StartOf(Unit unit, Fight fight, SniffEvent end, uint spell) =>
        spells.CastTimeOf(spell) is > 0 and <= LongestBarMs and var bar && (end.TimeMs - unit.SeenSince <= bar + SameUpdateMs || end.TimeMs - fight.StartMs <= bar + SameUpdateMs) ? end.TimeMs - bar : end.TimeMs;

    /// <summary>With its shield it can go on to fight.</summary>
    private bool AttacksIn(FightBreak pause, Fight fight) =>
        fight.Casts.Exists(c => !c.OnSelf && c.TimeMs > pause.FromMs + SameUpdateMs && c.TimeMs < pause.ToMs - SameUpdateMs) ||
        sniff.Melee.FirstVictimOf(fight.Guid, pause.FromMs + SwingMs, pause.ToMs - SameUpdateMs) != null;

    /// <summary>One break can have several auras.</summary>
    private void KeepRealBreaks(Fight fight)
    {
        if (fight.Breaks.Count == 0)
            return;
        // (what it does several times is one of its spells)
        var repeated = fight.Breaks.CountBy(pause => pause.Spell).Where(p => p.Value > 1).Select(p => p.Key).ToHashSet();
        fight.Breaks.RemoveAll(pause => repeated.Contains(pause.Spell) || AttacksIn(pause, fight));
        FightBreak[] all = [.. fight.Breaks];
        fight.Breaks.RemoveAll(pause => Array.Exists(all, other => other != pause && other.FromMs <= pause.ToMs && pause.FromMs <= other.ToMs &&
                                                                     (other.LengthMs, other.Spell).CompareTo((pause.LengthMs, pause.Spell)) > 0));
    }

    private void AddAims(Fight fight)
    {
        for (int i = 0; i < fight.Casts.Count; ++i)
            if (fight.Casts[i] is { OnSelf: false, Target: { } target, TimeMs: var time } cast && sniff.Melee.VictimAt(fight.Guid, time) is { } victim)
                fight.Casts[i] = cast with { Aim = target != victim ? CastAim.SomebodyElse : sniff.Melee.HasSeveralEnemies(fight.Guid, time) ? CastAim.VictimOfSeveral : CastAim.Victim };
    }

    /// <summary>What hits the caster, too, is no attack.</summary>
    private static bool IsCastOnOther(SniffEvent e) => e.Type is SniffEventType.SpellCastStart or SniffEventType.SpellCast && !IsOnSelf(e) && e.Targets?.Contains(e.Guid!) != true;

    /// <summary>It is cast on a creature which nobody saw fighting with the caster: the fight can just happen to begin then.</summary>
    /// <returns>its guid, null = it is for somebody else</returns>
    private string? BystanderOf(SniffEvent e) => e.Type is SniffEventType.SpellCastStart or SniffEventType.SpellCast && e.Spell != null && IsCastOnOther(e) &&
        (e.Target ?? (e.Targets is [var only] ? only : null)) is { } target && IsCreature(target) && !sniff.Melee.HasFoughtWith(e.Guid!, target) ? target : null;

    private static bool IsOnSelf(SniffEvent cast) => cast.Target == null ? cast.Targets is not { Count: > 0 } targets || targets is [var only] && only == cast.Guid : cast.Target == cast.Guid;

    private void AddCast(CombatRecord record, Fight fight, SniffEvent e, uint spell, long startMs)
    {
        for (int i = fight.Casts.Count - 1; i >= 0 && e.TimeMs - fight.Casts[i].TimeMs < SameCastMs; --i)
            if (fight.Casts[i] is var before && before.Spell == spell)
            {
                // (more targets of one cast come without a start of their own)
                if (e.TimeMs - before.TimeMs <= SameUpdateMs && before.HasStart && e.Type == SniffEventType.SpellCastStart)
                    fight.Casts[i] = before with { IsTwice = true };
                return;
            }
        var target = TargetOf(record, e, spell);
        fight.Casts.Add(new FightCast(spell, startMs, e.Packet, e.HealthPct, target.IsSelf, e.Type != SniffEventType.SpellCast, target.Guid, target.IsCreature,
            e.CastTimeMs > 0, e.HitNobody == true, HasNoTarget: IsWithoutTarget(e), TargetHealthPct: e.TargetHealthPct));
    }

    /// <summary>Only the end of a cast tells it.</summary>
    private static bool IsWithoutTarget(SniffEvent e) => e is { Type: SniffEventType.SpellCast, Target: null, Targets: not { Count: > 0 }, Position: null };

    /// <summary>With old clients only the end of a cast tells whom it hits.</summary>
    private FightCast WithEnd(CombatRecord record, FightCast cast, SniffEvent end, uint spell)
    {
        cast = cast with { HitNobody = cast.HitNobody || end.HitNobody == true, HasNoTarget = cast.Target == null && !cast.OnSelf && IsWithoutTarget(end) };
        if (cast.Target != null || cast.OnSelf)
            return cast;
        var target = TargetOf(record, end, spell);
        return cast with { OnSelf = target.IsSelf, Target = target.Guid, OnCreature = target.IsCreature, TargetHealthPct = end.TargetHealthPct };
    }

    /// <summary>The guid is null when there is none, or several.</summary>
    private readonly record struct CastTarget(string? Guid, bool IsSelf, bool IsCreature);

    /// <summary>The creatures among the targets are added to the record.</summary>
    private CastTarget TargetOf(CombatRecord record, SniffEvent e, uint spell)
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
    }

    private bool IsCreature(string guid) => entryOf.TryGetValue(guid, out var entry) && database.GetCachedCreatureTemplate(entry) != null;
}
