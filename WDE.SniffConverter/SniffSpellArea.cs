using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>A spell lying on the ground for some time: a dynamic object or a spell area trigger.</summary>
public sealed class SniffSpellArea
{
    public UniversalGuid Guid;
    public uint Spell;
    public Vector3 Position;
    public float Orientation;
    /// <summary>0 = unknown</summary>
    public float Radius;
    public long From;
    /// <summary>long.MaxValue = it was still there at the end of the sniff</summary>
    public long To = long.MaxValue;

    public bool ExistsAt(long time) => time >= From && time < To;
}

/// <summary>Collects the areas while the packets are processed, in packet order.</summary>
public sealed class SniffSpellAreaBuilder
{
    private readonly List<SniffSpellArea> areas = new();
    private readonly Dictionary<UniversalGuid, SniffSpellArea> existing = new();

    public List<SniffSpellArea> Areas => areas;

    public static bool IsArea(UniversalGuid guid) => guid.Type is UniversalHighGuid.DynamicObject or UniversalHighGuid.AreaTrigger;

    public void Create(long time, UniversalGuid guid, Vector3 position, float orientation, UpdateValues values)
    {
        long spell;
        float radius;
        if (guid.Type == UniversalHighGuid.DynamicObject)
        {
            values.TryGetInt(UpdateFields.DynamicObjectSpellId, out spell);
            values.TryGetFloat(UpdateFields.DynamicObjectRadius, out radius);
        }
        else
        {
            if (!values.TryGetInt("AREATRIGGER_SPELL_FOR_VISUALS", out spell) || spell == 0)
                values.TryGetInt("AREATRIGGER_SPELLID", out spell);
            values.TryGetFloat("AREATRIGGER_BOUNDS_RADIUS_2D", out radius);
        }
        if (spell <= 0)
            return;
        Create(time, guid, (uint)spell, position, orientation, radius);
    }

    public void Create(long time, UniversalGuid guid, uint spell, Vector3 position, float orientation, float radius)
    {
        Remove(time, guid);
        var area = new SniffSpellArea
        {
            Guid = guid,
            Spell = spell,
            Position = position,
            Orientation = orientation,
            Radius = float.IsFinite(radius) ? Math.Clamp(radius, 0, 200) : 0,
            From = time
        };
        areas.Add(area);
        existing[guid] = area;
    }

    public void Remove(long time, UniversalGuid guid)
    {
        if (existing.Remove(guid, out var area))
            area.To = time;
    }
}
