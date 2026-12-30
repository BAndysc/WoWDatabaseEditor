using System.Diagnostics.CodeAnalysis;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Processing.Processors;
using WowPacketParser.Proto;
using WowPacketParser.Proto.Processing;


namespace WDE.SniffRenderer.Rendering;

/// <summary>
/// Pure proto -> <see cref="SniffReplay"/> converter. Reads a stream of parsed sniff packets
/// (<see cref="PacketHolder"/>) and builds the render-friendly time-series model, with no
/// dependency on TheEngine / Avalonia / the editor UI. This is the piece meant to run behind
/// the ASP.NET conversion service; the WDE editor wraps it in a thin <c>IPacketDocumentDumper</c>.
/// </summary>
public partial class SniffReplayBuilder : PacketProcessor<bool>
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
}
