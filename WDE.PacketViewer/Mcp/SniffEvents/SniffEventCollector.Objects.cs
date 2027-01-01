using System;
using System.Collections.Generic;
using WDE.PacketViewer.Extraction;
using WDE.Common.Database;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.PacketViewer.Utils;
using WDE.QueryGenerators.Base;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <content>What appears, disappears and changes.</content>
public unsafe partial class SniffEventCollector
{
    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketAIReaction packet)
    {
        var e = Add(basePacket, SniffEventType.AiReaction, packet.UnitGuid);
        (e.Text, e.HealthPct) = (packet.Reaction.ToString(), HealthOf(packet.UnitGuid));
        return base.Process(in basePacket, in packet);
    }

    private static void SetSummoner(SniffObjectInfo info, UniversalGuid summoner)
    {
        info.SummonedBy = summoner.ToHexString();
        info.SummonedByPlayer = summoner.Type == UniversalHighGuid.Player;
    }

    private static void TakeInitialState(PacketBase basePacket, ref readonly CreateObject created, SniffObjectInfo info, bool spawned)
    {
        if (created.Values.TryGetGuid(UpdateFields.UnitSummonedBy, out var summoner) && !summoner.IsEmpty())
            SetSummoner(info, summoner);
        else if (created.Values.TryGetGuid(UpdateFields.UnitCreatedBy, out var creator) && !creator.IsEmpty())
            SetSummoner(info, creator);
        if (created.Values.TryGetInt(UpdateFields.UnitCreatedBySpell, out var spell) && spell > 0)
            info.CreatedBySpell = (uint)spell;

        if (spawned)
            return;
        // absent = 0 in a create packet, but a creature without health is a corpse
        if (created.Values.GetIntOrDefault(UpdateFields.UnitHealth) <= 0 ||
            (created.Values.GetIntOrDefault(UpdateFields.UnitFlags) & (long)GameDefines.UnitFlags.InCombat) != 0)
            return;
        var bytes1 = created.Values.GetIntOrDefault(UpdateFields.UnitBytes1);
        var bytes2 = created.Values.GetIntOrDefault(UpdateFields.UnitBytes2);
        info.State ??= new SniffCreatureState
        {
            Time = basePacket.Time.ToDateTime(),
            Packet = basePacket.Number,
            Emote = (uint)created.Values.GetIntOrDefault(UpdateFields.UnitNpcEmoteState),
            Mount = (uint)created.Values.GetIntOrDefault(UpdateFields.UnitMountDisplayId),
            StandState = (byte)(bytes1 & 0xFF),
            VisFlags = (byte)((bytes1 >> 16) & 0xFF),
            AnimTier = (byte)((bytes1 >> 24) & 0xFF),
            Sheath = (byte)(bytes2 & 0xFF),
            PvP = (byte)((bytes2 >> 8) & 0xFF)
        };
        var now = basePacket.Time.ToDateTime();
        info.State.Emotes.See((uint)created.Values.GetIntOrDefault(UpdateFields.UnitNpcEmoteState), now);
        info.State.StandStates.See(StandStateOf(bytes1), now);
    }

    private readonly ShardChangeFinder shardChanges = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketUpdateObject packet)
    {
        if (packet.TellsMap((ulong)gameBuild))
            currentMap = (int)packet.MapId;
        var leftShard = shardChanges.LeftIn(in packet);
        foreach (ref readonly var destroyed in packet.Destroyed.AsSpan())
            if (IsUnnamedObject(destroyed.Guid))
                continue;
            // (they are still there, only the player is not)
            else if (leftShard != null && Shard.Of(destroyed.Guid) == leftShard)
                OutOfRange(basePacket, destroyed.Guid);
            else
                Destroyed(basePacket, destroyed.Guid);
        foreach (ref readonly var outOfRange in packet.OutOfRange.AsSpan())
            if (!IsUnnamedObject(outOfRange.Guid))
                OutOfRange(basePacket, outOfRange.Guid);
        foreach (ref readonly var created in packet.Created.AsSpan())
            if (!IsUnnamedObject(created.Guid))
                Created(basePacket, in created);
        foreach (ref readonly var updated in packet.Updated.AsSpan())
            if (updated.Guid.Type is UniversalHighGuid.GameObject or UniversalHighGuid.Transport)
            {
                if (updated.Values.TryGetGameObjectState(out var newState))
                    GameObjectStateChanged(basePacket, updated.Guid, newState);
                if (updated.Values.TryGetSparkles(updated.Guid.Type, (ulong)gameBuild, out var sparkles))
                    GameObjectSparkles(basePacket, updated.Guid, sparkles);
            }
            else if (!IsUnnamedObject(updated.Guid))
                UnitUpdated(basePacket, in updated);
        return base.Process(in basePacket, in packet);
    }

    /// <summary>What nobody makes a script of.</summary>
    private static bool IsUnnamedObject(UniversalGuid guid) => guid.Type is UniversalHighGuid.Item or UniversalHighGuid.DynamicObject or UniversalHighGuid.Transport;

    private static bool IsCreature(UniversalGuid guid) => guid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle;

    // ---- leaves ------------------------------------------------------------------------------------

    private void Destroyed(PacketBase basePacket, UniversalGuid guid)
    {
        var time = Add(basePacket, SniffEventType.Despawn, guid).TimeMs;
        var info = GetObject(guid, basePacket);
        info.DespawnPacket = basePacket.Number;
        objectPhases.Left(guid, time);
        info.Phases = objectPhases.PhasesOf(guid);
    }

    private void OutOfRange(PacketBase basePacket, UniversalGuid guid)
    {
        objectPhases.Left(guid, Add(basePacket, SniffEventType.OutOfRange, guid).TimeMs);
        if (Objects.TryGetValue(guid, out var gone))
            gone.Phases = objectPhases.PhasesOf(guid);
    }

    // ---- appears -----------------------------------------------------------------------------------

    private void Created(PacketBase basePacket, ref readonly CreateObject created)
    {
        bool spawned = created.CreateType != CreateObjectType.InRange;
        // (the guids of pets don't have it on old clients)
        if (created.Guid.Entry == 0 && created.Guid.Type is UniversalHighGuid.Pet && created.Values.TryGetInt(UpdateFields.ObjectEntry, out var entry))
            GetObject(created.Guid, basePacket).Entry = (uint)entry;
        var e = Add(basePacket, spawned ? SniffEventType.Spawn : SniffEventType.InRange, created.Guid);
        Vec3? position = created.Movement != null ? created.Movement->Position : created.Stationary != null ? created.Stationary->Position : null;
        float? orientation = created.Movement != null ? created.Movement->Orientation : created.Stationary != null ? created.Stationary->Orientation : null;
        if (position is { } at)
            e.Position = Vec(at);
        e.Orientation = orientation;
        if (despawnDetector.GetSpawnLength(created.Guid, basePacket.Number) is { } despawnIn)
            e.DurationMs = (uint)Math.Max(0, despawnIn.TotalMilliseconds);

        var info = GetObject(created.Guid, basePacket);
        objectPhases.Appeared(created.Guid, e.TimeMs);
        info.Phases = objectPhases.PhasesOf(created.Guid);
        info.Spawned |= spawned;
        if (!spawned)
        {
            info.TimesInRange++;
            // (who stands on a ship is told from that; a place which is not fresh says nothing)
            bool onTransport = created.Movement != null ? created.Movement->Transport != null : created.Transport != null;
            if (position is { } seenAt && !onTransport)
                TakeDistance(basePacket, info, seenAt);
        }
        if (created.Guid.Type == UniversalHighGuid.GameObject)
        {
            TakeGameObject(in created, info);
            GameObjectSparkles(basePacket, created.Guid, created.Values.TryGetSparkles(created.Guid.Type, (ulong)gameBuild, out var sparkles) && sparkles);
        }
        TakeRide(in created, info);
        if (created.Vehicle != null && created.Vehicle->VehicleId > 0)
            info.VehicleId = (uint)created.Vehicle->VehicleId;
        if (IsCreature(created.Guid))
        {
            TakeInitialState(basePacket, in created, info, spawned);
            e.Channels = ChannelOf(in created);
            if (e.Channels is var (channel, _, _))
                channelled[created.Guid] = channel;
            else
                channelled.Remove(created.Guid);
            info.ToldVisibility ??= VisibilityOf(created.Values.GetIntOrDefault(UpdateFields.UnitFlags2));
            info.WasDeadAtFirst |= !spawned && info.TimesInRange == 1 && created.Values.GetIntOrDefault(UpdateFields.UnitMaxHealth) > 0 && created.Values.GetIntOrDefault(UpdateFields.UnitHealth) <= 0;
            if (!spawned && info.TimesInRange == 1 && created.Values.GetIntOrDefault(UpdateFields.UnitHealth) is > 0 and var health && health < created.Values.GetIntOrDefault(UpdateFields.UnitMaxHealth))
                hurtAtFirst[created.Guid] = basePacket.Time.ToDateTime();
            if ((created.Values.GetIntOrDefault(UpdateFields.UnitFlags) & (long)GameDefines.UnitFlags.InCombat) != 0)
            {
                info.FoughtAtFirst |= !spawned && info.TimesInRange == 1;
                // its script lets it attack in the moment of its spawn
                if (spawned)
                    Add(basePacket, SniffEventType.CombatEnter, created.Guid);
            }
            else if (info is { FoughtAtFirst: true, AfterFight: null } && position is { } home && (created.Movement == null || created.Movement->SplineData == null || created.Movement->SplineData->MoveData == null) && created.Values.GetIntOrDefault(UpdateFields.UnitHealth) > 0)
                info.AfterFight = new SniffHome(Vec(home), orientation);
            // its script lets it go in the moment of its spawn
            if (spawned && created.Movement != null && created.Movement->SplineData != null && created.Movement->SplineData->MoveData != null)
                AddMove(basePacket, created.Guid);
        }
        if (info.FirstPosition == null && position is { } first)
        {
            info.FirstPosition = Vec(first);
            info.FirstOrientation = orientation;
        }
        info.Map ??= currentMap >= 0 ? currentMap : null;
        TakeLook(in created, info);
        if (IsCreature(created.Guid))
            TakeController(info, created.Values.TryGetGuid(UpdateFields.UnitCharmedBy, out var controller) && controller.Type == UniversalHighGuid.Player, TimeOf(basePacket.Time.ToDateTime()));
    }

    private readonly List<UniversalGuid> channelTargets = [];

    /// <summary>When it came into sight for the first time.</summary>
    private readonly Dictionary<UniversalGuid, DateTime> hurtAtFirst = [];
    /// <summary>Who is hurt and fights so soon is between two enemies. (some are always hurt, and stand at home)</summary>
    private static readonly TimeSpan BetweenFights = TimeSpan.FromSeconds(10);

    private SniffChannelling? ChannelOf(ref readonly CreateObject created) => !created.Values.TryGetChannelSpell(out var spell) || spell == 0 ? null
        : created.Values.TryGetChannelTargets(channelTargets) && channelTargets[0] is var target && !target.IsEmpty() && !target.Equals(created.Guid) ? new SniffChannelling(spell, target.Entry, target.Entry > 0 ? target.ToHexString() : null)
        : new SniffChannelling(spell, null);

    /// <summary>New servers tell it in the unit flags 2. In older clients these bits are never set.</summary>
    private static VisibilityDistance? VisibilityOf(long flags) => (flags & InfiniteFlag) != 0 ? VisibilityDistance.Infinite
        : (flags & GiganticFlag) != 0 ? VisibilityDistance.Gigantic : (flags & LargeFlag) != 0 ? VisibilityDistance.Large : null;

    private const long LargeFlag = 0x200000, GiganticFlag = 0x400000, InfiniteFlag = 0x40000000;

    /// <summary>From how far the player saw it come into range.</summary>
    private void TakeDistance(PacketBase basePacket, SniffObjectInfo info, Vec3 position)
    {
        if (position is { X: 0, Y: 0, Z: 0 } || (basePacket.Time.ToDateTime() - playerAtTime).TotalMilliseconds > FreshPlaceMs)
            return;
        var distance = Vector2.Distance(new Vector2(position.X, position.Y), new Vector2(playerAt.X, playerAt.Y));
        if (distance >= SniffVisibility.Farthest)
            return;
        if (!VisibilityOfMaps.TryGetValue(currentMap, out var ofMap))
            VisibilityOfMaps[currentMap] = ofMap = new SniffVisibility();
        ofMap.Add(distance);
        (info.SeenFrom ??= new()).Add(new FirstSight(currentMap, distance));
    }

    private void TakeGameObject(ref readonly CreateObject created, SniffObjectInfo info)
    {
        if (created.Rotation != null)
            info.Rotation ??= [created.Rotation->X, created.Rotation->Y, created.Rotation->Z, created.Rotation->W];
        if (created.Values.TryGetGameObjectState(out var state))
        {
            info.GameObjectState ??= (byte)state;
            gameObjectStates[created.Guid] = state;
        }
        if (created.Values.TryGetGuid(UpdateFields.ObjectCreatedBy, out var owner) && !owner.IsEmpty() ||
            created.Values.TryGetGuid(UpdateFields.GameObjectCreatedBy, out owner) && !owner.IsEmpty())
            SetSummoner(info, owner);
    }

    private static void TakeRide(ref readonly CreateObject created, SniffObjectInfo info)
    {
        // (what does not move, e.g. a game object, has it outside of the movement)
        var transport = created.Movement != null ? created.Movement->Transport : created.Transport;
        if (transport == null || transport->TransportGuid.IsEmpty())
            return;
        info.IsPassenger = true;
        if (!IsCreature(transport->TransportGuid) || info.RidesOn != null)
            return;
        info.RidesOn = transport->TransportGuid;
        info.RideSeat = (int)transport->Seat;
    }

    private const uint FirstVersionWithRootingAuras = 4;

    /// <summary>Since 4.x auras which hold somebody root them, too: only what floats as well is made to stay.</summary>
    private SniffMoveState MoveStateOf(MovementUpdate* movement) =>
        new(movement->GravityDisabled, movement->Rooted && (movement->GravityDisabled || ClientMajorVersion < FirstVersionWithRootingAuras));

    private static void TakeController(SniffObjectInfo info, bool byPlayer, long timeMs)
    {
        var isControlled = info.Controlled is [.., { ToMs: null }];
        if (byPlayer && !isControlled)
            info.Controlled.Add(new ControlledTime(timeMs, null));
        else if (!byPlayer && isControlled)
            info.Controlled[^1] = info.Controlled[^1] with { ToMs = timeMs };
    }

    private void TakeLook(ref readonly CreateObject created, SniffObjectInfo info)
    {
        if (created.Values.TryGetInt(UpdateFields.UnitFaction, out var faction))
            info.Faction = faction;
        if (created.Values.TryGetInt(UpdateFields.UnitNpcFlags, out var npcFlags))
            info.NpcFlags = npcFlags;
        if (created.Values.TryGetInt(UpdateFields.UnitDisplayId, out var display))
            info.DisplayId = display;
        if (!IsCreature(created.Guid) || created.Movement == null)
            return;
        info.MoveState ??= MoveStateOf(created.Movement);
        var (mainHand, offHand, ranged) = created.Values.GetVirtualItems((ulong)gameBuild);
        info.Look ??= new SniffCreatureLook((uint)created.Values.GetIntOrDefault(UpdateFields.UnitFaction), (uint)created.Values.GetIntOrDefault(UpdateFields.UnitNpcFlags),
            new EquipmentItems(mainHand ?? 0, offHand ?? 0, ranged ?? 0), created.Movement->WalkSpeed, created.Movement->RunSpeed,
            created.Values.GetIntOrDefault(UpdateFields.UnitMountDisplayId) != 0, (GameDefines.UnitFlags)(uint)created.Values.GetIntOrDefault(UpdateFields.UnitFlags));
        // (a spell can give it another model)
        if (info.DisplayId == created.Values.GetIntOrNull(UpdateFields.UnitNativeDisplayId) && created.Values.TryGetFloat(UpdateFields.UnitCombatReach, out var reach))
            info.ModelSize ??= ModelSize.Of(created.Values.TryGetFloat(UpdateFields.UnitBoundingRadius, out var radius) ? radius : null, reach,
                created.Values.TryGetFloat(UpdateFields.ObjectScale, out var scale) ? scale : 1);
    }

    // ---- changes -----------------------------------------------------------------------------------

    /// <summary>The server changes the other flags on its own.</summary>
    public const GameDefines.UnitFlags ScriptedUnitFlags = GameDefines.UnitFlags.NonAttackable | GameDefines.UnitFlags.ImmuneToPc | GameDefines.UnitFlags.ImmuneToNpc | GameDefines.UnitFlags.Uninteractible;

    private void UnitUpdated(PacketBase basePacket, ref readonly UpdateObject updated)
    {
        var guid = updated.Guid;
        if (updated.Values.TryGetInt(UpdateFields.UnitHealth, out var health) && health == 0 && (updateObjectFollower.GetInt(guid, UpdateFields.UnitHealth) ?? 1) != 0)
        {
            AddWithDistance(basePacket, SniffEventType.Death, guid);
            GetObject(guid, basePacket).DeathPacket = basePacket.Number;
        }
        if (health > 0)
            GetObject(guid, basePacket).DeathPacket = null;

        if (IsCreature(guid) && updated.Values.TryGetGuid(UpdateFields.UnitTarget, out var target) && startTime is { } start)
            Melee.AddTarget(GetObject(guid, basePacket).Guid, Guid(target), (long)(basePacket.Time.ToDateTime() - start).TotalMilliseconds);

        if (updated.Values.TryGetInt(UpdateFields.UnitFlags, out var flags))
        {
            updateObjectFollower.TryGetIntOrDefault(guid, UpdateFields.UnitFlags, out long old);
            var inCombat = (flags & (long)GameDefines.UnitFlags.InCombat) > 0;
            var wasInCombat = (old & (long)GameDefines.UnitFlags.InCombat) > 0;
            if (inCombat && hurtAtFirst.Remove(guid, out var seen) && basePacket.Time.ToDateTime() - seen <= BetweenFights)
                GetObject(guid, basePacket).FoughtAtFirst = true;
            if (wasInCombat != inCombat)
                AddWithDistance(basePacket, inCombat ? SniffEventType.CombatEnter : SniffEventType.CombatExit, guid);
            var (scripted, before) = (flags & (long)ScriptedUnitFlags, old & (long)ScriptedUnitFlags);
            if (scripted != before && IsCreature(guid))
                AddChange(basePacket, SniffEventType.UnitFlagsChanged, guid, scripted, before);
        }

        // the client gets no zeros of a new object, and the same flags again when a fight begins
        if (updated.Values.TryGetInt(UpdateFields.UnitNpcFlags, out var npcFlags) && updateObjectFollower.GetIntOrDefault(guid, UpdateFields.UnitNpcFlags, 0) is var oldNpcFlags && oldNpcFlags != npcFlags)
            AddChange(basePacket, SniffEventType.NpcFlagsChanged, guid, npcFlags, oldNpcFlags);
        if (IsChanged(in updated, UpdateFields.UnitFaction, out var faction))
            AddChange(basePacket, SniffEventType.FactionChanged, guid, faction, updateObjectFollower.GetInt(guid, UpdateFields.UnitFaction));
        if (IsCreature(guid))
        {
            if (updated.Values.TryGetGuid(UpdateFields.UnitCharmedBy, out var controller))
                TakeController(GetObject(guid, basePacket), controller.Type == UniversalHighGuid.Player, TimeOf(basePacket.Time.ToDateTime()));
            ChannelUpdated(basePacket, in updated);
            PostureUpdated(basePacket, in updated);
            EquipmentUpdated(basePacket, in updated);
            if (updated.Values.TryGetInt(UpdateFields.ObjectEntry, out var entry) && entry > 0 && (updateObjectFollower.GetInt(guid, UpdateFields.ObjectEntry) ?? guid.Entry) is var oldEntry && oldEntry != entry)
                AddChange(basePacket, SniffEventType.EntryChanged, guid, entry, oldEntry);
        }
        if (IsChanged(in updated, UpdateFields.UnitDisplayId, out var display))
            Add(basePacket, SniffEventType.DisplayChanged, guid).Id = (uint)display;
        if (health > 0)
            CorrectHealth(basePacket, guid, health, updated.Values.TryGetInt(UpdateFields.UnitMaxHealth, out var newMax) ? newMax
                : updateObjectFollower.GetIntOrDefault(guid, UpdateFields.UnitMaxHealth, 0));
    }

    /// <summary>What was not known before is a change.</summary>
    private bool IsChanged(ref readonly UpdateObject updated, string field, out long value) =>
        updated.Values.TryGetInt(field, out value) && (updateObjectFollower.GetInt(updated.Guid, field) ?? -1) != value;

    /// <summary>The spells which creatures channel right now.</summary>
    private readonly Dictionary<UniversalGuid, uint> channelled = new();

    private void ChannelUpdated(PacketBase basePacket, ref readonly UpdateObject updated)
    {
        if (!updated.Values.TryGetChannelSpell(out var spell))
            return;
        if (spell == 0 && channelled.Remove(updated.Guid, out var ended))
            Add(basePacket, SniffEventType.ChannelEnd, updated.Guid).Spell = ended;
        else if (spell != 0)
            channelled[updated.Guid] = spell;
    }

    /// <summary>The state of its emote and how it stands: absent in the create packet = 0.</summary>
    private void PostureUpdated(PacketBase basePacket, ref readonly UpdateObject updated)
    {
        var guid = updated.Guid;
        if (updated.Values.TryGetInt(UpdateFields.UnitNpcEmoteState, out var emote) &&
            updateObjectFollower.GetIntOrDefault(guid, UpdateFields.UnitNpcEmoteState, 0) is var oldEmote && oldEmote != emote)
        {
            AddChange(basePacket, SniffEventType.EmoteState, guid, emote, oldEmote);
            if (CalmStateOf(in updated) is { } calm)
                Change(calm.Emotes, (uint)emote);
        }

        if (updated.Values.TryGetInt(UpdateFields.UnitBytes1, out var bytes1) &&
            StandStateOf(updateObjectFollower.GetIntOrDefault(guid, UpdateFields.UnitBytes1, 0)) is var oldStandState && oldStandState != StandStateOf(bytes1) &&
            // the dead lie down
            (updated.Values.TryGetInt(UpdateFields.UnitHealth, out var health) ? health : updateObjectFollower.GetIntOrDefault(guid, UpdateFields.UnitHealth, 1)) != 0)
        {
            AddChange(basePacket, SniffEventType.StandState, guid, StandStateOf(bytes1), oldStandState);
            if (CalmStateOf(in updated) is { } calm)
                Change(calm.StandStates, StandStateOf(bytes1));
        }

        void Change(UsualValue usual, uint value)
        {
            if (Guid(guid) is { } hit && IsAnswerToPlayer(hit, TimeOf(basePacket.Time.ToDateTime())))
                usual.Settle();
            else
                usual.Change(value, basePacket.Time.ToDateTime());
        }
    }

    /// <returns>null = it fights, or it was never seen alive and out of combat</returns>
    private SniffCreatureState? CalmStateOf(ref readonly UpdateObject updated)
    {
        // a creature stops what it does in the same packet in which its fight starts
        var flags = updated.Values.TryGetInt(UpdateFields.UnitFlags, out var changed) ? changed : 0;
        flags |= updateObjectFollower.GetIntOrDefault(updated.Guid, UpdateFields.UnitFlags, 0);
        return (flags & (long)GameDefines.UnitFlags.InCombat) != 0 ? null : Objects.GetValueOrDefault(updated.Guid)?.State;
    }

    private void EquipmentUpdated(PacketBase basePacket, ref readonly UpdateObject updated)
    {
        var (mainHand, offHand, ranged) = updated.Values.GetVirtualItems((ulong)gameBuild);
        if (mainHand == null && offHand == null && ranged == null)
            return;
        var fields = updated.Values.GetVirtualItemFields((ulong)gameBuild);
        var guid = updated.Guid;
        var before = new EquipmentItems(Held(fields.MainHand), Held(fields.OffHand), Held(fields.Ranged));
        var after = new EquipmentItems(mainHand ?? before.MainHand, offHand ?? before.OffHand, ranged ?? before.Ranged);
        if (after != before)
            Add(basePacket, SniffEventType.EquipmentChanged, guid).Equipment = after;

        uint Held(string field) => (uint)updateObjectFollower.GetIntOrDefault(guid, field, 0);
    }

    private static byte StandStateOf(long bytes1) => (byte)bytes1;
}
