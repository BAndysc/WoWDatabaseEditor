using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

/// <summary>Animation kits: what the server and the auras make units play since Cataclysm, e.g. in scripted scenes. A kit
/// is a list of segments, each with an animation for a part of the body; some are played once, others last.</summary>
public class AnimKitStore
{
    /// <summary>What a kit makes the unit do as long as it is on it, -1 = it leaves that part of the body as it is</summary>
    public readonly record struct State(int Body, int UpperBody);

    [Flags]
    private enum Parts : byte
    {
        None = 0,
        Whole = 1,
        // also only an arm or a hand
        Upper = 2
    }

    private readonly record struct Segment(uint Kit, int Order, int Animation, int LoopTo, Parts Parts);

    // AnimKitBoneSet: the numbers of the parts of the body
    private const int FullBodySet = 0, UpperBodySet = 1, FirstArmSet = 2, HeadSet = 4, LastArmSet = 8;

    private readonly Dictionary<uint, int> firstAnimations = new();
    private readonly Dictionary<uint, State> states = new();

    public int Count => firstAnimations.Count;

    /// <summary>Clients before Cataclysm have no kits</summary>
    public AnimKitStore()
    {
    }

    /// <summary>AnimKitSegment of Cataclysm and Mists of Pandaria: (id, kit, animation, ...), in the order of segments</summary>
    public AnimKitStore(IDBC segments)
    {
        foreach (var row in segments)
        {
            uint kit = row.GetUInt(1);
            if (firstAnimations.TryAdd(kit, row.GetInt(2)))
                states[kit] = new State(row.GetInt(2), -1);
        }
    }

    /// <summary>AnimKitSegment of Legion and later</summary>
    /// <param name="partsOfConfigs">AnimKitConfigBoneSet: which parts of the body a segment moves; null = all of them</param>
    public AnimKitStore(IWDC segments, IWDC? partsOfConfigs = null)
    {
        var parts = new Dictionary<int, Parts>();
        if (partsOfConfigs != null)
        {
            foreach (var row in partsOfConfigs)
            {
                int config = row.GetInt("ParentAnimKitConfigID");
                parts[config] = parts.GetValueOrDefault(config) | GetParts(row.GetInt("AnimKitBoneSetID"));
            }
        }

        var all = new List<Segment>((int)segments.RecordCount);
        foreach (var row in segments)
        {
            all.Add(new Segment(row.GetUInt("ParentAnimKitID"), row.GetInt("OrderIndex"), row.GetInt("AnimID"), row.GetInt("LoopToSegmentIndex"),
                parts.TryGetValue(row.GetInt("AnimKitConfigID"), out var moved) ? moved : Parts.Whole));
        }
        all.Sort(static (a, b) => a.Kit != b.Kit ? a.Kit.CompareTo(b.Kit) : a.Order.CompareTo(b.Order));

        for (int start = 0, end; start < all.Count; start = end)
        {
            for (end = start + 1; end < all.Count && all[end].Kit == all[start].Kit; ++end)
            {
            }
            firstAnimations[all[start].Kit] = all[start].Animation;
            states[all[start].Kit] = GetState(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(all)[start..end]);
        }
    }

    private static Parts GetParts(int boneSet) => boneSet switch
    {
        FullBodySet => Parts.Whole,
        UpperBodySet => Parts.Upper,
        HeadSet => Parts.None,
        >= FirstArmSet and <= LastArmSet => Parts.Upper,
        _ => Parts.None
    };

    private static State GetState(ReadOnlySpan<Segment> segments)
    {
        int body = -1, upper = -1;
        bool lasts = false;
        foreach (ref readonly var segment in segments)
        {
            // a segment lasts when it goes back to itself, or to one before it (it is then a round of a few)
            if (segment.LoopTo < 0 || segment.LoopTo > segment.Order)
                continue;
            lasts = true;
            int animation = segment.Animation;
            foreach (ref readonly var other in segments)
                if (other.Order == segment.LoopTo)
                    animation = other.Animation;
            if ((segment.Parts & Parts.Whole) != 0)
                body = body < 0 ? animation : body;
            else if ((segment.Parts & Parts.Upper) != 0)
                upper = upper < 0 ? animation : upper;
        }
        if (lasts)
            return new State(body, upper);
        var first = segments[0];
        return (first.Parts & Parts.Whole) != 0 ? new State(first.Animation, -1) : new State(-1, first.Parts != 0 ? first.Animation : -1);
    }

    /// <summary>The animation which the kit starts with; false when there is no such kit.</summary>
    public bool TryGetAnimation(uint kit, out int animation) => firstAnimations.TryGetValue(kit, out animation);

    /// <summary>What the unit does as long as the kit is on it; false when there is no such kit.</summary>
    public bool TryGetState(uint kit, out State state) => states.TryGetValue(kit, out state);
}
