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
internal sealed partial class FightRecorder(SniffEventCollector sniff, uint? onlyEntry, DeathSpells deathSpells, CombatTalk talk, Dictionary<uint, CombatRecord> records,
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
    private const int CharmEndsMs = 1000;
    /// <summary>From the start of such a cast to the death.</summary>
    private const int LastCastMs = 500;
    /// <summary>The first update of the creature comes about 800 ms after its spawn.</summary>
    private const int AtSpawnMs = 1000;
    /// <summary>What it keeps forever, e.g. to see somebody hidden, is no spell of the fight, also when it comes a little later.</summary>
    private const int KeptAtSpawnMs = 3000;

    /// <summary>What is cast until then comes with the spawn, later ones are of a timer. In milliseconds.</summary>
    public static int TimeOfSpawnSpell(IDbcSpellService spells, uint spell, bool isOnSelf) => isOnSelf && spells.IsEndlessAura(spell) ? KeptAtSpawnMs : AtSpawnMs;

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
            if (TimedStates.IsState(e.Type) && !unit.HasFought && unit.SpawnedAt is { } spawned)
                RecordOf(entry).TimedStates.Add(e, e.TimeMs - spawned);
            // (what fails in the moment in which it starts has begun, too; what another spell casts is told on its own)
            if (e is { Type: SniffEventType.SpellCastStart or SniffEventType.SpellCastFailed, Spell: { } begun and not CombatObserver.SpellDazed, Triggered: not true, WhileControlled: not true } && e.ByPlayer != true)
                RecordOf(entry).BegunCasts.Add(begun, e.Packet);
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
        var objects = fights.Exists(f => f.Lines.Count > 0) ? sniff.ObjectsByGuid() : null;
        foreach (var fight in fights)
        {
            AddAims(fight);
            foreach (var line in fight.Lines)
                if (CalledCreatures.After(line, sniff.Events, objects!) is { } called)
                    fight.Called[line.Packet] = called;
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
        unit.HasFought = true;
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
        if (SceneTrigger.IsHealedUp(e))
            unit.HealedUpAt = e.TimeMs;
        switch (e)
        {
            case { Type: SniffEventType.AuraApplied or SniffEventType.AuraRemoved, Spell: { } aura } when spells.IsCharm(aura):
                unit.CharmedUntil = e.Type == SniffEventType.AuraApplied ? null : e.TimeMs;
                unit.WasCharmed = true;
                break;
            case { Type: SniffEventType.FactionChanged, Id: { } changed } when unit.SpawnedAt is { } spawned && e.TimeMs - spawned <= ReadyMs:
                RecordOf(entry).FactionsAfterSpawn.Add(new FactionAfterSpawn(e.Guid!, changed, (int)(e.TimeMs - spawned), e.Packet));
                break;
            case { Type: SniffEventType.FactionChanged, Id: { } faction } when IsInMiddleOfFight(unit, e) && faction != unit.FirstFaction && !unit.IsCharmed(e.TimeMs):
                unit.Surrender ??= new Surrender(e.Packet, e.Packet, faction, e.Guid!, e.YardsToPlayer, e.TimeMs - unit.HealedUpAt <= SceneBuilder.SameMomentMs ? null : unit.Fight!.LastHealth);
                break;
            case { Type: SniffEventType.UnitFlagsChanged } when SceneTrigger.StopsAttacks(e) && IsInMiddleOfFight(unit, e) && unit.Fight!.Health is [.., { Pct: <= SceneTrigger.BeatenHealth }]:
                unit.Surrender ??= new Surrender(e.Packet, e.Packet, null, e.Guid!, e.YardsToPlayer, unit.Fight.LastHealth);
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

    private static void AddTriggeredPause(Unit unit, CombatRecord record, uint spell, long timeMs)
    {
        if (unit.Fight is not { } fight)
            return;
        if (unit.TriggeredAt.TryGetValue(spell, out var before) && before >= fight.SeenFromMs)
        {
            if (!record.TriggeredPauses.TryGetValue(spell, out var pauses))
                pauses = record.TriggeredPauses[spell] = [];
            pauses.Add((int)(timeMs - before));
        }
        unit.TriggeredAt[spell] = timeMs;
    }

    /// <summary>In which moment the spell was cast.</summary>
    private void CountCast(Unit unit, uint entry, SniffEvent e, uint spell)
    {
        var begunAt = unit.Begun.Remove(spell, out var since) ? since : e.TimeMs;
        var record = RecordOf(entry);
        if (e.Triggered == true)
        {
            record.TriggeredCasts.Add(spell, e.Packet);
            AddTriggeredPause(unit, record, spell, e.TimeMs);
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
        // (at somebody else it is the first strike)
        else if (unit.Fight == null && !unit.IsAtReaction(e) && (e.Target == null || IsOnSelf(e)) && NextFight(e) - e.TimeMs <= SameUpdateMs)
            moments.AtEnter++;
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
        // (killed at once: what it casts then can come from the beginning of the fight as well)
        var isOverAtOnce = end.Type == SniffEventType.Death &&
            (end.TimeMs - unit.ReactedAt <= LastCastMs || RecordOf(entry).Fights.FindLast(f => f.Guid == end.Guid) is { StartMs: { } start } && end.TimeMs - start <= LastCastMs);
        foreach (var (spell, time, _) in unit.LastCasts)
            if (!isOverAtOnce && end.TimeMs - time <= (end.Type == SniffEventType.Death ? LastCastMs : FarewellMs))
                RecordOf(entry).Moments[spell].AtEnd++;
        unit.LastCasts.Clear();
        if (end.Type == SniffEventType.Death)
            RecordOf(entry).Deaths++;
    }

    /// <summary>A shorter one hardly moves the next cast.</summary>
    private const int LeastStunMs = 2000;

    /// <summary>What was due in the meantime comes when the stun is over: that is no pause of a timer.</summary>
    private void FollowStuns(Unit unit, SniffEvent e)
    {
        if (e is { Type: SniffEventType.AuraApplied, Spell: { } stun } && spells.IsStun(stun))
            unit.StunnedSince.TryAdd(stun, e.TimeMs);
        else if (e is { Type: SniffEventType.AuraRemoved, Spell: { } ended } && unit.StunnedSince.Remove(ended, out var since) && e.TimeMs - since >= LeastStunMs)
            unit.Fight?.WentOn.Add(e.TimeMs);
    }

    private void AddEvent(Unit unit, uint entry, SniffEvent e)
    {
        FollowStuns(unit, e);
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
                if (fight == null || !SpellLines.IsForAll(e) || e.Text == CombatTalk.FleeText || talk.IsAnswer(e))
                    break;
                fight.Lines.Add(e);
                if (e.Target is { } target && target != e.Guid && entryOf.GetValueOrDefault(target) is > 0 and var listener)
                    fight.Listeners[e.Packet] = listener;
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
                unit.HasFought = false;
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
        // (some come with two packets)
        if (e.TimeMs - unit.SpawnedAt <= AtSpawnMs && unit.AurasOfSpawn.Add((aura, unit.SpawnedAt)))
            record.SpawnAuras.Add(aura, e.Packet);
        if (e.DurationMs != null)
            return;
        if (unit.Fight == null && e.TimeMs - unit.SeenSince <= SameUpdateMs)
            record.AurasInPeace.Add(aura, e.Packet);
        if (unit.Fight != null && !spells.HasEnd(aura))
            unit.AurasOfFight[aura] = e.TimeMs;
    }

    /// <summary>In percent: a single hit leaves more.</summary>
    private const float HurtByFirstHit = 75;

    private void SeeEnemy(Unit unit, uint entry, SniffEvent e)
    {
        // (the client was not told that the last fight was over)
        if (unit.Fight != null && !(e.TimeMs - unit.ReactedAt <= SameUpdateMs))
            foreach (var cast in unit.LastCasts)
                if (cast.IsOnSelf && e.TimeMs - cast.TimeMs <= SameUpdateMs)
                    RecordOf(entry).Moments[cast.Spell].AtEnter++;
        unit.ReactedAt = e.TimeMs;
        if (unit.Fight != null && e.TimeMs - unit.WentOnAt <= OpeningMs)
            Begin(unit, entry, e, e.TimeMs);
        if (unit.Fight is not { } fight)
        {
            unit.AddToOpening(e);
            return;
        }
        // (who lost so much health already fought before, and only turns to another enemy)
        if (fight is { HasReacted: false, StartMs: { } flagged, Casts.Count: 0 } && e.HealthPct is not < HurtByFirstHit)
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
        if (e.Type == SniffEventType.Death && !unit.HasFought && unit.SpawnedAt is { } spawned)
            RecordOf(entry).QuietDeaths.Add((int)(e.TimeMs - spawned), e.Packet);
        unit.LastFight = e.Type == SniffEventType.CombatExit ? unit.Fight : null;
        if (unit.LastFight != null)
        {
            unit.FoughtUntil = e.TimeMs;
            CountCastsAtExit(unit, entry, e.TimeMs);
        }
        unit.Fight = null;
        unit.Opening.Clear();
    }

    private void CountCastsAtExit(Unit unit, uint entry, long timeMs)
    {
        foreach (var cast in unit.LastCasts)
            if (cast.IsOnSelf && timeMs - cast.TimeMs <= SameUpdateMs && RecordOf(entry).Moments.TryGetValue(cast.Spell, out var moments))
                moments.AtExit++;
    }
}
