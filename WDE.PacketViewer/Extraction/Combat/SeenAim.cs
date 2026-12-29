using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>A cast on a place and not on somebody.</summary>
/// <param name="Caster">guid</param>
/// <param name="Place">where it went to</param>
internal readonly record struct AimedCast(string Caster, Vector3 Place);

/// <summary>How far away from the caster a spell lands which is thrown at a place, e.g. of a catapult.</summary>
/// <param name="Yards">from the caster</param>
/// <param name="InFront">in percent of the casts</param>
/// <param name="Casts">of the ones whose place was known</param>
internal readonly record struct SeenAim(TimeRange Yards, int InFront, int Casts)
{
    private const int MinCasts = 3;
    /// <summary>What lands closer can be cast by the creature on itself.</summary>
    private const float FarAway = 10;
    /// <summary>Who went further away from its first place can have been anywhere.</summary>
    private const float StandsYards = 5;
    private const float HalfFront = MathF.PI / 4;

    /// <param name="casts">of one spell</param>
    /// <param name="creatures">the ones of the entry</param>
    /// <returns>null = it lands at the caster, or that can't be told</returns>
    public static SeenAim? Of(IReadOnlyList<AimedCast> casts, IEnumerable<SniffedObject> creatures)
    {
        if (casts.Count < MinCasts)
            return null;
        var standing = creatures.Where(c => c.Position is { } first && c.Tracks.TrueForAll(t => t.Points.TrueForAll(p => Vector3.Distance(p.Position, first) <= StandsYards)))
            .ToDictionary(c => c.GuidString);
        var offsets = new List<(float Yards, bool InFront)>();
        foreach (var cast in casts)
            if (standing.TryGetValue(cast.Caster, out var caster))
            {
                var way = cast.Place - caster.Position!.Value;
                offsets.Add((way.Length(), caster.Facing is { } facing && MathF.Abs(MathF.IEEERemainder(MathF.Atan2(way.Y, way.X) - facing, MathF.Tau)) <= HalfFront));
            }
        return offsets.Count >= MinCasts && offsets.TrueForAll(o => o.Yards >= FarAway)
            ? new SeenAim(new TimeRange((int)offsets.Min(o => o.Yards), (int)offsets.Max(o => o.Yards)), Amounts.Percent(offsets.Count(o => o.InFront), offsets.Count) ?? 0, offsets.Count) : null;
    }

    /// <param name="spell">the name</param>
    public string Describe(string spell) =>
        $"{spell} is thrown at a place {Yards.Min} - {Yards.Max} yd away from the creature ({Casts} casts, {InFront} % of them in front of it), and the draft casts it on the creature itself: there it hits the wrong ones. " +
        "A cast of a script needs a target which stands at that place, e.g. an invisible trigger, or a script of the spell chooses the place";
}
