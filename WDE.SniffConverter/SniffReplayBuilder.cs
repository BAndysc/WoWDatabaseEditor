using System.Diagnostics.CodeAnalysis;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Utils;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;
using WowPacketParser.Proto.Processing;

using WDE.PacketViewer.Processing.Processors.Utils;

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
    private readonly SniffSpellCastBuilder spellCasts = new();
    private readonly SniffSpellAreaBuilder spellAreas = new();
    // only a part of the sniff is replayed: who is in it, and is the packet which is read now in it
    private readonly SniffReplayActors actors = new();
    private bool hasOtherPackets;
    private bool isInReplay;
    // what begins in the part of the sniff (a way, a line, a cast) goes on after its last packet, but not for ever
    private const long LongestAfterPart = 60_000;
    private long goesOnUntil;
    private ulong gameBuild;
    // the packet updates more than one object, which have nothing to do with each other
    private bool isOfMany;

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
    /// <param name="isHidden">Of the replay of a part: whom it leaves out on purpose, even when others deal with them</param>
    /// <param name="isNamed">Whom the replayed part wants, null = it doesn't name anybody</param>
    public SniffReplay BuildReplay(Func<UniversalGuid, bool>? isHidden = null, Func<UniversalGuid, bool>? isNamed = null)
    {
        if (hasOtherPackets)
            reply.MaxMilliseconds = Math.Clamp(goesOnUntil, reply.MaxMilliseconds, reply.MaxMilliseconds + LongestAfterPart);
        // who still goes round when the sniff ends
        while (rounds.Count > 0)
        {
            using var any = rounds.Keys.GetEnumerator();
            any.MoveNext();
            EndRounds(any.Current, reply.MaxMilliseconds);
        }
        FindUnknownLooks();
        FindMirroredLooks();
        if (hasOtherPackets)
            actors.RemoveOthers(reply, isHidden, isNamed);
        reply.Movements = waypointProcessor.State;
        reply.SpellCasts = spellCasts.Casts; // starts come in packet order, so already sorted
        FindChannelTargets();
        reply.SpellAreas = spellAreas.Areas;
        reply.SpellVisuals.Sort(static (a, b) => a.Time.CompareTo(b.Time)); // some of them start later than they are told
        foreach (var guid in waypointProcessor.State.Keys)
            reply.MovementRandomness[guid] = waypointProcessor.RandomMovementPacketRatio(guid);
        return reply;
    }

    public override void Initialize(ulong gameBuild)
    {
        base.Initialize(gameBuild);
        waypointProcessor.Initialize(gameBuild);
        this.gameBuild = gameBuild;
    }

    private bool TryGetObject(UniversalGuid guid, [NotNullWhen(true)] out SniffObject? sniffObject)
    {
        if (isInReplay)
            AddActor(guid); // known or not: they can be shown later
        if (reply.AllObjects.TryGetValue(guid, out sniffObject))
            return true;
        sniffObject = null;
        return false;
    }

    private void AddActor(UniversalGuid guid)
    {
        if (isOfMany)
            actors.AddOneOfMany(guid);
        else
            actors.Add(guid);
    }

    // some are told to speak right before the server shows them
    private void AddSaidBefore(UniversalGuid guid, SniffObject speaker)
    {
        foreach (var chat in reply.UnseenChats)
            if (chat.Speaker.Equals(guid))
                AddChat(speaker, chat.Time, chat.Message);
        reply.UnseenChats.RemoveAll(chat => chat.Speaker.Equals(guid));
    }

    private static void AddChat(SniffObject speaker, long time, in ChatMessage message)
    {
        if (IsSaidAlready(speaker, time, message.Text))
            return;
        // (two lines at once are both said)
        if (speaker.Chats.Count > 1 && speaker.Chats.LastValue.IsEmpty && speaker.Chats.LastTimestamp >= time)
            speaker.Chats.RemoveLast();
        speaker.Chats.AddEvent(time, message);
        speaker.Chats.Add(time + Math.Clamp(3000 + message.Text.Length * 55, 5000, 15000), default); // long enough to be read
    }

    /// <summary>The server sends one line several times when it goes to several channels, e.g. an achievement to
    /// those around and to the guild.</summary>
    private static bool IsSaidAlready(SniffObject speaker, long time, string text) =>
        speaker.Chats.Count > 1 && speaker.Chats.GetEntry(speaker.Chats.Count - 2) is var last &&
        time - last.Time <= SameLineMs && last.Value.Text == text;

    private const long SameLineMs = 100;

    private SniffObject GetOrCreateObject(UniversalGuid guid)
    {
        if (isInReplay)
            AddActor(guid);
        if (!reply.AllObjects.TryGetValue(guid, out var sniffObject))
        {
            sniffObject = new SniffObject();
            reply.AllObjects[guid] = sniffObject;
            AddSaidBefore(guid, sniffObject);
        }
        return sniffObject;
    }

    // the most basic human
    private const int UnknownPlayerModel = 6074;
    // the player moved, but the server didn't show how they look yet
    private bool playerLookIsUnknown;

    /// <summary>Somebody the server tells of, but never showed: the sniff began when the player saw them already. They
    /// are there from its beginning then, not from their first word. How they look is found at the end, see
    /// <see cref="FindUnknownLooks"/>.</summary>
    private SniffObject AddSeenBefore(UniversalGuid guid, long time)
    {
        var obj = GetOrCreateObject(guid);
        obj.Entry = guid.Entry;
        // (after a new map all is shown anew: who was not is new for some other reason)
        obj.Exists.Add(lastPlayerCreate == long.MinValue ? 0 : time, true);
        return obj;
    }

    private void FindMirroredLooks()
    {
        foreach (var (guid, image) in reply.AllObjects)
        {
            if (!IsCreature(guid.Type) || image.CreatedBy.Type is not UniversalHighGuid.Player ||
                !reply.AllObjects.TryGetValue(image.CreatedBy, out var player) || player.Appearance.Count == 0)
                continue;
            for (int i = 0; i < image.IsMirrorImage.Count; ++i)
            {
                var (time, isImage) = image.IsMirrorImage.GetEntry(i);
                // (a copy: what the player changes later is not on the image)
                image.Appearance.Add(time, isImage ? player.Appearance.GetValueAt(time) : null);
            }
        }
    }

    private void FindUnknownLooks()
    {
        Dictionary<uint, SniffObject>? sameEntry = null;
        foreach (var (guid, obj) in reply.AllObjects)
        {
            if (obj.Model.Count > 0 || !IsCreature(guid.Type) || guid.Entry == 0 || obj.Exists.FirstTimestamp is not { } since)
                continue;
            if (sameEntry == null)
            {
                sameEntry = new();
                foreach (var (other, seen) in reply.AllObjects)
                    if (seen.Model.Count > 0 && IsCreature(other.Type))
                        sameEntry.TryAdd(other.Entry, seen);
            }
            // as another one of them looked, else as the database has it
            if (sameEntry.TryGetValue(guid.Entry, out var same))
            {
                obj.Model.Add(since, same.Model.GetEntry(0).Value);
                if (obj.Scale.Count == 0 && same.Scale.Count > 0)
                    obj.Scale.Add(since, same.Scale.GetEntry(0).Value);
                if (obj.VirtualItems.Count == 0 && same.VirtualItems.Count > 0)
                    obj.VirtualItems.Add(since, same.VirtualItems.GetEntry(0).Value);
            }
            else if (cachedDatabase.GetCachedCreatureTemplate(guid.Entry) is { ModelsCount: > 0 } template)
                obj.Model.Add(since, (int)template.GetModel(0));
        }
    }

    /// <summary>A packet which is not in the replayed part of the sniff. It says how somebody looks, where they are, on
    /// what they ride: that is true in the part too. What it tells to happen is not replayed.</summary>
    public void ProcessOther(ref readonly PacketHolder packet)
    {
        hasOtherPackets = true;
        Read(in packet, false);
    }

    /// <summary>Is a packet after the last one of the part still of use? As long as something of the part goes on, and
    /// until the player says where they are.</summary>
    public bool WantsOther(ref readonly PacketHolder packet)
    {
        var time = (long)(packet.BaseData.Time.ToDateTime() - startTime).TotalMilliseconds;
        bool isPlayerPlaced = reply.AllObjects.TryGetValue(reply.PlayerGuid, out var player) && player.Position.Count > 0;
        return time <= reply.MaxMilliseconds + LongestAfterPart && (time <= goesOnUntil || !isPlayerPlaced);
    }

    private void GoesOnUntil(long time)
    {
        if (isInReplay)
            goesOnUntil = Math.Max(goesOnUntil, time);
    }

    public override bool Process(ref readonly PacketHolder packet) => Read(in packet, true);

    private bool Read(ref readonly PacketHolder packet, bool inReplay)
    {
        isInReplay = inReplay;
        isOfMany = packet.KindCase == PacketHolder.KindOneofCase.UpdateObject && packet.UpdateObject is var update &&
                   update.Created.Count + update.Updated.Count + update.Destroyed.Count + update.OutOfRange.Count > 1;
        auraSlotTracker.Process(in packet);
        waypointProcessor.Process(in packet);
        if (startTime == default)
        {
            reply.StartTime = startTime = packet.BaseData.Time.ToDateTime();
        }
        var time = (long)(packet.BaseData.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!inReplay)
            return !IsHappening(packet.KindCase) && base.Process(in packet);
        if (reply.PacketId.Count == 0)
            reply.BeginMilliseconds = Math.Max(0, time);
        reply.PacketId.Add(time, packet.BaseData.Number);
        // never back: a packet with a time before the first one (a sniff which was cut, or not understood) made
        // the replay end before it started
        reply.MaxMilliseconds = Math.Max(reply.MaxMilliseconds, time);
        return base.Process(in packet);
    }

    /// <summary>Does the packet tell of something which happens at a moment, and not of how something is from then on?</summary>
    private static bool IsHappening(PacketHolder.KindOneofCase kind) => kind is
        PacketHolder.KindOneofCase.Chat or
        PacketHolder.KindOneofCase.Emote or
        PacketHolder.KindOneofCase.SpellStart or
        PacketHolder.KindOneofCase.SpellGo or
        PacketHolder.KindOneofCase.SpellFailure or
        PacketHolder.KindOneofCase.SpellCastFailed or
        PacketHolder.KindOneofCase.SpellCombatLog or
        PacketHolder.KindOneofCase.PlaySpellVisual or
        PacketHolder.KindOneofCase.PlaySpellVisualKit or
        PacketHolder.KindOneofCase.OneShotAnimKit or
        PacketHolder.KindOneofCase.GameObjectCustomAnim or
        PacketHolder.KindOneofCase.GameObjectAnimKit or
        PacketHolder.KindOneofCase.AttackerStateUpdate or
        PacketHolder.KindOneofCase.GossipHello or
        PacketHolder.KindOneofCase.GossipSelect or
        PacketHolder.KindOneofCase.GossipPoi or
        PacketHolder.KindOneofCase.Teleport or
        PacketHolder.KindOneofCase.VendorInventory or
        PacketHolder.KindOneofCase.SpellClick or
        PacketHolder.KindOneofCase.LootResponse or
        PacketHolder.KindOneofCase.ClientUseItem or
        PacketHolder.KindOneofCase.ClientUseGameObject or
        PacketHolder.KindOneofCase.QuestGiverAcceptQuest or
        PacketHolder.KindOneofCase.QuestGiverQuestComplete or
        PacketHolder.KindOneofCase.QuestComplete or
        PacketHolder.KindOneofCase.QuestFailed or
        PacketHolder.KindOneofCase.QuestAddKillCredit or
        PacketHolder.KindOneofCase.ItemPushResult or
        PacketHolder.KindOneofCase.ExperienceGain or
        PacketHolder.KindOneofCase.LevelUp or
        PacketHolder.KindOneofCase.Exploration or
        PacketHolder.KindOneofCase.LearnedSpells or
        PacketHolder.KindOneofCase.HealthUpdate or
        PacketHolder.KindOneofCase.PowerUpdate or
        PacketHolder.KindOneofCase.ClientTextEmote or
        PacketHolder.KindOneofCase.PlaySound or
        PacketHolder.KindOneofCase.PlayObjectSound or
        PacketHolder.KindOneofCase.PlayMusic or
        PacketHolder.KindOneofCase.ClientAreaTrigger or
        PacketHolder.KindOneofCase.UpdateWorldState or
        PacketHolder.KindOneofCase.Scene or
        PacketHolder.KindOneofCase.TriggerMovie;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientMove packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        // what the client moves is the player, or something the player steers (a siege engine, a charmed unit):
        // that one goes where the client says, the player stays who it is
        bool steersAnother = packet.Mover.Type is not UniversalHighGuid.Player && !reply.PlayerGuid.IsEmpty();
        if (!steersAnother)
            reply.PlayerGuid = packet.Mover;
        // where in the world the player is now (on a ship and on what it steers too), for how far it is from
        // what it comes to see
        playerSeenAt = new Vector3(packet.Position.X, packet.Position.Y, packet.Position.Z);
        playerSeenTime = time;
        // on a ship or a zeppelin the place which counts is the one on it: the world goes by
        bool onTransport = packet.TransportGuid.Type is UniversalHighGuid.Transport;
        var place = onTransport ? packet.TransportPosition : packet.Position;
        var newPos = new Vector3(place.X, place.Y, place.Z);
        if (!SniffObject.IsPlace(newPos))
            return base.Process(in basePacket, in packet); // a packet which was read wrongly: the player stays where they were
        if (!TryGetObject(packet.Mover, out var obj))
        {
            if (steersAnother)
                return base.Process(in basePacket, in packet); // never shown: there is nothing to move
            obj = AddSeenBefore(reply.PlayerGuid, time);
            obj.Model.Add(obj.Exists.FirstTimestamp!.Value, UnknownPlayerModel);
            playerLookIsUnknown = true;
        }
        if (onTransport)
            AddTransportPlace(time, packet.TransportGuid, new Vector3(packet.Position.X, packet.Position.Y, packet.Position.Z), packet.Position.O, packet.TransportPosition);
        var transport = onTransport ? packet.TransportGuid : default;
        bool changedTransport = obj.Transport.LastValue != transport;
        obj.SetTransport(time, transport);
        if (changedTransport || !obj.IsOnItsWayAt(time, newPos))
            obj.AddMove(time, newPos, GetFacing(place), !changedTransport);
        // (the parsers of some clients don't tell the flags: then what was known stays)
        if (packet.Flying.HasValue)
            obj.IsFlying.Add(time, packet.Flying.Value);
        if (packet.Swimming.HasValue)
            obj.IsSwimming.Add(time, packet.Swimming.Value);

        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketTeleport packet)
    {
        var place = new Vector3(packet.Position.X, packet.Position.Y, packet.Position.Z);
        // on a ship the place is the one on it
        if (!packet.Transport.IsEmpty() || !SniffObject.IsPlace(place) || !packet.Mover.IsEmpty() && packet.Mover.Type is not UniversalHighGuid.Player)
            return base.Process(in basePacket, in packet);
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        // (from the seat of a vehicle everybody gets to the ground this way)
        if (!packet.LeavesVehicle)
            reply.PlayerUpdates.AddEvent(time, PlayerUpdate.Teleported(basePacket.Number, place, packet.IsOtherMap ? packet.Map : null));
        if (!packet.IsOtherMap && TryGetObject(reply.PlayerGuid, out var player))
            player.Teleport(time, place, packet.Orientation);
        return base.Process(in basePacket, in packet);
    }

    // The server tells where somebody else is while they move: another player, or what a player steers. (Creatures
    // of the server go along the ways it tells of them.)
    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketUnitMove packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        // of the player the client says it itself, and more often
        if (packet.Mover == reply.PlayerGuid)
            return base.Process(in basePacket, in packet);
        bool onTransport = packet.TransportGuid.Type is UniversalHighGuid.Transport;
        var place = onTransport ? packet.TransportPosition : packet.Position;
        var newPos = new Vector3(place.X, place.Y, place.Z);
        if (!SniffObject.IsPlace(newPos))
            return base.Process(in basePacket, in packet);
        if (!TryGetObject(packet.Mover, out var obj))
        {
            if (packet.Mover.Type is not UniversalHighGuid.Player && !IsCreature(packet.Mover.Type))
                return base.Process(in basePacket, in packet);
            obj = AddSeenBefore(packet.Mover, time);
            if (packet.Mover.Type is UniversalHighGuid.Player)
                obj.Model.Add(obj.Exists.FirstTimestamp!.Value, UnknownPlayerModel);
        }
        EndRounds(obj, time);
        if (onTransport)
            AddTransportPlace(time, packet.TransportGuid, new Vector3(packet.Position.X, packet.Position.Y, packet.Position.Z), packet.Position.O, packet.TransportPosition);
        var transport = onTransport ? packet.TransportGuid : default;
        bool changedTransport = obj.Transport.LastValue != transport;
        obj.SetTransport(time, transport);
        // long without a word of them: they didn't go straight from there to here all that time
        bool silent = obj.Position.LastTimestamp is { } last && time - last > MaxUnitMoveGapMs;
        if (silent)
            obj.BreakPlacement(time);
        if (packet.Teleported && !silent)
            obj.Teleport(time, newPos, GetFacing(place));
        else
            obj.AddMove(time, newPos, GetFacing(place), !changedTransport && !silent);
        if (packet.Flying.HasValue)
            obj.IsFlying.Add(time, packet.Flying.Value);
        if (packet.Swimming.HasValue)
            obj.IsSwimming.Add(time, packet.Swimming.Value);
        return base.Process(in basePacket, in packet);
    }

    // some clients are read without where the mover looks, that is a zero
    private static float? GetFacing(in Vec4 place) => place.O != 0 ? place.O : null;

    // while somebody moves the server tells of them twice a second
    private const long MaxUnitMoveGapMs = 2000;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketInitWorldStates packet)
    {
        // the world states come after the first objects of the new map
        SetMap((long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds, packet.MapId, NewMapObjectsMs);
        return base.Process(in basePacket, in packet);
    }

    // how long before the word of a new map its first objects can come
    private const long NewMapObjectsMs = 10000;
    // when the player was created the last time: on every map anew
    private long lastPlayerCreate = long.MinValue;

    // newObjectsMs: objects which are not older than this are of the new map already
    private void SetMap(long time, int mapId, long newObjectsMs = 0)
    {
        if (reply.HasMapInfo && reply.MapId.LastValue == mapId)
            return;
        // On another map nothing of the old one is left: the client drops all it knew, the server doesn't say it
        if (reply.HasMapInfo)
        {
            // the first object of a new map is the player: what is older than that is of the old one
            long newSince = time - newObjectsMs;
            if (lastPlayerCreate > newSince && lastPlayerCreate <= time)
                newSince = lastPlayerCreate;
            foreach (var (guid, obj) in reply.AllObjects)
            {
                if (guid != reply.PlayerGuid && obj.Exists.LastValue && obj.Exists.LastTimestamp < newSince)
                {
                    EndRounds(obj, time);
                    obj.Exists.Add(time, false);
                }
            }
        }
        // the weather stays behind on the old map, unless the one of the new map was told already
        if (reply.Weather.LastTimestamp < time - WeatherToldAheadMs)
            reply.Weather.Add(time, default);
        reply.MapId.Add(time, mapId);
    }

    private const long WeatherToldAheadMs = 5000;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketWeather packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.Weather.Add(time, ((uint)Math.Max(packet.State, 0), packet.Intensity, packet.Abrupt));
        return base.Process(in basePacket, in packet);
    }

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
                    obj.Entry = (uint)entry;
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
                ProcessUpdates(time, update.Guid, obj, update.Values);
                if (update.Guid.Type is UniversalHighGuid.Transport)
                    SetPathTime(time, obj, update.Values, null);
            }
        }
        return base.Process(in basePacket, in packet);
    }

    private const long MaxTransportGapMs = 60000;
    private const long MaxLiftGapMs = 2000;
    private const float MaxStepOnTransport = 80;

    /// <summary>Somebody on a ship says where in the world they are and where on the ship: that tells where the ship
    /// is. Its path tells it better, but the path of a ship is not always known. A lift is told where it was made
    /// and goes up and down from there: who rides it tells where it is now (without that the rider stayed at the
    /// bottom, its place is told from the lift).</summary>
    private void AddTransportPlace(long time, UniversalGuid transport, Vector3 inWorld, float facingInWorld, Vec4 onTransport)
    {
        if (!TryGetObject(transport, out var obj) || !SniffObject.IsPlace(inWorld) || inWorld == default)
            return;
        // nobody said where it was for long: it didn't go straight from there to here. (A lift is back and forth in
        // seconds, and where it was made is not where it was just before.)
        if (obj.Position.LastTimestamp is { } last && time - last > (obj.FollowsPath ? MaxTransportGapMs : MaxLiftGapMs))
            obj.BreakPlacement(time);
        // a lift doesn't turn: the way it was made is the way it is, and the one its riders are shown with
        float facing = obj.FollowsPath || obj.Orientation.Count == 0 ? facingInWorld - onTransport.O : obj.Orientation.LastValue;
        var (sin, cos) = MathF.SinCos(facing);
        obj.AddPosition(time, new Vector3(
            inWorld.X - (onTransport.X * cos - onTransport.Y * sin),
            inWorld.Y - (onTransport.X * sin + onTransport.Y * cos),
            inWorld.Z - onTransport.Z));
        // (a lift doesn't turn: it keeps the way it was made)
        if (obj.FollowsPath)
            obj.Orientation.Add(time, facing);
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

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryPlayerNameResponseWrapper packet)
    {
        foreach (ref var response in packet.Responses.AsSpan())
        {
            if (response.HasData && response.PlayerName.ToString() is { Length: > 0 } name)
                reply.PlayerNames[response.PlayerGuid] = name;
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryCreatureResponse packet)
    {
        if (packet.HasData && packet.Name.ToString() is { Length: > 0 } name)
            reply.CreatureNames[packet.Entry] = name;
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryCreatureResponses packet)
    {
        foreach (ref readonly var response in packet.Responses.AsSpan())
        {
            if (response.HasData && response.Name.ToString() is { Length: > 0 } name)
                reply.CreatureNames[response.Entry] = name;
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryGameObjectResponse packet)
    {
        if (packet.HasData && packet.Name.ToString() is { Length: > 0 } name)
            reply.GameObjectNames[packet.Entry] = name;
        if (packet.HasData && packet.Data.Count > 0)
        {
            var data = new int[packet.Data.Count];
            for (int i = 0; i < data.Length; ++i)
                data[i] = packet.Data[i];
            reply.GameObjectData[packet.Entry] = (packet.Type, data);
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQueryQuestResponse packet)
    {
        if (packet.Title.ToString() is { Length: > 0 } title)
            reply.QuestNames[packet.QuestId] = title;
        if (packet.Objectives.Count > 0)
        {
            var objectives = new SniffQuestObjective[packet.Objectives.Count];
            for (int i = 0; i < objectives.Length; ++i)
            {
                ref readonly var objective = ref packet.Objectives.AsSpan()[i];
                objectives[i] = new SniffQuestObjective((QuestObjectiveType)objective.Type, objective.ObjectId, objective.Amount,
                    objective.Description.ToString() is { Length: > 0 } description ? description : null);
            }
            reply.QuestObjectives[packet.QuestId] = objectives;
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverRequestItems packet)
    {
        if (packet.QuestTitle.ToString() is { Length: > 0 } title)
            reply.QuestNames.TryAdd(packet.QuestId, title);
        ShowQuest(in basePacket, PlayerUpdateKind.QuestAskedFor, packet.QuestId, packet.CompletionText.ToString(), packet.QuestGiver,
            packet.EmoteType > 0 ? [new WindowEmote(packet.EmoteType, (uint)Math.Max(0, packet.EmoteDelay))] : []);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverQuestDetails packet)
    {
        ShowQuest(in basePacket, PlayerUpdateKind.QuestOffered, packet.QuestId, null, packet.QuestGiver, EmotesOf(packet.Emotes.AsSpan()));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverOfferReward packet)
    {
        ShowQuest(in basePacket, PlayerUpdateKind.QuestRewardOffered, packet.QuestId, packet.RewardText.ToString(), packet.QuestGiver, EmotesOf(packet.Emotes.AsSpan()));
        return base.Process(in basePacket, in packet);
    }

    private static WindowEmote[] EmotesOf(ReadOnlySpan<QuestEmote> emotes)
    {
        var played = new List<WindowEmote>(emotes.Length);
        foreach (ref readonly var emote in emotes)
            if (emote.Emote > 0)
                played.Add(new WindowEmote(emote.Emote, emote.Delay));
        return [.. played];
    }

    private (PlayerUpdateKind Window, uint Quest, long Time) questWindow;

    private void ShowQuest(ref readonly PacketBase basePacket, PlayerUpdateKind window, uint quest, string? text, UniversalGuid questGiver, WindowEmote[] emotes)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        bool isAgain = questWindow.Window == window && questWindow.Quest == quest && time - questWindow.Time < SameGossipMs;
        questWindow = (window, quest, time);
        if (!isInReplay || isAgain)
            return;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.QuestWindow(basePacket.Number, window, quest, string.IsNullOrEmpty(text) ? null : text, questGiver));
        AddWindowEmotes(basePacket.Number, time, questGiver, emotes);
    }

    private void AddWindowEmotes(int packet, long time, UniversalGuid npc, WindowEmote[] emotes)
    {
        if (emotes.Length > 0 && TryGetObject(npc, out var obj))
            obj.WindowEmotes.Add(time, new SniffWindowEmotes(packet, emotes));
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipPoi packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.PlaceShown(basePacket.Number, packet.Name.ToString() ?? ""));
        return base.Process(in basePacket, in packet);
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

    /// <summary>The client puts the link of the achievement in, the packet tells of it apart from the text.</summary>
    private static string ReadableText(string text) => text.Replace("the achievement $a", "an achievement", StringComparison.Ordinal);

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketChat packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        // who speaks is named with what they say: for many the only word of their name in the sniff
        if (packet.SenderName.ToString() is { Length: > 0 } name)
        {
            if (packet.Sender.Type is UniversalHighGuid.Player)
                reply.PlayerNames.TryAdd(packet.Sender, name);
            else if (IsCreature(packet.Sender.Type))
                reply.CreatureNames.TryAdd(packet.Sender.Entry, name);
        }
        if (packet.IsAddonMessage())
            return false;
        var message = new ChatMessage(basePacket.Number, ReadableText(packet.Text.ToString() ?? ""), (CreatureTextType)packet.Type);
        if (TryGetObject(packet.Sender, out var obj))
        {
            AddChat(obj, time, message);
            GoesOnUntil(obj.Chats.LastTimestamp ?? time);
        }
        else if (!packet.Sender.IsEmpty())
            reply.UnseenChats.Add(new SniffUnseenChat(time, packet.Sender, message));
        return base.Process(in basePacket, in packet);
    }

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

    protected override unsafe bool Process(ref readonly PacketBase basePacket, ref readonly PacketMonsterMove packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;

        if (!TryGetObject(packet.Mover, out var obj))
        {
            bool isPlayer = packet.Mover.Type is UniversalHighGuid.Player;
            if (!isPlayer && !IsCreature(packet.Mover.Type))
                return false;
            // on a vehicle the place is not told in the world: they are where it is
            Vector3 seenAt;
            if (packet.TransportGuid.Type is not UniversalHighGuid.Vehicle)
                seenAt = packet.Position.ToVector3();
            else if (TryGetObject(packet.TransportGuid, out var vehicle) && vehicle.Position.Count > 0)
                seenAt = vehicle.Position.GetValueAt(time);
            else
                return false;
            if (!SniffObject.IsPlace(seenAt))
                return false;
            obj = AddSeenBefore(packet.Mover, time);
            if (isPlayer)
                obj.Model.Add(obj.Exists.FirstTimestamp!.Value, UnknownPlayerModel);
            obj.AddPosition(time, seenAt);
        }
        EndRounds(obj, time);

        // relative to the vehicle when it gets on one: the place to remember is where it got on
        // (getting off can have the flag of getting on, but then there is no transport)
        bool changesVehicle = packet.Flags.HasFlagFast(UniversalSplineFlag.TransportEnter);
        bool entersVehicle = changesVehicle && !packet.TransportGuid.IsEmpty();
        bool exitsVehicle = changesVehicle && !entersVehicle || packet.Flags.HasFlagFast(UniversalSplineFlag.TransportExit);
        // who walks on a ship or a zeppelin has all the places of its way told from that
        if (packet.TransportGuid.Type is UniversalHighGuid.Transport)
            obj.SetTransport(time, packet.TransportGuid);
        else if (!obj.Transport.LastValue.IsEmpty() &&
                 (obj.Position.Count == 0 || Vector3.Distance(packet.Position.ToVector3(), obj.Position.LastValue) > MaxStepOnTransport))
        {
            // Off it: a place far from where it stood on the ship is a place of the world. (The packets of some
            // clients are read without what the mover stands on: nearby is still on the ship.)
            obj.SetTransport(time, default);
        }
        obj.AddPosition(time, entersVehicle && obj.Position.FirstTimestamp.HasValue ? obj.Position.GetValueAt(time) : packet.Position.ToVector3());

        var points = packet.PackedPoints.Count > 0 ? packet.PackedPoints : packet.Points;
        if (entersVehicle)
        {
            if (packet.TransportGuid.Type is UniversalHighGuid.Vehicle)
            {
                obj.Vehicle.Add(time, (packet.TransportGuid, packet.VehicleSeat, packet.Points.Count > 0 ? new Vector4(packet.Points[0].ToVector3(), 0) : default));
            }
        }
        else if (exitsVehicle)
        {
            obj.Vehicle.Add(time, default);
            if (packet.Points.Count > 0) // where it lands
            {
                var (from, to) = (packet.Position.ToVector3(), packet.Points[^1].ToVector3());
                var (vehicle, seat, _) = obj.Vehicle.GetValueAt(time - 1);
                if (!vehicle.IsEmpty() && SniffObject.IsPlace(from) && SniffObject.IsPlace(to))
                    obj.Jumps.Add(new SniffJump(time, from, to, 0, 0) { Vehicle = vehicle, Seat = seat });
                obj.AddPosition(time, to);
            }
        }
        else if (points.Count > 0 && packet.MoveTime > 0)
        {
            float totalDistance = packet.Position.TotalDistance(points, packet.Points[^1]);
            float moveTime = packet.MoveTime;
            var yardPerSecond = totalDistance / (moveTime / 1000.0f);
            // walk is 2.5 yd/s, run 7 (creatures often 8): anything clearly above a walk plays the run animation
            obj.IsRunning.Add(time, yardPerSecond > 4.5f);
            // a way which is gone round and round ends when the next one begins
            bool goesRound = packet.PackedPoints.Count == 0 && points.Count > 1 && totalDistance > 0 &&
                             packet.Flags.HasFlagFast(UniversalSplineFlag.CatmullRom) && packet.Flags.HasFlagFast(UniversalSplineFlag.Cyclic);
            obj.MoveSpeed.Add(time, yardPerSecond);
            if (!goesRound)
            {
                obj.MoveSpeed.Add(time + packet.MoveTime, 0);
                GoesOnUntil(time + packet.MoveTime);
            }
            obj.IsFlying.Add(time, packet.Flags.HasFlagFast(UniversalSplineFlag.Flying));

            if (packet.Jump != null && packet.Jump->Gravity != 0 && packet.Flags.HasFlagFast(UniversalSplineFlag.Parabolic))
            {
                AddJump(obj, SniffJump.WithGravity(time, packet.Position.ToVector3(), packet.Points[^1].ToVector3(), moveTime,
                    Math.Max(packet.Jump->StartTime, packet.Jump->Duration), packet.Jump->Gravity));
            }
            else if (totalDistance > 0 && packet.PackedPoints.Count == 0 && points.Count > 1 &&
                     packet.Flags.HasFlagFast(UniversalSplineFlag.CatmullRom))
            {
                AddCurve(time, obj, packet.Position.ToVector3(), points.AsSpan(), moveTime, goesRound);
            }
            else if (totalDistance > 0)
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
                    obj.AddPosition((long)(time + t * moveTime), point.ToVector3());
                    previous = point.ToVector3();
                }

                if (packet.PackedPoints.Count > 0)
                {
                    // packet.Points[^1] is the final position
                    obj.AddPosition((long)(time + moveTime), packet.Points[^1].ToVector3());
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

    /// <summary>Somebody who comes into sight on their way: the server tells the way they are on and how much of it
    /// is done. Without it they stood where they were seen first, until they began another way - and who goes round
    /// and round (a drake over a camp) never does.</summary>
    private unsafe void AddWayOfCreated(long time, SniffObject obj, MovementSplineMoveData* way)
    {
        var points = SplineHelpers.WithoutHelpers(way->Points.AsSpan(), way->Flags);
        bool smooth = way->Flags.HasFlagFast(UniversalSplineFlag.CatmullRom);
        if (points.Length < 2 || way->Duration == 0 || way->Flags.HasFlagFast(UniversalSplineFlag.Parabolic))
            return;
        bool goesRound = smooth && way->Flags.HasFlagFast(UniversalSplineFlag.Cyclic);
        long began = time - Math.Max(0, way->Elapsed);
        if (!goesRound && began + way->Duration <= time)
            return;
        float distance = 0;
        for (int i = 1; i < points.Length; ++i)
            distance += Vector3.Distance(points[i - 1].ToVector3(), points[i].ToVector3());
        if (distance <= 0)
            return;
        float speed = distance / (way->Duration / 1000f);
        obj.IsRunning.Add(time, speed > 4.5f);
        obj.MoveSpeed.Add(time, speed);
        if (!goesRound)
            obj.MoveSpeed.Add(began + way->Duration, 0);
        obj.IsFlying.Add(time, way->Flags.HasFlagFast(UniversalSplineFlag.Flying));
        AddCurve(began, obj, points[0].ToVector3(), points.Slice(1), way->Duration, goesRound, smooth, time);
    }

    private const int CurveSteps = 6;
    private readonly List<Vector3> curve = new();

    /// <summary>A way which is flown is a curve through its places, not straight lines with corners between them:
    /// who goes it turns all the time.</summary>
    /// <param name="time">when the way began</param>
    /// <param name="obj">who goes it</param>
    /// <param name="from">where it begins</param>
    /// <param name="points">the places it goes through</param>
    /// <param name="moveTime">how long it takes, in milliseconds</param>
    /// <param name="goesRound">it is gone again and again</param>
    /// <param name="smooth">a curve; else straight from place to place</param>
    /// <param name="since">what was before this time is not recorded: the object was not seen then</param>
    private void AddCurve(long time, SniffObject obj, Vector3 from, ReadOnlySpan<Vec3> points, float moveTime, bool goesRound,
        bool smooth = true, long since = long.MinValue)
    {
        curve.Clear();
        curve.Add(from);
        for (int i = 0; i < points.Length; ++i)
        {
            if (!smooth)
            {
                curve.Add(points[i].ToVector3());
                continue;
            }
            // the places next to the two between which it is, at an end the end itself
            var before = i == 0 ? from : i == 1 ? from : points[i - 2].ToVector3();
            var start = i == 0 ? from : points[i - 1].ToVector3();
            var end = points[i].ToVector3();
            var after = i + 1 < points.Length ? points[i + 1].ToVector3() : end;
            for (int step = 1; step <= CurveSteps; ++step)
            {
                float t = step / (float)CurveSteps;
                float t2 = t * t, t3 = t2 * t;
                curve.Add(0.5f * (2 * start + t * (end - before) + t2 * (2 * before - 5 * start + 4 * end - after) +
                                  t3 * (3 * start - before - 3 * end + after)));
            }
        }

        float total = 0;
        for (int i = 1; i < curve.Count; ++i)
            total += Vector3.Distance(curve[i - 1], curve[i]);
        if (total <= 0)
            return;
        var round = goesRound ? new SniffRound { Start = time, Lap = moveTime, Since = since } : null;
        float distance = 0;
        for (int i = 1; i < curve.Count; ++i)
        {
            var step = curve[i] - curve[i - 1];
            float facing = step.X != 0 || step.Y != 0 ? MathF.Atan2(step.Y, step.X) : float.NaN;
            long turned = (long)(time + distance / total * moveTime);
            if (!float.IsNaN(facing) && turned > since)
                obj.Orientation.Add(turned, facing);
            round?.Steps.Add((distance / total, curve[i - 1], facing));
            distance += step.Length();
            long arrived = (long)(time + distance / total * moveTime);
            if (arrived > since)
                obj.AddPosition(arrived, curve[i]);
        }
        if (round != null && moveTime >= MinLapMs)
            rounds[obj] = round;
    }

    private const float MinLapMs = 500;
    private readonly Dictionary<SniffObject, SniffRound> rounds = new();

    /// <summary>The object stops going round: something else is said of where it is, or it is gone. The laps it made
    /// since the first one are recorded now, they are all before what comes.</summary>
    private void EndRounds(SniffObject obj, long until)
    {
        if (rounds.Remove(obj, out var round))
            round.AddLaps(obj, until);
    }

    private const int JumpSteps = 12;

    private static void AddJump(SniffObject obj, in SniffJump jump)
    {
        if (!SniffObject.IsPlace(jump.From) || !SniffObject.IsPlace(jump.To))
            return;
        obj.Jumps.Add(jump);
        var direction = jump.To - jump.From;
        if (direction.X != 0 || direction.Y != 0)
            obj.Orientation.Add(jump.Start, MathF.Atan2(direction.Y, direction.X));
        for (int step = 1; step <= JumpSteps; ++step)
        {
            float part = step / (float)JumpSteps;
            obj.AddPosition((long)(jump.Start + part * jump.Seconds * 1000), jump.PlaceAt(part));
        }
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

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketEmote packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;

        if (!TryGetObject(packet.Sender, out var obj))
            return false;

        obj.OneShotEmotes.Add(time, new OneShotEmote(basePacket.Number, packet.Emote));

        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketLoginSetTimeSpeed packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (packet.GameTime.Seconds != 0)
            // the parser read the clock of the game as a local time and stored it as a universal one
            reply.DayTime.Add(time, (int)packet.GameTime.ToDateTime().ToLocalTime().TimeOfDay.TotalMinutes);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGameObjectCustomAnim packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!TryGetObject(packet.GameObject, out var obj))
            return false;
        obj.GameObjectAnimations.Add(time, new GameObjectAnimation(basePacket.Number, packet.Anim));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGameObjectDespawn packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!TryGetObject(packet.GameObject, out var obj))
            return false;
        obj.GameObjectAnimations.Add(time, new GameObjectAnimation(basePacket.Number, GameObjectAnimation.Despawn));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGameObjectAnimKit packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!TryGetObject(packet.GameObject, out var obj))
            return false;
        obj.GameObjectAnimations.Add(time, new GameObjectAnimation(basePacket.Number, 0, packet.AnimKit, packet.Maintain));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSetAnimKit packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!TryGetObject(packet.Unit, out var obj))
            return false;
        obj.AiAnimKit.Add(time, packet.AnimKit);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketOneShotAnimKit packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!TryGetObject(packet.Unit, out var obj))
            return false;
        obj.OneShotAnimKits.Add(time, new OneShotAnimKit(basePacket.Number, packet.AnimKit));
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

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPhaseShift packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        List<uint> phases = new();
        foreach (var phase in packet.Phases.AsSpan())
            phases.Add(phase);
        phases.Sort();
        reply.Phases.Add(time, phases);
        List<uint> terrainSwaps = new();
        foreach (var map in packet.VisibleMaps.AsSpan())
            terrainSwaps.Add(map);
        reply.TerrainSwaps.Add(time, terrainSwaps);
        return base.Process(in basePacket, in packet);
    }

    // the menu which the player looks at, and since when
    private SniffGossipMenu? gossipMenu;
    private UniversalGuid gossipSource;
    private long gossipShownAt;

    // who clicks twice is answered twice
    private const long SameGossipMs = 2000;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipMessage packet)
    {
        var options = new SniffGossipOption[packet.Options.Count];
        for (int i = 0; i < options.Length; ++i)
            options[i] = new SniffGossipOption(packet.Options[i].OptionIndex, packet.Options[i].Text.ToString() ?? "");
        var quests = new uint[packet.Quests.Count];
        for (int i = 0; i < quests.Length; ++i)
        {
            quests[i] = packet.Quests[i].QuestId;
            if (packet.Quests[i].Title.ToString() is { Length: > 0 } title)
                reply.QuestNames.TryAdd(quests[i], title);
        }
        var menu = new SniffGossipMenu(packet.MenuId, packet.TextId, options, quests);

        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        bool isAgain = time - gossipShownAt < SameGossipMs && gossipSource.Equals(packet.GossipSource) && gossipMenu?.IsSameAs(menu) == true;
        (gossipMenu, gossipSource, gossipShownAt) = (menu, packet.GossipSource, time);
        if (isInReplay && !isAgain)
        {
            reply.PlayerUpdates.AddEvent(time, PlayerUpdate.GossipShown(basePacket.Number, menu, packet.GossipSource));
            if (npcTextEmotes.TryGetValue(menu.Text, out var emotes))
                AddWindowEmotes(basePacket.Number, time, packet.GossipSource, emotes);
            awaitsNpcText = emotes == null;
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipSelect packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.GossipSelected(basePacket.Number, packet.OptionId,
            gossipMenu?.Menu == packet.MenuId ? gossipMenu.FindOption(packet.OptionId) : null, packet.GossipUnit));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketNpcTextOld packet)
    {
        foreach (ref readonly var text in packet.Texts.AsSpan())
            AddNpcText(in basePacket, packet.Entry, new SaidText(text.Text0.ToString(), text.Text1.ToString(), EmotesOf(text.Emotes.AsSpan())));
        return base.Process(in basePacket, in packet);
    }

    // newer clients: a text is made of broadcast texts, which come in packets of their own, before it or after it
    private readonly Dictionary<uint, List<uint>> npcTextsOfBroadcasts = new();
    private readonly Dictionary<uint, SaidText> broadcastTexts = new();
    private readonly Dictionary<uint, WindowEmote[]> npcTextEmotes = new();
    // the client asks for a text when it is shown the first time
    private bool awaitsNpcText;

    private readonly record struct SaidText(string? Male, string? Female, WindowEmote[] Emotes);

    private static WindowEmote[] EmotesOf(ReadOnlySpan<BroadcastTextEmote> emotes)
    {
        var played = new List<WindowEmote>(emotes.Length);
        foreach (ref readonly var emote in emotes)
            if (emote.EmoteId > 0)
                played.Add(new WindowEmote((int)emote.EmoteId, emote.Delay));
        return [.. played];
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketNpcText packet)
    {
        foreach (ref readonly var text in packet.Texts.AsSpan())
        {
            if (text.BroadcastTextId == 0)
                continue;
            if (broadcastTexts.TryGetValue(text.BroadcastTextId, out var known))
                AddNpcText(in basePacket, packet.Entry, known);
            else if (npcTextsOfBroadcasts.TryGetValue(text.BroadcastTextId, out var waiting))
                waiting.Add(packet.Entry);
            else
                npcTextsOfBroadcasts[text.BroadcastTextId] = [packet.Entry];
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketDbReply packet)
    {
        if (packet.KindCase == PacketDbReply.KindOneofCase.BroadcastText)
        {
            var text = new SaidText(packet.BroadcastText.Text0.ToString(), packet.BroadcastText.Text1.ToString(), EmotesOf(packet.BroadcastText.Emotes.AsSpan()));
            broadcastTexts[packet.BroadcastText.Id] = text;
            if (npcTextsOfBroadcasts.Remove(packet.BroadcastText.Id, out var waiting))
                foreach (var npcText in waiting)
                    AddNpcText(in basePacket, npcText, text);
        }
        return base.Process(in basePacket, in packet);
    }

    // (of more texts to choose from the first one is enough)
    private void AddNpcText(ref readonly PacketBase basePacket, uint npcText, in SaidText said)
    {
        if ((string.IsNullOrEmpty(said.Male) ? said.Female : said.Male) is not { Length: > 0 } text || !reply.NpcTexts.TryAdd(npcText, text))
            return;
        npcTextEmotes[npcText] = said.Emotes;
        if (!awaitsNpcText || gossipMenu?.Text != npcText)
            return;
        awaitsNpcText = false;
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (isInReplay && time - gossipShownAt < SameGossipMs)
            AddWindowEmotes(basePacket.Number, time, gossipSource, said.Emotes);
    }

    private const uint VendorSellsCurrency = 2;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketVendorInventory packet)
    {
        var items = new SniffVendorItem[packet.Items.Count];
        for (int i = 0; i < items.Length; ++i)
            items[i] = new SniffVendorItem(new SniffLootItem(packet.Items[i].Item, packet.Items[i].Type == VendorSellsCurrency, 1), packet.Items[i].MaxCount);
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.VendorShown(basePacket.Number, new SniffVendorList(packet.Entry, items), FindVendor(packet.Entry)));
        return base.Process(in basePacket, in packet);
    }

    /// <summary>The packet tells only the entry.</summary>
    /// <returns>empty = it can be one of several</returns>
    private UniversalGuid FindVendor(uint entry)
    {
        if (gossipSource.Entry == entry)
            return gossipSource;
        UniversalGuid found = default;
        foreach (var guid in reply.AllObjects.Keys)
        {
            if (guid.Entry != entry || guid.Type is not (UniversalHighGuid.Creature or UniversalHighGuid.Vehicle))
                continue;
            if (!found.IsEmpty())
                return default;
            found = guid;
        }
        return found;
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketGossipHello packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.GossipOpened(basePacket.Number, packet.GossipSource));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellClick packet)
    {
        actors.Add(packet.Target);
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.SpellClicked(basePacket.Number, packet.Target));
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

    // the same corpse can be opened again: what was left in it is not new
    private readonly HashSet<(UniversalGuid Loot, uint Place, int Item)> looted = new();
    // when an item was last seen in something the player opened
    private readonly Dictionary<int, long> lootedAt = new();
    // nobody looks at an open corpse for longer
    private const long LootOpenMs = 60_000;

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketLootResponse packet)
    {
        List<SniffLootItem>? items = null;
        // new clients have a guid for each part of the loot of a corpse
        var loot = packet.LootObject.IsEmpty() ? packet.Owner : packet.LootObject;
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        foreach (ref readonly var item in packet.Items.AsSpan())
        {
            if (!item.IsCurrency)
                lootedAt[item.Item] = time;
            if (looted.Add((loot, item.ListId, item.Item)))
                (items ??= new List<SniffLootItem>()).Add(new SniffLootItem(item.Item, item.IsCurrency, item.Quantity));
        }
        if (items != null || packet.Coins > 0)
        {
            reply.PlayerUpdates.AddEvent(time, PlayerUpdate.Looted(basePacket.Number, new SniffLoot(packet.Owner, packet.Coins, (IReadOnlyList<SniffLootItem>?)items ?? [])));
        }
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverAcceptQuest packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.QuestAccepted(basePacket.Number, packet.QuestId));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverQuestComplete packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.QuestRewarded(basePacket.Number, packet.QuestId));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestComplete packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.QuestCompleted(basePacket.Number, packet.QuestId));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestFailed packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.QuestFailed(basePacket.Number, packet.QuestId));
        return base.Process(in basePacket, in packet);
    }

    protected override unsafe bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestAddKillCredit packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        var credit = new SniffQuestCredit((QuestObjectiveType)packet.ObjectiveType, packet.KillCredit, packet.Count, packet.RequiredCount,
            packet.Victim != null ? *packet.Victim : default);
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.QuestCredit(basePacket.Number, packet.QuestId, credit));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketItemPushResult packet)
    {
        // the others of the group get items too
        if (packet.Item == 0 || !packet.Player.IsEmpty() && !reply.PlayerGuid.IsEmpty() && packet.Player != reply.PlayerGuid)
            return base.Process(in basePacket, in packet);
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        bool fromLoot = lootedAt.TryGetValue(packet.Item, out var opened) && time - opened < LootOpenMs;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.ItemGained(basePacket.Number,
            new SniffItemGain(new SniffLootItem(packet.Item, false, Math.Max(1, packet.Count)), packet.InInventory, fromLoot)));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketExperienceGain packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (packet.Amount > 0)
            reply.PlayerUpdates.AddEvent(time, PlayerUpdate.ExperienceGained(basePacket.Number, packet.Amount, packet.Victim));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketLevelUp packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.LevelGained(basePacket.Number, packet.Level));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketExploration packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.AreaExplored(basePacket.Number, packet.Area));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketLearnedSpells packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        if (!packet.IsSilent)
            foreach (var spell in packet.Spells.AsSpan())
                reply.PlayerUpdates.AddEvent(time, PlayerUpdate.SpellLearned(basePacket.Number, spell));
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

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientTextEmote packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.TextEmote(basePacket.Number, (uint)packet.TextEmote, packet.Target));
        return base.Process(in basePacket, in packet);
    }

    private void AddWorldEvent(ref readonly PacketBase basePacket, SniffWorldEventKind kind, uint id, int value = 0, UniversalGuid source = default, string? text = null)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.WorldEvents.AddEvent(time, new SniffWorldEvent(basePacket.Number, kind, id, value, source, text));
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlaySound packet)
    {
        AddWorldEvent(in basePacket, SniffWorldEventKind.Sound, packet.Sound, source: packet.Source);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlayObjectSound packet)
    {
        AddWorldEvent(in basePacket, SniffWorldEventKind.Sound, packet.Sound, source: packet.Source);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketPlayMusic packet)
    {
        AddWorldEvent(in basePacket, SniffWorldEventKind.Music, packet.Music);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientAreaTrigger packet)
    {
        AddWorldEvent(in basePacket, packet.Enter ? SniffWorldEventKind.AreaTriggerEntered : SniffWorldEventKind.AreaTriggerLeft, packet.AreaTrigger);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketUpdateWorldState packet)
    {
        AddWorldEvent(in basePacket, SniffWorldEventKind.WorldState, (uint)packet.WorldState.Id, packet.WorldState.Value);
        return base.Process(in basePacket, in packet);
    }

    // the scenes which play, by their instance: what they tell later has only that
    private readonly Dictionary<uint, uint> sceneInstances = new();

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketScene packet)
    {
        if (packet.Event == SceneEvent.ScenePlay)
            sceneInstances[packet.InstanceId] = packet.SceneId;
        AddWorldEvent(in basePacket, packet.Event switch
        {
            SceneEvent.ScenePlay => SniffWorldEventKind.SceneStarted,
            SceneEvent.SceneTrigger => SniffWorldEventKind.SceneTrigger,
            _ => SniffWorldEventKind.SceneEnded
        }, sceneInstances.GetValueOrDefault(packet.InstanceId, packet.SceneId), (int)packet.ScriptPackageId, text: packet.Trigger.ToString());
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketTriggerMovie packet)
    {
        AddWorldEvent(in basePacket, packet.IsCinematic ? SniffWorldEventKind.Cinematic : SniffWorldEventKind.Movie, packet.Id);
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientUseItem packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.UseItem(basePacket.Number, packet.SpellId));
        return base.Process(in basePacket, in packet);
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketClientUseGameObject packet)
    {
        if (packet.GameObject.IsEmpty())
            return base.Process(in basePacket, in packet); // not a use: older parsers gave this for what the server says of a gameobject
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        actors.Add(packet.GameObject);
        reply.PlayerUpdates.AddEvent(time, PlayerUpdate.UseGameObject(basePacket.Number, packet.GameObject));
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

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketQuestGiverStatus packet)
    {
        var time = (long)(basePacket.Time.ToDateTime() - startTime).TotalMilliseconds;
        foreach (ref readonly var status in packet.Statuses.AsSpan())
        {
            // the client asks for all of them again and again
            if (TryGetObject(status.Guid, out var obj) && (obj.QuestMark.Count == 0 || obj.QuestMark.LastValue != status.Mark))
                obj.QuestMark.Add(time, status.Mark);
        }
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
