using WDE.Common.Services;
using WDE.Common.Utils;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

// Casts, channels, auras and hits.
public partial class SniffReplayBuilder
{
    protected override unsafe bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellStart packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (packet.Data == null || !TryGetObject(packet.Data->Caster, out var obj))
            return false;
        spellCasts.Start(time, packet.Data->Caster, packet.Data->Spell, packet.Data->CastTime, packet.Data->TargetUnit,
            packet.Data->DstLocation != null ? packet.Data->DstLocation->ToVector3() : null).Packet = basePacket.Number;
        GoesOnUntil(time + packet.Data->CastTime);
        if (!spellService.Exists(packet.Data->Spell))
        {
            // if a spell doesn't exist in DBC, then the server will not send a spell go packet
            // so we don't know when the spell is finished casting
            // so we just assume that the spell is finished casting instantly and there is no need to update IsCastingSpell
            return default;
        }
        obj.IsCastingSpell.Add(time, true);
        return base.Process(in basePacket, in packet);
    }

    protected override unsafe bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellGo packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (packet.Data == null || !TryGetObject(packet.Data->Caster, out var obj))
            return false;
        var hitTargets = packet.Data->HitTargets.Count == 0 ? Array.Empty<UniversalGuid>() : packet.Data->HitTargets.AsSpan().ToArray();
        var cast = spellCasts.Go(time, packet.Data->Caster, packet.Data->Spell, packet.Data->TargetUnit,
            packet.Data->DstLocation != null ? packet.Data->DstLocation->ToVector3() : null, hitTargets);
        if (packet.Data->MissedTargets.Count > 0)
            cast.MissedTargets = packet.Data->MissedTargets.AsSpan().ToArray();
        if (cast.Packet == 0) // it had no start
            cast.Packet = basePacket.Number;
        actors.Add(hitTargets);
        actors.Add(packet.Data->TargetUnit);
        cast.MissileTravelTime = packet.Data->MissileTravelTime ?? 0;
        cast.MissilePitch = packet.Data->MissilePitch ?? 0;
        obj.IsCastingSpell.Add(time, false);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellFailure packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!TryGetObject(packet.Caster, out var obj))
            return false;
        spellCasts.Fail(time, packet.Caster, packet.Spell);
        obj.IsCastingSpell.Add(time, false);
        return base.Process(in basePacket, in packet);
    }

    // the channels which are on, by who casts
    private readonly Dictionary<UniversalGuid, SniffChannel> openChannels = new();
    private readonly List<UniversalGuid> channelTargets = new();

    private void UpdateChannel(long time, UniversalGuid caster, SniffObject obj, UpdateValues values)
    {
        uint spell = obj.ChannelSpell.LastValue;
        bool told = values.TryGetChannelTargets(channelTargets);
        openChannels.TryGetValue(caster, out var open);
        if (open != null && open.Spell != spell)
        {
            open.To = time;
            openChannels.Remove(caster);
            open = null;
        }
        if (spell == 0 || (open != null && !told))
            return;

        // those which didn't change are told as nobody
        for (int i = 0; i < channelTargets.Count; ++i)
            if (channelTargets[i].IsEmpty() && open != null && i < open.Targets.Length)
                channelTargets[i] = open.Targets[i];
        channelTargets.RemoveAll(target => target.IsEmpty() || target == caster);

        if (open != null && (open.Targets.Length == 0 || open.From == time))
        {
            open.Targets = channelTargets.ToArray();
            return;
        }
        if (open != null)
            open.To = time;
        open = new SniffChannel { Caster = caster, Spell = spell, From = time, Targets = channelTargets.ToArray() };
        openChannels[caster] = open;
        reply.Channels.Add(open);
    }

    // how long before the channel is seen its cast can be, in milliseconds
    private const int ChannelCastTime = 2000;

    /// <summary>A channel whose targets the sniff doesn't tell is at the target of its cast.</summary>
    private void FindChannelTargets()
    {
        Dictionary<(UniversalGuid, uint), List<SniffSpellCast>>? casts = null;
        foreach (var channel in reply.Channels)
        {
            if (channel.Targets.Length > 0)
                continue;
            if (casts == null)
            {
                casts = new();
                foreach (var cast in reply.SpellCasts)
                {
                    if (!cast.Went)
                        continue;
                    if (!casts.TryGetValue((cast.Caster, cast.Spell), out var list))
                        casts[(cast.Caster, cast.Spell)] = list = new List<SniffSpellCast>();
                    list.Add(cast);
                }
            }
            if (!casts.TryGetValue((channel.Caster, channel.Spell), out var same))
                continue;
            foreach (var cast in same)
            {
                if (Math.Abs(cast.GoTime - channel.From) > ChannelCastTime)
                    continue;
                var target = !cast.Target.IsEmpty() ? cast.Target : cast.HitTargets.Length > 0 ? cast.HitTargets[0] : default;
                if (!target.IsEmpty() && target != channel.Caster)
                    channel.Targets = new[] { target };
            }
        }
    }

    // the links which are on, by the one who has the aura
    private readonly Dictionary<UniversalGuid, List<SniffAuraLink>> openAuraLinks = new();

    private unsafe void UpdateAuraLinks(ref readonly PacketAuraUpdate packet, long time, IEnumerable<uint> auras)
    {
        if (openAuraLinks.TryGetValue(packet.Unit, out var open))
        {
            for (int i = open.Count - 1; i >= 0; --i)
            {
                if (auras.Contains(open[i].Spell))
                    continue;
                open[i].To = time;
                open.RemoveAt(i);
            }
        }
        foreach (ref var update in packet.Updates.AsSpan())
        {
            if (update.Remove || update.Spell == 0 || update.CasterUnit == null)
                continue;
            var caster = *update.CasterUnit;
            if (caster.IsEmpty() || caster == packet.Unit)
                continue;
            if (open == null)
                openAuraLinks[packet.Unit] = open = new List<SniffAuraLink>();
            bool known = false;
            foreach (var link in open)
                known |= link.Spell == update.Spell && link.Caster == caster;
            if (known)
                continue;
            var added = new SniffAuraLink { Owner = packet.Unit, Caster = caster, Spell = update.Spell, From = time };
            open.Add(added);
            reply.AuraLinks.Add(added);
        }
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketAuraUpdate packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;

        if (packet.Unit == reply.PlayerGuid)
        {
            reply.PlayerAuras.Add(time, new SmallList<uint>(auraSlotTracker.GetAuras(reply.PlayerGuid)));
        }

        if (!TryGetObject(packet.Unit, out var obj))
            return false;

        var newAuras = auraSlotTracker.GetAuras(packet.Unit);
        obj.Auras.Add(time, new SmallList<uint>(newAuras));
        UpdateAuraLinks(in packet, time, newAuras);

        foreach (ref var update in packet.Updates.AsSpan())
        {
            var spellId = update.Remove ? (auraSlotTracker.GetSpellForAuraSlot(packet.Unit, update.Slot) ?? 0) : update.Spell;
            if (spellId != 0)
            {
                if (spellService.Exists(spellId))
                {
                    for (int effect = 0; effect < spellService.GetSpellEffectsCount(spellId); ++effect)
                    {
                        if (spellService.GetSpellEffectType(spellId, effect) == SpellEffectType.ApplyAura)
                        {
                            if (spellService.GetSpellAuraType(spellId, effect) == SpellAuraType.Mounted)
                            {
                                if (update.Remove)
                                {
                                    obj.Mount.Add(time, default);
                                }
                                else
                                {
                                    var mountCreature = spellService.GetSpellEffectMiscValueA(spellId, effect);
                                    obj.Mount.Add(time, (mountCreature, 0));
                                }
                            }
                        }
                    }
                }
            }
        }

        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlaySpellVisualKit packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (packet.KitRecId > 0)
            reply.SpellKits.Add(new SniffSpellKit(time, packet.Unit, (uint)packet.KitRecId, packet.Duration)); // packets come in the order of time
        return base.Process(in basePacket, in packet);
    }

    protected override unsafe bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlaySpellVisual packet)
    {
        const float LongestSeconds = 60; // what is longer was read wrongly
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        var delay = packet.LaunchDelay is > 0 and < LongestSeconds ? packet.LaunchDelay : 0;
        var speed = packet.TravelSpeed is > 0 and var told && float.IsFinite(told) ? told : 0;
        if (packet.SpellVisual != 0)
        {
            reply.SpellVisuals.Add(new SniffSpellVisual(time + (long)(delay * 1000), packet.SpellVisual,
                packet.Source, packet.SourcePosition.ToVector3(), packet.Target, packet.TargetPosition.ToVector3(),
                packet.SpeedAsTime ? 0 : speed, packet.SpeedAsTime ? (uint)(Math.Min(speed, LongestSeconds) * 1000) : 0));
        }
        return base.Process(in basePacket, in packet);
    }

    // kinds of buttons: of pets, where the high bits tell if the pet casts it on its own, and from 8 on of vehicles
    private const uint PetSpellButton = 1, FirstVehicleButton = 8, ButtonKindMask = 0x3F;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPetSpells packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        List<SniffActionButton>? buttons = null;
        if (!packet.Pet.IsEmpty())
            foreach (ref readonly var button in packet.Buttons.AsSpan())
                if (button.Spell != 0 && (button.Kind & ButtonKindMask) is PetSpellButton or >= FirstVehicleButton)
                    (buttons ??= new List<SniffActionButton>()).Add(new SniffActionButton((int)button.Position, button.Spell));
        reply.ActionBars.Add(time, buttons != null ? new SniffActionBar(packet.Pet, buttons) : null);
        foreach (ref readonly var cooldown in packet.Cooldowns.AsSpan())
            if (cooldown.Duration > 0)
                reply.Cooldowns.Add(new SniffCooldown(time, packet.Pet, cooldown.Spell, SniffCooldownKind.Told, cooldown.Duration));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellCooldown packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        var kind = packet.Kind switch
        {
            SpellCooldownKind.CooldownBegins => SniffCooldownKind.Begins,
            SpellCooldownKind.CooldownCleared => SniffCooldownKind.Cleared,
            _ => SniffCooldownKind.Told
        };
        // the newest clients only say if it is of the player or of its bar
        var unit = !packet.Unit.IsEmpty() || packet.OfPet ? packet.Unit : reply.PlayerGuid;
        foreach (ref readonly var cooldown in packet.Cooldowns.AsSpan())
            reply.Cooldowns.Add(new SniffCooldown(time, unit, cooldown.Spell, kind, cooldown.Duration));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketAttackerStateUpdate packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        var hit = new MeleeHit(basePacket.Number, packet.OffHand, packet.NoAnimation, packet.Critical, packet.Damage,
            packet.Miss ? MeleeVictimState.MeleeVictimIntact : packet.VictimState);
        if (TryGetObject(packet.Attacker, out var attacker))
            attacker.Swings.AddEvent(time, hit);
        if (TryGetObject(packet.Victim, out var victim))
            victim.HitsTaken.AddEvent(time, hit);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellCombatLog packet)
    {
        if (!TryGetObject(packet.Target, out var target))
            return base.Process(in basePacket, in packet);
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        foreach (ref readonly var entry in packet.Entries.AsSpan())
        {
            if (entry.Amount > 0 || entry.Absorbed > 0)
                target.SpellHitsTaken.AddEvent(time, new SpellHit(basePacket.Number, packet.Spell, entry.Amount, entry.Absorbed, entry.Heal, entry.Critical, packet.Periodic));
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketDismount packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!TryGetObject(packet.Unit, out var obj))
            return false;
        obj.Mount.Add(time, default);
        return base.Process(in basePacket, in packet);
    }
}
