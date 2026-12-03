using System.Diagnostics.CodeAnalysis;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Utils;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;
using WowPacketParser.Proto.Processing;

namespace WDE.SniffRenderer.Rendering;

/// <summary>
/// Pure proto -> <see cref="SniffReplay"/> converter. Reads a stream of parsed sniff packets
/// (<see cref="PacketHolder"/>) and builds the render-friendly time-series model, with no
/// dependency on TheEngine / Avalonia / the editor UI. This is the piece meant to run behind
/// the ASP.NET conversion service; the WDE editor wraps it in a thin <c>IPacketDocumentDumper</c>.
/// </summary>
public class SniffReplayBuilder : PacketProcessor<bool>
{
    private readonly IAuraSlotTracker auraSlotTracker;
    private readonly IDbcSpellService spellService;
    private readonly ICachedDatabaseProvider cachedDatabase;
    // chained: the same mature movement segmentation the 2D sniff-paths exporter uses (combat
    // filtering, pause splitting, randomness detection) - its result lands in SniffReplay.Movements
    private readonly IWaypointProcessor waypointProcessor;
    private DateTime startTime;
    private SniffReplay reply = new();
    private UniversalGuid charmedGuid;

    public SniffReplayBuilder(IAuraSlotTracker auraSlotTracker,
        IDbcSpellService spellService,
        ICachedDatabaseProvider cachedDatabase,
        IWaypointProcessor waypointProcessor)
    {
        this.auraSlotTracker = auraSlotTracker;
        this.spellService = spellService;
        this.cachedDatabase = cachedDatabase;
        this.waypointProcessor = waypointProcessor;
    }

    /// <summary>
    /// Finalizes the replay (folds in the chained waypoint-processor movement segmentation) and
    /// returns the built model. Call once after all packets have been processed.
    /// </summary>
    public SniffReplay BuildReplay()
    {
        reply.Movements = waypointProcessor.State;
        foreach (var guid in waypointProcessor.State.Keys)
            reply.MovementRandomness[guid] = waypointProcessor.RandomMovementPacketRatio(guid);
        return reply;
    }

    public override void Initialize(ulong gameBuild)
    {
        base.Initialize(gameBuild);
        waypointProcessor.Initialize(gameBuild);
    }

    private bool TryGetObject(UniversalGuid guid, [NotNullWhen(true)] out SniffObject? sniffObject)
    {
        if (reply.AllObjects.TryGetValue(guid, out sniffObject))
            return true;
        sniffObject = null;
        return false;
    }

    private SniffObject GetOrCreateObject(UniversalGuid guid)
    {
        if (!reply.AllObjects.TryGetValue(guid, out var sniffObject))
        {
            sniffObject = new SniffObject();
            reply.AllObjects[guid] = sniffObject;
        }
        return sniffObject;
    }

    public override bool Process(ref readonly PacketHolder packet)
    {
        auraSlotTracker.Process(in packet);
        waypointProcessor.Process(in packet);
        if (startTime == default)
        {
            startTime = packet.BaseData.Time.ToDateTime();
        }
        var time = (long)(packet.BaseData.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PacketId.Add(time, packet.BaseData.Number);
        reply.MaxMilliseconds = (long)(packet.BaseData.Time.ToDateTime() - startTime).TotalMilliseconds;
        return base.Process(in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientMove packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerGuid = packet.Mover;
        var newPos = new Vector3(packet.Position.X, packet.Position.Y, packet.Position.Z);
        if (!TryGetObject(reply.PlayerGuid, out var obj))
        {
            // player didn't sniff from the beginning :/ so let's fake create an object
            obj = GetOrCreateObject(reply.PlayerGuid);
            obj.Exists.Add(time, true);
            obj.Model.Add(time, 6074 /* the most basic human model lol */);
        }
        var oldPos = obj.Position.LastValue;
        var dirVector = newPos - oldPos;
        if (dirVector.Length() > 0.01f)
        {
            dirVector /= dirVector.Length();
            obj.Orientation.Add(time, (float)Math.Atan2(dirVector.Y, dirVector.X));
        }
        obj.Position.Add(time, newPos);

        if (charmedGuid != default && TryGetObject(charmedGuid, out var charmedUnit))
        {
            if (charmedUnit.Position.LastValue is { } charmedOldPos)
            {
                dirVector = newPos - charmedOldPos;
                if (dirVector.Length() > 0.01f)
                {
                    dirVector /= dirVector.Length();
                }
                charmedUnit.Orientation.Add(time, (float)Math.Atan2(dirVector.Y, dirVector.X));
            }
            charmedUnit.Position.Add(time, newPos);
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketInitWorldStates packet)
    {
        SetMap((long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds, packet.MapId);
        return base.Process(in basePacket, in packet);
    }

    private void SetMap(long time, int mapId)
    {
        if (!reply.HasMapInfo || reply.MapId.LastValue != mapId)
            reply.MapId.Add(time, mapId);
    }

    protected override unsafe bool Process(ref readonly PacketBase basePacket, ref readonly PacketUpdateObject packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        // older clients have no map id in the update (the parser leaves 0, which is also a real map) - only a
        // non zero id says something
        if (packet.MapId != 0)
            SetMap(time, (int)packet.MapId);
        foreach (ref var create in packet.Created.AsSpan())
        {
            if (create.Guid.Type is UniversalHighGuid.Vehicle
                or UniversalHighGuid.Creature
                or UniversalHighGuid.Player
                or UniversalHighGuid.GameObject)
            {
                var obj = GetOrCreateObject(create.Guid);
                obj.Exists.Add(time, true);
                if (create.Movement != null)
                {
                    obj.Position.Add(time, new Vector3(create.Movement->Position.X, create.Movement->Position.Y, create.Movement->Position.Z));
                    obj.Orientation.Add(time, create.Movement->Orientation);
                    if (create.Movement->Transport != null &&
                        create.Movement->Transport->TransportGuid.Type is UniversalHighGuid.Vehicle)
                    {
                        obj.Vehicle.Add(time, (create.Movement->Transport->TransportGuid, (int)create.Movement->Transport->Seat, create.Movement->Transport->Position.ToVector4()));
                    }
                }

                if (create.Vehicle != null && create.Vehicle->VehicleId != 0)
                {
                    obj.VehicleId.Add(time, (uint)create.Vehicle->VehicleId);
                }

                ProcessUpdates(time, create.Guid, obj, create.Values);
            }
        }

        void ProcessRemove(UniversalGuid guid)
        {
            if (guid.Type is UniversalHighGuid.Vehicle
                or UniversalHighGuid.Creature
                or UniversalHighGuid.Player
                or UniversalHighGuid.GameObject)
            {
                if (!TryGetObject(guid, out var obj))
                    return;
                obj.Exists.Add(time, false);
                if (charmedGuid == guid)
                {
                    charmedGuid = default;
                }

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
            if (update.Guid.Type is UniversalHighGuid.Vehicle
                or UniversalHighGuid.Creature
                or UniversalHighGuid.Player
                or UniversalHighGuid.GameObject)
            {
                if (!TryGetObject(update.Guid, out var obj))
                    continue;
                ProcessUpdates(time, update.Guid, obj, update.Values);
            }
        }
        return base.Process(in basePacket, in packet);
    }

    private void ProcessUpdates(long time, UniversalGuid unitGuid, SniffObject obj, UpdateValues values)
    {
        if (values.TryGetInt("GAMEOBJECT_DISPLAYID", out var goDisplayId))
        {
            obj.Model.Add(time, (int)goDisplayId);
        }
        if (values.TryGetInt("UNIT_FIELD_DISPLAYID", out var displayId))
        {
            if (unitGuid.Type == UniversalHighGuid.Player)
            {
                // I can't render real player models, so let's use a fake one
                obj.Model.Add(time, 6074);
            }
            else
                obj.Model.Add(time, (int)displayId);
        }
        if (values.TryGetInt("UNIT_FIELD_HEALTH", out var health))
        {
            obj.IsDead.Add(time, health == 0);
        }
        if (values.TryGetInt("UNIT_FIELD_FLAGS", out var unitFlags))
        {
            obj.IsInCombat.Add(time, (unitFlags & (int)GameDefines.UnitFlags.InCombat) != 0);
        }
        if (values.TryGetInt("UNIT_NPC_EMOTESTATE", out var emoteState))
        {
            obj.EmoteState.Add(time, (int)emoteState);
        }
        if (values.TryGetInt("UNIT_FIELD_BYTES_1", out var bytes1Value))
        {
            var bytes1 = bytes1Value.SplitBytes1();
            obj.StandState.Add(time, bytes1.standState);
        }
        if (values.TryGetInt("UNIT_FIELD_MOUNTDISPLAYID", out var mountDisplayId))
        {
            obj.Mount.Add(time, (0, (uint)mountDisplayId));
        }
        if (values.TryGetGuid("UNIT_FIELD_CREATEDBY", out var charmedBy))
        {
            if (reply.PlayerGuid == charmedBy)
            {
                charmedGuid = unitGuid;
            }
            else if (charmedBy == default && charmedGuid == unitGuid)
            {
                charmedGuid = default;
            }
        }
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlayerLogin packet)
    {
        reply.PlayerGuid = packet.PlayerGuid;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketChat packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!TryGetObject(packet.Sender, out var obj))
            return false;
        obj.Chats.Add(time, new ChatMessage(basePacket.Number, packet.Text.ToString() ?? "", (CreatureTextType)packet.Type));
        obj.Chats.Add(time + 5000, default);
        return base.Process(in basePacket, in packet);
    }

    protected override unsafe bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellStart packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (packet.Data == null || !TryGetObject(packet.Data->Caster, out var obj))
            return false;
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
        obj.IsCastingSpell.Add(time, false);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellFailure packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!TryGetObject(packet.Caster, out var obj))
            return false;
        obj.IsCastingSpell.Add(time, false);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketMonsterMove packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;

        if (!TryGetObject(packet.Mover, out var obj))
            return false;

        obj.Position.Add(time, packet.Position.ToVector3());

        var points = packet.PackedPoints.Count > 0 ? packet.PackedPoints : packet.Points;
        if (packet.Flags.HasFlagFast(UniversalSplineFlag.TransportEnter))
        {
            if (packet.TransportGuid.Type is UniversalHighGuid.Vehicle)
            {
                obj.Vehicle.Add(time, (packet.TransportGuid, packet.VehicleSeat, packet.Points.Count > 0 ? new Vector4(packet.Points[0].ToVector3(), 0) : default));
            }
        }
        else if (packet.Flags.HasFlagFast(UniversalSplineFlag.TransportExit))
        {
            obj.Vehicle.Add(time, default);
        }
        else if (points.Count > 0 && packet.MoveTime > 0)
        {
            float totalDistance = packet.Position.TotalDistance(points, packet.Points[^1]);
            float moveTime = packet.MoveTime;
            var yardPerSecond = totalDistance / (moveTime / 1000.0f);
            obj.IsRunning.Add(time, yardPerSecond > 7.0f);

            if (totalDistance > 0)
            {
                float distance = 0;
                Vector3 previous = packet.Position.ToVector3();
                foreach (var point in points.AsSpan())
                {
                    var dirVector = (point.ToVector3() - previous);
                    var distanceFromPrevious = dirVector.Length();
                    var t = distance / totalDistance;
                    obj.Orientation.Add((long)(time + t * moveTime), (float)Math.Atan2(dirVector.Y, dirVector.X));
                    distance += distanceFromPrevious;
                    t = distance / totalDistance;
                    obj.Position.Add((long)(time + t * moveTime), point.ToVector3());
                    previous = point.ToVector3();
                }

                if (packet.PackedPoints.Count > 0)
                {
                    // packet.Points[^1] is the final position
                    obj.Position.Add((long)(time + moveTime), packet.Points[^1].ToVector3());
                }
            }
        }

        if (packet.FacingCase == PacketMonsterMove.FacingOneofCase.LookOrientation)
        {
            obj.Orientation.Add(time + packet.MoveTime, packet.LookOrientation);
        }
        else if (packet.FacingCase == PacketMonsterMove.FacingOneofCase.LookPosition ||
                 packet.FacingCase == PacketMonsterMove.FacingOneofCase.LookTarget)
        {
            Vector3? lookPosition = null;
            if (packet.FacingCase == PacketMonsterMove.FacingOneofCase.LookTarget)
            {
                if (TryGetObject(packet.LookTarget.Target, out var target))
                {
                    lookPosition = target.Position.GetValueAt(time);
                }
            }
            else
            {
                lookPosition = packet.LookPosition.ToVector3();
            }
            if (lookPosition.HasValue)
            {
                var dirVector = lookPosition.Value - packet.Position.ToVector3();
                dirVector /= dirVector.Length();
                obj.Orientation.Add(time + packet.MoveTime, (float)Math.Atan2(dirVector.Y, dirVector.X));
            }
        }

        return base.Process(in basePacket, in packet);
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

        foreach (ref var update in packet.Updates.AsSpan())
        {
            if (!update.Remove && update.Spell == 29266 /* permanent feign death */)
            {
                obj.StandState.Add(time, 7 /* dead */);
            }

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

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketEmote packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;

        if (!TryGetObject(packet.Sender, out var obj))
            return false;

        obj.OneShotEmotes.Add(time, new OneShotEmote(basePacket.Number, packet.Emote));

        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPhaseShift packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        List<uint> phases = new();
        foreach (var phase in packet.Phases.AsSpan())
            phases.Add(phase);
        phases.Sort();
        reply.Phases.Add(time, phases);
        return base.Process(in basePacket, in packet);
    }

    private Dictionary<uint, string> lastGossipOptions = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipMessage packet)
    {
        lastGossipOptions.Clear();
        foreach (ref var option in packet.Options.AsSpan())
        {
            lastGossipOptions[option.OptionIndex] = option.Text.ToString() ?? "";
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipSelect packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (lastGossipOptions.TryGetValue(packet.OptionId, out var text))
        {
            reply.PlayerUpdates.Add(time, PlayerUpdate.GossipSelected(basePacket.Number, text));
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellClick packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverAcceptQuest packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.Add(time, PlayerUpdate.QuestAccepted(basePacket.Number, packet.QuestId));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverQuestComplete packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.Add(time, PlayerUpdate.QuestRewarded(basePacket.Number, packet.QuestId));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestComplete packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.Add(time, PlayerUpdate.QuestCompleted(basePacket.Number, packet.QuestId));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestFailed packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.Add(time, PlayerUpdate.QuestFailed(basePacket.Number, packet.QuestId));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestAddKillCredit packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientUseItem packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.Add(time, PlayerUpdate.UseItem(basePacket.Number, packet.SpellId));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientUseGameObject packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.Add(time, PlayerUpdate.UseGameObject(basePacket.Number, packet.GameObject));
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
