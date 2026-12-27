using System;
using WDE.Common.Database;
using WDE.PacketViewer.Utils;
using WDE.QueryGenerators.Base;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <content>What appears, disappears and changes.</content>
public unsafe partial class SniffEventCollector
{
    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketAIReaction packet)
    {
        Add(basePacket, SniffEventType.AiReaction, packet.UnitGuid).Text = packet.Reaction.ToString();
        return base.Process(in basePacket, in packet);
    }

    private static void SetSummoner(SniffObjectInfo info, UniversalGuid summoner)
    {
        info.SummonedBy = summoner.ToHexString();
        info.SummonedByPlayer = summoner.Type == UniversalHighGuid.Player;
    }

    private static void TakeInitialState(PacketBase basePacket, ref readonly CreateObject created, SniffObjectInfo info, bool spawned)
    {
        if (created.Values.TryGetGuid("UNIT_FIELD_SUMMONEDBY", out var summoner) && !summoner.IsEmpty())
            SetSummoner(info, summoner);
        else if (created.Values.TryGetGuid("UNIT_FIELD_CREATEDBY", out var creator) && !creator.IsEmpty())
            SetSummoner(info, creator);
        if (created.Values.TryGetInt("UNIT_CREATED_BY_SPELL", out var spell) && spell > 0)
            info.CreatedBySpell = (uint)spell;

        if (info.State != null || spawned)
            return;
        // absent = 0 in a create packet, but a creature without health is a corpse
        if (created.Values.GetIntOrDefault("UNIT_FIELD_HEALTH") <= 0 ||
            (created.Values.GetIntOrDefault("UNIT_FIELD_FLAGS") & (long)GameDefines.UnitFlags.InCombat) != 0)
            return;
        var bytes1 = created.Values.GetIntOrDefault("UNIT_FIELD_BYTES_1");
        var bytes2 = created.Values.GetIntOrDefault("UNIT_FIELD_BYTES_2");
        info.State = new SniffCreatureState
        {
            Time = basePacket.Time.ToDateTime(),
            Packet = basePacket.Number,
            Emote = (uint)created.Values.GetIntOrDefault("UNIT_NPC_EMOTESTATE"),
            Mount = (uint)created.Values.GetIntOrDefault("UNIT_FIELD_MOUNTDISPLAYID"),
            StandState = (byte)(bytes1 & 0xFF),
            VisFlags = (byte)((bytes1 >> 16) & 0xFF),
            AnimTier = (byte)((bytes1 >> 24) & 0xFF),
            Sheath = (byte)(bytes2 & 0xFF),
            PvP = (byte)((bytes2 >> 8) & 0xFF)
        };
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketUpdateObject packet)
    {
        if (packet.MapId != 0)
            currentMap = (int)packet.MapId;

        foreach (ref readonly var destroyed in packet.Destroyed.AsSpan())
        {
            if (destroyed.Guid.Type is UniversalHighGuid.Item or UniversalHighGuid.DynamicObject or UniversalHighGuid.Transport)
                continue;
            var time = Add(basePacket, SniffEventType.Despawn, destroyed.Guid).TimeMs;
            var info = GetObject(destroyed.Guid, basePacket);
            info.DespawnPacket = basePacket.Number;
            objectPhases.Left(destroyed.Guid, time);
            info.Phases = objectPhases.PhasesOf(destroyed.Guid);
        }

        foreach (ref readonly var outOfRange in packet.OutOfRange.AsSpan())
        {
            if (outOfRange.Guid.Type is UniversalHighGuid.Item or UniversalHighGuid.DynamicObject or UniversalHighGuid.Transport)
                continue;
            objectPhases.Left(outOfRange.Guid, Add(basePacket, SniffEventType.OutOfRange, outOfRange.Guid).TimeMs);
            if (Objects.TryGetValue(outOfRange.Guid, out var gone))
                gone.Phases = objectPhases.PhasesOf(outOfRange.Guid);
        }

        foreach (ref readonly var created in packet.Created.AsSpan())
        {
            if (created.Guid.Type is UniversalHighGuid.Item or UniversalHighGuid.DynamicObject or UniversalHighGuid.Transport)
                continue;
            bool spawned = created.CreateType != CreateObjectType.InRange;
            // (the guids of pets don't have it on old clients)
            if (created.Guid.Entry == 0 && created.Guid.Type is UniversalHighGuid.Pet && created.Values.TryGetInt("OBJECT_FIELD_ENTRY", out var entry))
                GetObject(created.Guid, basePacket).Entry = (uint)entry;
            var e = Add(basePacket, spawned ? SniffEventType.Spawn : SniffEventType.InRange, created.Guid);
            Vec3? pos = created.Movement != null ? created.Movement->Position : created.Stationary != null ? created.Stationary->Position : null;
            float? o = created.Movement != null ? created.Movement->Orientation : created.Stationary != null ? created.Stationary->Orientation : null;
            if (pos.HasValue)
                e.Position = Vec(pos.Value);
            e.Orientation = o;
            var despawnIn = despawnDetector.GetSpawnLength(created.Guid, basePacket.Number);
            if (despawnIn.HasValue)
                e.DurationMs = (uint)Math.Max(0, despawnIn.Value.TotalMilliseconds);

            var info = GetObject(created.Guid, basePacket);
            objectPhases.Appeared(created.Guid, e.TimeMs);
            info.Phases = objectPhases.PhasesOf(created.Guid);
            info.Spawned |= spawned;
            if (!spawned)
            {
                info.TimesInRange++;
                // (who stands on a ship is told from that; a place which is not fresh says nothing)
                bool onTransport = created.Movement != null ? created.Movement->Transport != null : created.Transport != null;
                if (pos.HasValue && !onTransport && (pos.Value.X != 0 || pos.Value.Y != 0 || pos.Value.Z != 0) &&
                    (basePacket.Time.ToDateTime() - playerAtTime).TotalMilliseconds <= FreshPlaceMs)
                {
                    float distance = System.Numerics.Vector2.Distance(new System.Numerics.Vector2(pos.Value.X, pos.Value.Y),
                        new System.Numerics.Vector2(playerAt.X, playerAt.Y));
                    if (!VisibilityOfMaps.TryGetValue(currentMap, out var ofMap))
                        VisibilityOfMaps[currentMap] = ofMap = new Processing.Processors.Utils.SniffVisibility();
                    ofMap.Add(distance);
                    (info.SeenFrom ??= new()).Add((currentMap, distance));
                }
            }
            if (created.Guid.Type == UniversalHighGuid.GameObject)
            {
                if (created.Rotation != null)
                    info.Rotation ??= new[] { created.Rotation->X, created.Rotation->Y, created.Rotation->Z, created.Rotation->W };
                if (created.Values.TryGetGameObjectState(out var createdState))
                {
                    info.GameObjectState ??= (byte)createdState;
                    gameObjectStates[created.Guid] = createdState;
                }
                if (created.Values.TryGetGuid("OBJECT_FIELD_CREATED_BY", out var owner) && !owner.IsEmpty() ||
                    created.Values.TryGetGuid("GAMEOBJECT_FIELD_CREATED_BY", out owner) && !owner.IsEmpty())
                    SetSummoner(info, owner);
            }
            if (created.Movement != null && created.Movement->Transport != null && !created.Movement->Transport->TransportGuid.IsEmpty())
            {
                info.IsPassenger = true;
                if (created.Movement->Transport->TransportGuid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle && info.RidesOn == null)
                {
                    info.RidesOn = created.Movement->Transport->TransportGuid;
                    info.RideSeat = (int)created.Movement->Transport->Seat;
                }
            }
            if (created.Guid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle)
            {
                TakeInitialState(basePacket, in created, info, spawned);
                // its script lets it go in the moment of its spawn
                if (spawned && created.Movement != null && created.Movement->SplineData != null && created.Movement->SplineData->MoveData != null)
                    AddMove(basePacket, created.Guid);
            }
            if (info.FirstPosition == null && pos.HasValue)
            {
                info.FirstPosition = Vec(pos.Value);
                info.FirstOrientation = o;
            }
            info.Map ??= currentMap >= 0 ? currentMap : null;
            if (created.Values.TryGetInt("UNIT_FIELD_FACTIONTEMPLATE", out var faction))
                info.Faction = faction;
            if (created.Values.TryGetInt("UNIT_NPC_FLAGS", out var npcFlags))
                info.NpcFlags = npcFlags;
            if (created.Values.TryGetInt("UNIT_FIELD_DISPLAYID", out var display))
                info.DisplayId = display;
            if (created.Guid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle && created.Movement != null)
            {
                var (mainHand, offHand, ranged) = created.Values.GetVirtualItems((ulong)gameBuild);
                info.Look ??= new SniffCreatureLook((uint)created.Values.GetIntOrDefault("UNIT_FIELD_FACTIONTEMPLATE"), (uint)created.Values.GetIntOrDefault("UNIT_NPC_FLAGS"),
                    new EquipmentItems(mainHand ?? 0, offHand ?? 0, ranged ?? 0), created.Movement->WalkSpeed, created.Movement->RunSpeed);
            }
        }

        foreach (ref readonly var updated in packet.Updated.AsSpan())
        {
            if (updated.Guid.Type is UniversalHighGuid.Item or UniversalHighGuid.DynamicObject)
                continue;
            if (updated.Guid.Type is UniversalHighGuid.GameObject or UniversalHighGuid.Transport)
            {
                if (updated.Values.TryGetGameObjectState(out var newState))
                    GameObjectStateChanged(basePacket, updated.Guid, newState);
                continue;
            }
            if (updated.Values.TryGetInt("UNIT_FIELD_HEALTH", out var hp) && hp == 0 &&
                (updateObjectFollower.GetInt(updated.Guid, "UNIT_FIELD_HEALTH") ?? 1) != 0)
                Add(basePacket, SniffEventType.Death, updated.Guid);

            if (hp > 0)
                CorrectHealth(basePacket, updated.Guid, hp, updated.Values.TryGetInt("UNIT_FIELD_MAXHEALTH", out var newMax) ? newMax
                    : updateObjectFollower.GetIntOrDefault(updated.Guid, "UNIT_FIELD_MAXHEALTH", 0));

            if (updated.Values.TryGetInt("UNIT_FIELD_FLAGS", out var unitFlags))
            {
                updateObjectFollower.TryGetIntOrDefault(updated.Guid, "UNIT_FIELD_FLAGS", out long old);
                var inCombat = (unitFlags & (long)GameDefines.UnitFlags.InCombat) > 0;
                var wasInCombat = (old & (long)GameDefines.UnitFlags.InCombat) > 0;
                if (wasInCombat && !inCombat)
                    Add(basePacket, SniffEventType.CombatExit, updated.Guid);
                else if (!wasInCombat && inCombat)
                    Add(basePacket, SniffEventType.CombatEnter, updated.Guid);
            }

            if (updated.Values.TryGetInt("UNIT_NPC_FLAGS", out var newNpcFlags) &&
                (updateObjectFollower.GetInt(updated.Guid, "UNIT_NPC_FLAGS") ?? -1) != newNpcFlags)
                AddChange(basePacket, SniffEventType.NpcFlagsChanged, updated.Guid, newNpcFlags,
                    updateObjectFollower.GetIntOrDefault(updated.Guid, "UNIT_NPC_FLAGS", 0)); // the client gets no zeros of a new object

            if (updated.Values.TryGetInt("UNIT_FIELD_FACTIONTEMPLATE", out var newFaction) &&
                (updateObjectFollower.GetInt(updated.Guid, "UNIT_FIELD_FACTIONTEMPLATE") ?? -1) != newFaction)
                AddChange(basePacket, SniffEventType.FactionChanged, updated.Guid, newFaction, updateObjectFollower.GetInt(updated.Guid, "UNIT_FIELD_FACTIONTEMPLATE"));

            if (updated.Guid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle)
            {
                // absent in the create packet = 0
                if (updated.Values.TryGetInt("UNIT_NPC_EMOTESTATE", out var emoteState) &&
                    updateObjectFollower.GetIntOrDefault(updated.Guid, "UNIT_NPC_EMOTESTATE", 0) is var oldEmoteState && oldEmoteState != emoteState)
                    AddChange(basePacket, SniffEventType.EmoteState, updated.Guid, emoteState, oldEmoteState);

                if (updated.Values.TryGetInt("UNIT_FIELD_BYTES_1", out var bytes1) &&
                    (updateObjectFollower.GetIntOrDefault(updated.Guid, "UNIT_FIELD_BYTES_1", 0) & 0xFF) is var oldStandState && oldStandState != (bytes1 & 0xFF) &&
                    // the dead lie down
                    (updated.Values.TryGetInt("UNIT_FIELD_HEALTH", out var health) ? health : updateObjectFollower.GetIntOrDefault(updated.Guid, "UNIT_FIELD_HEALTH", 1)) != 0)
                    AddChange(basePacket, SniffEventType.StandState, updated.Guid, bytes1 & 0xFF, oldStandState);
            }

            if (updated.Values.TryGetInt("UNIT_FIELD_DISPLAYID", out var newDisplay) &&
                (updateObjectFollower.GetInt(updated.Guid, "UNIT_FIELD_DISPLAYID") ?? -1) != newDisplay)
                Add(basePacket, SniffEventType.DisplayChanged, updated.Guid).Id = (uint)newDisplay;
        }
        return base.Process(in basePacket, in packet);
    }
}
