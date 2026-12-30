using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Who belongs to the replay of a part of a sniff: whom the packets of the part tell of, what these are on
/// and who is on them. The other packets only say how they looked and where they were.</summary>
internal sealed class SniffReplayActors
{
    private readonly HashSet<UniversalGuid> actors = new();
    private readonly HashSet<UniversalGuid> oneOfMany = new();

    public void Add(UniversalGuid guid)
    {
        if (!guid.IsEmpty())
            actors.Add(guid);
    }

    public void Add(ReadOnlySpan<UniversalGuid> guids)
    {
        foreach (var guid in guids)
            Add(guid);
    }

    /// <summary>Somebody whom a packet updates together with others: when the part names whom it wants, the packet can be
    /// there because of the others.</summary>
    public void AddOneOfMany(UniversalGuid guid)
    {
        if (!guid.IsEmpty())
            oneOfMany.Add(guid);
    }

    /// <summary>Leaves only those who belong to the part.</summary>
    /// <param name="replay">The replay of all packets</param>
    /// <param name="isHidden">Whom the part leaves out on purpose</param>
    /// <param name="isNamed">Whom the part wants, null = it doesn't name anybody</param>
    public void RemoveOthers(SniffReplay replay, Func<UniversalGuid, bool>? isHidden, Func<UniversalGuid, bool>? isNamed)
    {
        actors.UnionWith(isNamed == null ? oneOfMany : oneOfMany.Where(isNamed));
        Add(replay.PlayerGuid); // from whose eyes it is seen
        if (isHidden != null)
            actors.RemoveWhere(guid => isHidden(guid));

        if (isHidden != null)
            replay.UnseenChats.RemoveAll(chat => isHidden(chat.Speaker));

        // a wagon behind a wagon behind a kodo: until nobody new is found
        bool found = true;
        while (found)
        {
            found = false;
            foreach (var (guid, obj) in replay.AllObjects)
            {
                if (isHidden != null && isHidden(guid))
                    continue;
                bool isActor = actors.Contains(guid);
                found |= AddCarriers(guid, isActor, obj.Vehicle, static ride => ride.Vehicle, bringsRiders: true, replay, isHidden);
                found |= AddCarriers(guid, isActor, obj.Transport, static ship => ship, bringsRiders: false, replay, isHidden);
            }
        }

        foreach (var guid in replay.AllObjects.Keys.ToArray())
            if (!actors.Contains(guid))
                replay.AllObjects.Remove(guid);
    }

    private bool AddCarriers<T>(UniversalGuid rider, bool isActor, TimedValue<T> carriers, Func<T, UniversalGuid> getCarrier, bool bringsRiders,
        SniffReplay replay, Func<UniversalGuid, bool>? isHidden)
    {
        bool found = false;
        for (int i = Math.Max(0, carriers.GetIndexAt(replay.BeginMilliseconds)); i < carriers.Count; ++i)
        {
            var (time, value) = carriers.GetEntry(i);
            if (time > replay.MaxMilliseconds)
                break;
            var carrier = getCarrier(value);
            if (carrier.IsEmpty())
                continue;
            if (isActor)
                found |= (isHidden == null || !isHidden(carrier)) && actors.Add(carrier);
            else if (bringsRiders && actors.Contains(carrier))
                return actors.Add(rider);
        }
        return found;
    }
}
