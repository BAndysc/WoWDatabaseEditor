using System;
using System.Collections.Generic;
using WDE.Common.Database;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <content>Casts and auras.</content>
public unsafe partial class SniffEventCollector
{
    /// <summary>The auras a unit has when it comes in sight are sent right after it.</summary>
    private const int InitialAurasMs = 500;

    /// <summary>The kind of a button tells its slot, and has flags above that.</summary>
    private const uint FirstSpellButton = 8, ButtonKindMask = 0x3F;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPetSpells packet)
    {
        if (!packet.Pet.IsEmpty() && packet.Pet.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle)
        {
            var info = GetObject(packet.Pet, basePacket);
            foreach (ref readonly var button in packet.Buttons.AsSpan())
                if (button.Spell != 0 && (button.Kind & ButtonKindMask) is >= FirstSpellButton and var kind && new SniffBarSpell((int)(kind - FirstSpellButton), button.Spell) { Packet = basePacket.Number } is var spell
                    && !info.BarSpells.Contains(spell))
                    info.BarSpells.Add(spell);
        }
        return base.Process(in basePacket, in packet);
    }

    private void AuraApplied(PacketBase basePacket, UniversalGuid unit, in PacketAuraUpdateEntry update)
    {
        var e = Add(basePacket, SniffEventType.AuraApplied, unit);
        e.Spell = update.Spell;
        uint? duration = update.MaxDuration is { } max && max > 0 ? (uint)max : update.Duration is { } left && left > 0 ? (uint)left : null;
        e.DurationMs = duration;
        UniversalGuid? caster = update.CasterUnit != null && !update.CasterUnit->IsEmpty() ? *update.CasterUnit : null;
        if (caster.HasValue)
            e.Target = Guid(caster.Value);

        var info = GetObject(unit, basePacket);
        if (info.State is { } state && !duration.HasValue && (caster == null || caster.Value.Equals(unit)) &&
            basePacket.Time.ToDateTime() - state.Time <= TimeSpan.FromMilliseconds(InitialAurasMs) && !state.Auras.Contains(update.Spell))
            state.Auras.Add(update.Spell);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketAuraUpdateAll packet)
    {
        foreach (ref readonly var update in packet.Updates.AsSpan())
            if (!update.Remove)
                AuraApplied(basePacket, packet.Unit, in update);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketAuraUpdate packet)
    {
        foreach (ref readonly var update in packet.Updates.AsSpan())
        {
            if (update.Remove)
            {
                var spellId = auraSlotTracker.GetSpellForAuraSlot(packet.Unit, update.Slot);
                if (spellId.HasValue)
                    Add(basePacket, SniffEventType.AuraRemoved, packet.Unit).Spell = spellId.Value;
            }
            else
                AuraApplied(basePacket, packet.Unit, in update);
        }
        return base.Process(in basePacket, in packet);
    }

    private readonly HashSet<CastWithBar> castsWithBar = new();

    /// <param name="Id">of the cast. Old clients have none: the caster, which casts one spell at a time</param>
    /// <param name="Spell">that it casts</param>
    private readonly record struct CastWithBar(UniversalGuid Id, uint Spell)
    {
        public static CastWithBar Of(PacketSpellData* data) => new(data->IdKindCase == PacketSpellData.IdKindOneofCase.CastGuid ? data->CastGuid : data->Caster, data->Spell);
    }

    /// <summary>The server sets these for casts which an aura or another spell made.</summary>
    private const uint TriggeredCastFlags = 0x1 | 0x4;

    private void AddChange(PacketBase basePacket, SniffEventType type, UniversalGuid guid, long value, long? before)
    {
        var e = AddWithDistance(basePacket, type, guid);
        // (who gives up does it because of its health)
        if (IsInCombat(guid) == true)
            e.HealthPct = HealthOf(guid);
        e.Id = (uint)value;
        e.OldValue = before;
    }

    private bool? IsInCombat(UniversalGuid guid) => (updateObjectFollower.GetIntOrDefault(guid, UpdateFields.UnitFlags, 0) & (long)GameDefines.UnitFlags.InCombat) != 0 ? true : null;

    /// <summary>What anybody cast until now.</summary>
    private readonly HashSet<uint> castSpells = new();

    /// <summary>A spell which the client never sees does not count: the server alone knows it, so a script has to cast the visible one.
    /// Nor does the one which summoned the caster: what it does when it appears has that one as its origin, too.</summary>
    private bool IsEffectOf(uint parent, uint spell, UniversalGuid caster) =>
        parent != 0 && parent != spell && castSpells.Contains(parent) && !(Objects.TryGetValue(caster, out var info) && info.CreatedBySpell == parent);

    private void AddStateOfCaster(SniffEvent e, PacketSpellData* data)
    {
        var caster = data->Caster;
        if (caster.Type == UniversalHighGuid.Player)
            e.IsOfStranger = PlayerGuid is { } recorder && !caster.Equals(recorder) ? true : null;
        if (caster.Type is not (UniversalHighGuid.Creature or UniversalHighGuid.Vehicle))
            return;
        e.InCombat = IsInCombat(caster);
        if (IsEffectOf(data->TriggeredBySpell, data->Spell, caster))
            e.TriggeredBy = data->TriggeredBySpell;
        if ((data->Flags & TriggeredCastFlags) != 0 || e.TriggeredBy != null)
            e.Triggered = true;
        if (ControllerOf(caster) is { } controller)
        {
            var isRequested = IsCastByPlayer(e, data, controller);
            (e.ByPlayer, e.WhileControlled) = (isRequested ? true : null, isRequested ? null : true);
        }
        else if ((updateObjectFollower.GetIntOrDefault(caster, UpdateFields.UnitFlags, 0) & (long)GameDefines.UnitFlags.PlayerControlled) != 0)
            e.ByPlayer = true;
        e.HealthPct = HealthOf(caster);
        // (with old clients only the hits tell whom it is for)
        var target = data->TargetUnit.Type == UniversalHighGuid.Null && data->HitTargets.Count == 1 ? data->HitTargets.AsSpan()[0] : data->TargetUnit;
        if (!target.Equals(caster))
            e.TargetHealthPct = HealthOf(target);
    }

    /// <summary>The client asks the creature which it controls to cast something.</summary>
    private static bool IsRequest(ProtoZeroSharp.Utf8String opcode) => opcode.Equals("CMSG_PET_CAST_SPELL"u8) || opcode.Equals("CMSG_PET_ACTION"u8);

    /// <summary>The answer to a request comes so soon.</summary>
    private const int AnswerMs = 1500;
    private long? lastRequestMs;
    private bool hasClientPackets;
    private readonly HashSet<UniversalGuid> requestedCasts = new();

    private void TakeRequest(ref readonly PacketBase packet)
    {
        hasClientPackets |= packet.Opcode.Span.StartsWith("CMSG_"u8);
        if (IsRequest(packet.Opcode))
            lastRequestMs = TimeOf(packet.Time.ToDateTime());
        else if (packet.Opcode.Equals("SMSG_GOSSIP_COMPLETE"u8) && gossipSelected is { } selected && TimeOf(packet.Time.ToDateTime()) - selected.Event.TimeMs <= AnswerMs)
            selected.Event.ClosesWindow = true;
    }

    /// <returns>the player who controls the creature, null = none</returns>
    private UniversalGuid? ControllerOf(UniversalGuid creature) =>
        updateObjectFollower.TryGetGuid(creature, UpdateFields.UnitCharmedBy, out var by) && by.Type == UniversalHighGuid.Player ? by : null;

    /// <summary>The server lets a creature cast also while a player controls it. The requests tell which casts are the ones of the player,
    /// the ones of other players are not in the sniff.</summary>
    private bool IsCastByPlayer(SniffEvent e, PacketSpellData* data, UniversalGuid controller)
    {
        if (!hasClientPackets || PlayerGuid is not { } player || !controller.Equals(player))
            return true;
        UniversalGuid? cast = data->IdKindCase == PacketSpellData.IdKindOneofCase.CastGuid ? data->CastGuid : null;
        if (cast is { } started && requestedCasts.Contains(started))
            return true;
        if (lastRequestMs is not { } request || e.TimeMs - request > AnswerMs || !IsOnBar(data->Caster, data->Spell))
            return false;
        if (cast is { } own)
            requestedCasts.Add(own);
        return true;
    }

    /// <summary>Also when nothing told what is on the bar.</summary>
    private bool IsOnBar(UniversalGuid creature, uint spell) =>
        !Objects.TryGetValue(creature, out var info) || info.BarSpells.Count == 0 || info.BarSpells.Exists(b => b.Spell == spell);

    /// <summary>In milliseconds: the server sends the health together with the next updates.</summary>
    private const int HealthDelay = 10;

    /// <summary>The loss of health which made the creature cast is told only after the cast.</summary>
    private void CorrectHealth(PacketBase basePacket, UniversalGuid guid, long health, long maxHealth)
    {
        if (maxHealth <= 0 || guid.Type is not (UniversalHighGuid.Creature or UniversalHighGuid.Vehicle))
            return;
        var pct = MathF.Round(health * 100f / maxHealth, 1);
        var time = (long)(basePacket.Time.ToDateTime() - startTime!.Value).TotalMilliseconds;
        string? name = null;
        for (int i = Events.Count - 1; i >= 0 && time - Events[i].TimeMs <= HealthDelay; --i)
            if (Events[i].HealthPct > pct && Events[i].Guid == (name ??= guid.ToHexString()))
                Events[i].HealthPct = pct;
    }

    private float? HealthOf(UniversalGuid guid) => guid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle &&
        updateObjectFollower.TryGetInt(guid, UpdateFields.UnitHealth, out var health) && updateObjectFollower.TryGetInt(guid, UpdateFields.UnitMaxHealth, out var maxHealth) && maxHealth > 0
        ? MathF.Round(health * 100f / maxHealth, 1) : null;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellStart packet)
    {
        if (packet.Data == null || packet.Data->Spell == SpellRideVehicleHardcoded)
            return false;
        UniversalGuid? castGuid = packet.Data->IdKindCase == PacketSpellData.IdKindOneofCase.CastGuid ? packet.Data->CastGuid : null;
        // instant casts come as start + go in the same moment: only the go is reported
        if (spellCastProcessor.HasFinishedCastingAt(castGuid, basePacket))
            return false;
        var e = Add(basePacket, spellCastProcessor.HasFailedCastingAt(castGuid, basePacket) ? SniffEventType.SpellCastFailed : SniffEventType.SpellCastStart, packet.Data->Caster);
        e.Spell = packet.Data->Spell;
        e.Target = Guid(packet.Data->TargetUnit);
        e.CastTimeMs = packet.Data->CastTime;
        AddStateOfCaster(e, packet.Data);
        // what an aura or another spell casts has no cast bar, unless the client is told that it comes from one
        if (packet.Data->CastTime > 0 && e is { Triggered: true, TriggeredBy: null })
        {
            e.Triggered = null;
            castsWithBar.Add(CastWithBar.Of(packet.Data));
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellGo packet)
    {
        if (packet.Data == null || packet.Data->Spell == SpellRideVehicleHardcoded)
            return false;
        castSpells.Add(packet.Data->Spell);
        var e = Add(basePacket, SniffEventType.SpellCast, packet.Data->Caster);
        e.Spell = packet.Data->Spell;
        if (packet.Data->HitTargets.Count > 0)
        {
            e.Targets = new List<string>();
            foreach (ref readonly var guid in packet.Data->HitTargets.AsSpan())
            {
                var hex = guid.ToHexString();
                e.Targets.Add(hex);
                if (!Objects.ContainsKey(guid))
                    HitOutOfSight.TryAdd(hex, guid);
            }
        }
        e.Target = Guid(packet.Data->TargetUnit);
        if (e is { Target: not null, Targets: null })
            e.HitNobody = true;
        if (packet.Data->DstLocation != null)
            (e.Position, e.Orientation) = (Vec(*packet.Data->DstLocation), packet.Data->DstOrientation);
        AddStateOfCaster(e, packet.Data);
        if (castsWithBar.Remove(CastWithBar.Of(packet.Data)) && e.TriggeredBy == null)
            e.Triggered = null;
        return base.Process(in basePacket, in packet);
    }

}
