using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

/// <summary>Animation kits: what the server makes units play since Cataclysm, e.g. in scripted scenes. A kit is a list of
/// segments, each with an animation; only the animation of the first one is kept.</summary>
public class AnimKitStore
{
    private readonly Dictionary<uint, (int Order, int Animation)> kits = new();

    public int Count => kits.Count;

    /// <summary>Clients before Cataclysm have no kits</summary>
    public AnimKitStore()
    {
    }

    /// <summary>AnimKitSegment of Cataclysm and Mists of Pandaria: (id, kit, animation, ...), in the order of segments</summary>
    public AnimKitStore(IDBC segments)
    {
        int order = 0;
        foreach (var row in segments)
            Add(row.GetUInt(1), order++, row.GetInt(2));
    }

    /// <summary>AnimKitSegment of Legion</summary>
    public AnimKitStore(IWDC segments)
    {
        foreach (var row in segments)
            Add(row.GetUShort("ParentAnimKitID"), row.GetByte("OrderIndex"), row.GetUShort("AnimID"));
    }

    private void Add(uint kit, int order, int animation)
    {
        if (!kits.TryGetValue(kit, out var known) || order < known.Order)
            kits[kit] = (order, animation);
    }

    /// <summary>The animation of the kit; false when there is no such kit.</summary>
    public bool TryGetAnimation(uint kit, out int animation)
    {
        bool found = kits.TryGetValue(kit, out var first);
        animation = first.Animation;
        return found;
    }
}
