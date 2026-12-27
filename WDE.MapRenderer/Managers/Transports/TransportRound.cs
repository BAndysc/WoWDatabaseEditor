using System.Numerics;
using WDE.MpqReader.DBC;

namespace WDE.MapRenderer.Managers.Transports;

/// <summary>Where a transport which stays at its place (a lift, a tram) is at a time of its round: the client has
/// places for a few moments of the round, it goes straight from one to the next and after the last moment the
/// round begins anew. The places are told from where the gameobject was made, before it is turned.</summary>
public sealed class TransportRound
{
    private readonly uint[] times;
    private readonly Vector3[] places;

    /// <summary>How long a round takes, in milliseconds; 0 = there is no round</summary>
    public uint Period { get; }

    public bool IsValid => Period > 0;

    public TransportRound(ReadOnlySpan<TransportAnimationKey> keys)
    {
        times = new uint[keys.Length];
        places = new Vector3[keys.Length];
        for (int i = 0; i < keys.Length; ++i)
        {
            times[i] = keys[i].Time;
            places[i] = new Vector3(keys[i].X, keys[i].Y, keys[i].Z);
        }
        Period = keys.Length > 1 ? times[^1] : 0;
    }

    /// <summary>Where it is, from where it was made (not turned yet), at a time of its round or of a later one</summary>
    public Vector3 GetPlace(double time)
    {
        if (!IsValid)
            return default;
        time %= Period;
        if (time < 0)
            time += Period;
        int next = Array.BinarySearch(times, (uint)time);
        if (next < 0)
            next = ~next;
        else
            next++; // at a moment which has a place: on the way to the one after it
        if (next <= 0)
            return places[0];
        if (next >= times.Length)
            return places[^1];
        uint from = times[next - 1], to = times[next];
        return to == from ? places[next] : Vector3.Lerp(places[next - 1], places[next], (float)((time - from) / (to - from)));
    }
}
