using WDE.Common.Utils;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>What came of a click of the player on somebody: it sits in a vehicle, or a spell was cast. The sniff doesn't
/// tell what belongs to a click, this is what happened right after it.</summary>
/// <remarks>Vehicle is empty when the player didn't get into one, Spell is 0 when nothing was cast.</remarks>
public readonly record struct ClickOutcome(UniversalGuid Vehicle, int Seat, uint Spell)
{
    // the answer of the server comes at once, a seat is taken when the player has got there
    private const long CastMs = 700;
    private const long BoardMs = 3000;

    public bool IsNothing => Vehicle.IsEmpty() && Spell == 0;

    public static ClickOutcome Find(SniffReplay replay, long time, UniversalGuid clicked)
    {
        uint spell = 0;
        for (int i = replay.SpellCasts.FirstFrom(time, static cast => cast.StartTime); i < replay.SpellCasts.Count && replay.SpellCasts[i].StartTime <= time + CastMs; ++i)
        {
            var cast = replay.SpellCasts[i];
            if (cast.Caster != replay.PlayerGuid && cast.Caster != clicked)
                continue;
            if (IsAt(cast, clicked))
            {
                spell = cast.Spell;
                break;
            }
            // it can be at the player too, when nothing is at who was clicked
            if (spell == 0 && IsAt(cast, replay.PlayerGuid))
                spell = cast.Spell;
        }

        if (replay.AllObjects.TryGetValue(replay.PlayerGuid, out var player))
        {
            var rides = player.Vehicle;
            for (int i = 0; i < rides.Count; ++i)
            {
                var (at, ride) = rides.GetEntry(i);
                if (at > time + BoardMs)
                    break;
                if (at >= time && !ride.Vehicle.IsEmpty())
                    return new ClickOutcome(ride.Vehicle, ride.Seat, spell);
            }
        }
        return new ClickOutcome(default, 0, spell);
    }

    private static bool IsAt(SniffSpellCast cast, UniversalGuid guid) => cast.Target == guid || Array.IndexOf(cast.HitTargets, guid) >= 0;
}
