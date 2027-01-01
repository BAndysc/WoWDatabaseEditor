using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

// What the updates of the objects tell.
public partial class SniffReplayBuilder
{
    // where the client said the player is the last time, and when
    private Vector3 playerSeenAt;
    private long playerSeenTime = -1; // not yet
    // only a place which was told just now says how far the player is from somebody
    private const long FreshPlaceMs = 700;

    /// <summary>Somebody came into the range of the player: how far away they are says from how far the player sees.</summary>
    private unsafe void AddSighting(long time, SniffObject obj, ref readonly CreateObject create)
    {
        if (create.CreateType != CreateObjectType.InRange || create.Guid == reply.PlayerGuid || playerSeenTime < 0 || time - playerSeenTime > FreshPlaceMs)
            return;
        Vector3 place;
        if (create.Movement != null && create.Movement->Transport == null)
            place = create.Movement->Position.ToVector3();
        else if (create.Movement == null && create.Stationary != null && create.Transport == null)
            place = create.Stationary->Position.ToVector3();
        else
            return; // on a ship: its place is told from that
        if (!SniffObject.IsPlace(place) || place == default)
            return;
        float distance = Vector2.Distance(new Vector2(place.X, place.Y), new Vector2(playerSeenAt.X, playerSeenAt.Y));
        reply.Visibility.Add(distance);
        if (reply.HasMapInfo)
        {
            if (!reply.VisibilityOfMaps.TryGetValue(reply.MapId.LastValue, out var ofMap))
                reply.VisibilityOfMaps[reply.MapId.LastValue] = ofMap = new SniffVisibility();
            ofMap.Add(distance);
        }
        obj.SeenFrom.Add(time, distance);
    }

    protected override unsafe bool Process(ref readonly PacketBase basePacket, ref readonly PacketUpdateObject packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (packet.TellsMap(gameBuild))
            SetMap(time, (int)packet.MapId);
        foreach (ref var create in packet.Created.AsSpan())
        {
            if (IsShown(create.Guid.Type))
            {
                var obj = GetOrCreateObject(create.Guid);
                EndRounds(obj, time);
                obj.Exists.Add(time, true);
                AddSighting(time, obj, in create);
                if (create.Guid == reply.PlayerGuid)
                    lastPlayerCreate = time;
                // what it is on: a unit says it with its movement, a gameobject apart from its place
                var carrier = create.Movement != null && create.Movement->Transport != null ? create.Movement->Transport : create.Transport;
                bool onTransport = carrier != null && carrier->TransportGuid.Type is UniversalHighGuid.Transport;
                obj.SetTransport(time, onTransport ? carrier->TransportGuid : default);
                if (onTransport)
                {
                    if (create.Movement != null)
                        AddTransportPlace(time, carrier->TransportGuid, create.Movement->Position.ToVector3(), create.Movement->Orientation, carrier->Position);
                    // its place is told from the transport
                    obj.SetCreatePlacement(time, new Vector3(carrier->Position.X, carrier->Position.Y, carrier->Position.Z), carrier->Position.O, null, 0,
                        create.Rotation != null ? new Quaternion(create.Rotation->X, create.Rotation->Y, create.Rotation->Z, create.Rotation->W) : null);
                }
                else
                {
                    // units come with a movement block, gameobjects only with a stationary position (+ rotation);
                    // a ship is told at the origin, its place is its path
                    bool hasPlace = create.Stationary != null &&
                        (create.Guid.Type != UniversalHighGuid.Transport || create.Stationary->Position.ToVector3() != default);
                    // (the parsers of the older clients leave out a place at the origin altogether)
                    if (create.Guid.Type is UniversalHighGuid.Transport && create.Movement == null && !hasPlace)
                        obj.FollowsPath = true;
                    else if (create.Guid.Type is UniversalHighGuid.Transport && hasPlace)
                        obj.Home = create.Stationary->Position.ToVector3();
                    obj.SetCreatePlacement(time,
                        create.Movement != null ? create.Movement->Position.ToVector3() : null,
                        create.Movement != null ? create.Movement->Orientation : 0,
                        hasPlace ? create.Stationary->Position.ToVector3() : null,
                        create.Stationary != null ? create.Stationary->Orientation : 0,
                        create.Rotation != null ? new Quaternion(create.Rotation->X, create.Rotation->Y, create.Rotation->Z, create.Rotation->W) : null);
                }
                if (create.Movement != null && create.Movement->Transport != null &&
                    create.Movement->Transport->TransportGuid.Type is UniversalHighGuid.Vehicle)
                {
                    obj.Vehicle.Add(time, (create.Movement->Transport->TransportGuid, (int)create.Movement->Transport->Seat, create.Movement->Transport->Position.ToVector4()));
                }
                else
                    obj.Vehicle.Add(time, default);

                if (!onTransport && create.Movement != null && create.Movement->SplineData != null && create.Movement->SplineData->MoveData != null)
                    AddWayOfCreated(time, obj, create.Movement->SplineData->MoveData);

                if (create.Values.TryGetInt(UpdateFields.ObjectEntry, out var entry))
                    AddEntry(time, basePacket.Number, create.Guid, obj, (uint)entry);
                if (create.Guid.Type is UniversalHighGuid.Transport)
                    SetPathTime(time, obj, create.Values, create.PathTimer);

                if (create.Vehicle != null && create.Vehicle->VehicleId != 0)
                {
                    obj.VehicleId.Add(time, (uint)create.Vehicle->VehicleId);
                }

                // a create block carries only what is not zero
                obj.Sparkles.Add(time, false);
                if (!IsGameObject(create.Guid.Type))
                {
                    ResetUnitState(time, create.Guid, obj, create.Values);
                    obj.AiAnimKit.Add(time, create.AnimKit ?? 0);
                }
                ProcessUpdates(time, create.Guid, obj, create.Values);
                if (playerLookIsUnknown && create.Guid == reply.PlayerGuid)
                {
                    // they looked like this before too
                    playerLookIsUnknown = false;
                    if (obj.Model.Count > 1 && obj.Model.GetEntry(0).Value == UnknownPlayerModel)
                        obj.Model.ReplaceFirst(obj.Model.LastValue);
                    if (obj.Appearance.LastValue is { } appearance)
                        obj.Appearance.ReplaceAllBefore(time, 0, appearance);
                    if (obj.VirtualItems.Count > 0)
                        obj.VirtualItems.ReplaceAllBefore(time, 0, obj.VirtualItems.LastValue);
                }
            }
            else if (isInReplay && SniffSpellAreaBuilder.IsArea(create.Guid) && create.Stationary != null)
                spellAreas.Create(time, create.Guid, create.Stationary->Position.ToVector3(), create.Stationary->Orientation, create.Values);
        }

        void ProcessRemove(UniversalGuid guid)
        {
            if (SniffSpellAreaBuilder.IsArea(guid))
                spellAreas.Remove(time, guid);
            if (IsShown(guid.Type))
            {
                if (!TryGetObject(guid, out var obj))
                    return;
                EndRounds(obj, time);
                obj.Exists.Add(time, false);
                if (guid.Type is UniversalHighGuid.Vehicle)
                {
                    foreach (var eachObj in reply.AllObjects.Values)
                    {
                        if (eachObj.Vehicle.LastValue.Vehicle == guid)
                        {
                            eachObj.Vehicle.Add(time, default);
                        }
                    }
                }
            }
        }
        foreach (ref var outOfRange in packet.Destroyed.AsSpan())
        {
            ProcessRemove(outOfRange.Guid);
        }
        foreach (ref var destroy in packet.OutOfRange.AsSpan())
        {
            ProcessRemove(destroy.Guid);
        }
        foreach (ref var update in packet.Updated.AsSpan())
        {
            if (IsShown(update.Guid.Type))
            {
                if (!TryGetObject(update.Guid, out var obj))
                    continue;
                if (update.Values.TryGetInt(UpdateFields.ObjectEntry, out var entry))
                    AddEntry(time, basePacket.Number, update.Guid, obj, (uint)entry);
                ProcessUpdates(time, update.Guid, obj, update.Values);
                if (update.Guid.Type is UniversalHighGuid.Transport)
                    SetPathTime(time, obj, update.Values, null);
            }
        }
        return base.Process(in basePacket, in packet);
    }

    // what the replay shows
    private static bool IsCreature(UniversalHighGuid type) => type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle or UniversalHighGuid.Pet;

    private static bool IsShown(UniversalHighGuid type) => IsCreature(type) || type is UniversalHighGuid.Player or UniversalHighGuid.GameObject or UniversalHighGuid.Transport;

    private static bool IsGameObject(UniversalHighGuid type) => type is UniversalHighGuid.GameObject or UniversalHighGuid.Transport;

    /// <summary>How far a transport is on its path. A create block says the time itself; after it the newer clients are
    /// told how much of the round is done, as a part of 65535, in the upper half of the dynamic flags.</summary>
    private static void SetPathTime(long time, SniffObject obj, UpdateValues values, uint? pathTimer)
    {
        uint period = obj.PathTimes.LastValue.Period;
        if (values.TryGetInt(UpdateFields.GameObjectLevel, out var level) && level > 0)
            period = (uint)level;
        if (!obj.FollowsPath)
        {
            // a lift: how long its round takes is not told, the client knows it
            if (pathTimer.HasValue)
                obj.RoundClock.Add(time, (pathTimer.Value, false));
            else if ((values.TryGetInt(UpdateFields.ObjectDynamicFlags, out var told) || values.TryGetInt(UpdateFields.GameObjectDynamic, out told)) &&
                     ((ulong)told >> 16 & 0xFFFF) is > 0 and < 0xFFFF and var done)
                obj.RoundClock.Add(time, ((uint)done, true));
        }
        if (period == 0)
            return;
        if (pathTimer.HasValue)
            obj.PathTimes.Add(time, (period, pathTimer.Value % period));
        else if (values.TryGetInt(UpdateFields.ObjectDynamicFlags, out var flags) || values.TryGetInt(UpdateFields.GameObjectDynamic, out flags))
        {
            // nothing or all of the round: not every client tells the round there
            ulong part = (ulong)flags >> 16 & 0xFFFF;
            if (part is > 0 and < 0xFFFF)
                obj.PathTimes.Add(time, (period, (uint)(part * period / 65535)));
        }
    }

    // the newer clients are told how many animations there are when a unit has none: 1498 in 9.0.2, more since then
    private const int NoStateAnimation = 1300;

    private static void AddEntry(long time, int packet, UniversalGuid guid, SniffObject obj, uint entry)
    {
        if (obj.Entry == 0)
            obj.Entry = guid.Entry != 0 ? guid.Entry : entry;
        var known = obj.EntryChanges.Count > 0 ? obj.EntryChanges.LastValue.Entry : obj.Entry;
        if (entry != 0 && entry != known && IsCreature(guid.Type))
            obj.EntryChanges.Add(time, new EntryChange(entry, packet));
    }

    // what a create block says about a unit by leaving it out
    private static void ResetUnitState(long time, UniversalGuid guid, SniffObject obj, UpdateValues values)
    {
        obj.EmoteState.Add(time, 0);
        obj.StateAnimation.Add(time, 0);
        obj.StateAnimKit.Add(time, 0);
        obj.StateVisual.Add(time, 0);
        obj.StandState.Add(time, 0);
        obj.AnimTier.Add(time, 0);
        obj.SheathState.Add(time, 0);
        obj.Mount.Add(time, default);
        obj.IsInCombat.Add(time, false);
        obj.FeignsDeath.Add(time, false);
        obj.IsCastingSpell.Add(time, false);
        obj.ChannelSpell.Add(time, 0);
        obj.MoveSpeed.Add(time, 0);
        if (guid.Type != UniversalHighGuid.Player) // theirs come from the appearance, which is kept
            obj.VirtualItems.Add(time, default);
        obj.IsDead.Add(time, !values.TryGetInt(UpdateFields.UnitHealth, out _) && values.TryGetInt(UpdateFields.UnitMaxHealth, out _));
        obj.Health.Add(time, 0);
        obj.Powers = default;
        obj.PowerKind.Add(time, UnitPowerKind.Mana);
        obj.Power.Add(time, 0);
        obj.MaxPower.Add(time, 0);
        obj.NpcFlags.Add(time, GameDefines.NpcFlags.None);
        obj.Target.Add(time, default);
    }

    private unsafe void ProcessUpdates(long time, UniversalGuid unitGuid, SniffObject obj, UpdateValues values)
    {
        if (values.TryGetInt(UpdateFields.GameObjectDisplayId, out var goDisplayId))
        {
            obj.Model.Add(time, (int)goDisplayId);
        }
        // sniffs with structured update fields have no named GAMEOBJECT_DISPLAYID
        else if (values.ValuesCase == UpdateValues.ValuesOneofCase.Fields &&
                 values.Fields.Gameobject != null && values.Fields.Gameobject->DisplayID != null)
        {
            obj.Model.Add(time, values.Fields.Gameobject->DisplayID->Value);
        }
        if (IsGameObject(unitGuid.Type) && values.TryGetGameObjectState(out var state))
            obj.GameObjectState.Add(time, state);
        if (values.TryGetSparkles(unitGuid.Type, GameBuild, out var sparkles))
            obj.Sparkles.Add(time, sparkles);
        // gameobjects and units: a unit can grow or shrink, e.g. by a spell
        var hasScale = values.TryGetFloat(UpdateFields.ObjectScale, out var scale) && scale > 0;
        if (hasScale)
            obj.ObjectScale = scale;
        var hasDisplayScale = values.TryGetFloat(UpdateFields.UnitDisplayScale, out var displayScale) && displayScale > 0;
        if (hasDisplayScale)
            obj.DisplayScale = displayScale;
        if (hasScale || hasDisplayScale)
            obj.Scale.Add(time, obj.ObjectScale * obj.DisplayScale);
        if (values.TryGetInt(UpdateFields.UnitDisplayId, out var displayId))
        {
            obj.Model.Add(time, (int)displayId);
        }
        if (unitGuid.Type == UniversalHighGuid.Player)
            ProcessPlayerAppearance(time, obj, values);
        if (values.TryGetInt(UpdateFields.UnitHealth, out var health))
        {
            obj.IsDead.Add(time, health == 0);
            obj.Health.Add(time, health);
        }
        if (values.TryGetInt(UpdateFields.UnitMaxHealth, out var maxHealth))
            obj.MaxHealth.Add(time, maxHealth);
        if (obj.Powers.Update(values, gameBuild))
        {
            obj.PowerKind.Add(time, obj.Powers.Kind);
            obj.Power.Add(time, obj.Powers.Power);
            obj.MaxPower.Add(time, obj.Powers.MaxPower);
        }
        if (values.TryGetGuid(UpdateFields.UnitCreatedBy, out var creator))
            obj.CreatedBy = creator;
        if (values.TryGetGuid(UpdateFields.UnitTarget, out var target))
            obj.Target.Add(time, target);
        if (values.TryGetInt(UpdateFields.UnitFlags, out var unitFlags))
        {
            obj.IsInCombat.Add(time, (unitFlags & (int)GameDefines.UnitFlags.InCombat) != 0);
        }
        if (values.TryGetInt(UpdateFields.UnitNpcFlags, out var npcFlags))
            obj.NpcFlags.Add(time, (GameDefines.NpcFlags)(uint)npcFlags);
        if (values.TryGetInt(UpdateFields.UnitFlags2, out var unitFlags2))
        {
            obj.FeignsDeath.Add(time, (unitFlags2 & (long)GameDefines.UnitFlags2.FeignDeath) != 0);
            obj.HidesBody.Add(time, (unitFlags2 & (long)GameDefines.UnitFlags2.HideBody) != 0);
            obj.IsMirrorImage.Add(time, (unitFlags2 & (long)GameDefines.UnitFlags2.MirrorImage) != 0);
        }
        if (values.TryGetChannelSpell(out var channelSpell))
            obj.ChannelSpell.Add(time, channelSpell);
        UpdateChannel(time, unitGuid, obj, values);
        if (values.TryGetInt(UpdateFields.UnitStateAnimId, out var stateAnimation))
            obj.StateAnimation.Add(time, stateAnimation is > 0 and < NoStateAnimation ? (uint)stateAnimation : 0);
        if (values.TryGetInt(UpdateFields.UnitStateAnimKitId, out var stateAnimKit))
            obj.StateAnimKit.Add(time, (uint)stateAnimKit);
        if (values.TryGetInt(UpdateFields.UnitStateSpellVisualId, out var stateVisual))
            obj.StateVisual.Add(time, (uint)stateVisual);
        if (values.TryGetInt(UpdateFields.UnitNpcEmoteState, out var emoteState))
        {
            obj.EmoteState.Add(time, (int)emoteState);
        }
        if (values.TryGetInt(UpdateFields.UnitBytes1, out var bytes1Value))
        {
            var bytes1 = bytes1Value.SplitBytes1();
            obj.StandState.Add(time, bytes1.standState);
            obj.AnimTier.Add(time, (int)((bytes1Value >> 24) & 0xFF));
        }
        if (values.TryGetInt(UpdateFields.UnitBytes2, out var bytes2Value))
        {
            obj.SheathState.Add(time, (int)(bytes2Value & 0xFF));
        }
        var (mainHand, offHand, ranged) = values.GetVirtualItems(GameBuild);
        if (mainHand.HasValue || offHand.HasValue || ranged.HasValue)
        {
            var items = obj.VirtualItems.LastValue;
            obj.VirtualItems.Add(time, (mainHand ?? items.MainHand, offHand ?? items.OffHand, ranged ?? items.Ranged));
        }
        if (values.TryGetInt(UpdateFields.UnitMountDisplayId, out var mountDisplayId))
        {
            obj.Mount.Add(time, (0, (uint)mountDisplayId));
        }
    }

    private void ProcessPlayerAppearance(long time, SniffObject obj, UpdateValues values)
    {
        var previous = obj.Appearance.LastValue;
        var appearance = PlayerAppearanceDecoder.Apply(previous, GameBuild, values);
        if (appearance == null || ReferenceEquals(appearance, previous))
            return;
        obj.Appearance.Add(time, appearance);

        // players hold what is in their weapon slots
        var weapons = (appearance.GetItem(PlayerAppearance.SlotMainHand), appearance.GetItem(PlayerAppearance.SlotOffHand),
            appearance.GetItem(PlayerAppearance.SlotRanged));
        if (weapons != obj.VirtualItems.LastValue)
            obj.VirtualItems.Add(time, weapons);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlayerLogin packet)
    {
        reply.PlayerGuid = packet.PlayerGuid;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketHealthUpdate packet)
    {
        if (TryGetObject(packet.Unit, out var unit))
        {
            var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
            unit.IsDead.Add(time, packet.Health == 0);
            unit.Health.Add(time, packet.Health);
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPowerUpdate packet)
    {
        if (TryGetObject(packet.Unit, out var unit))
        {
            var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
            foreach (ref readonly var power in packet.Powers.AsSpan())
                if (unit.Powers.Update(power.Type, power.Amount))
                    unit.Power.Add(time, unit.Powers.Power);
        }
        return base.Process(in basePacket, in packet);
    }
}
