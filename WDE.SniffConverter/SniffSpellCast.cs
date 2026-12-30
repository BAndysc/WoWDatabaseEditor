using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>One spell cast seen in the sniff, from the start of the cast bar to the moment the spell goes off.</summary>
public sealed class SniffSpellCast
{
    public const long Never = -1;

    /// <summary>The packet which begins it, 0 = not known</summary>
    public int Packet;
    public uint Spell;
    public UniversalGuid Caster;
    public UniversalGuid Target;
    public Vector3? TargetPosition;
    /// <summary>SMSG_SPELL_START; equals <see cref="GoTime"/> for an instant cast.</summary>
    public long StartTime;
    /// <summary>SMSG_SPELL_GO; <see cref="Never"/> when the cast failed or the sniff ended first.</summary>
    public long GoTime = Never;
    /// <summary>When a cast that never went off was given up (failure packet, a new cast or the cast time running out).</summary>
    public long FailTime = Never;
    public uint CastTime;
    /// <summary>How long the missile flies, 0 = as its speed and the distance say</summary>
    public uint MissileTravelTime;
    /// <summary>The angle in which a missile which flies in an arc starts, in radians; only with <see cref="MissileTravelTime"/></summary>
    public float MissilePitch;
    public UniversalGuid[] HitTargets = Array.Empty<UniversalGuid>();
    public UniversalGuid[] MissedTargets = Array.Empty<UniversalGuid>();

    public bool Went => GoTime != Never;

    /// <summary>End of the cast bar: the go, the failure, or the announced cast time.</summary>
    public long CastEndTime => Went ? GoTime : FailTime != Never ? FailTime : StartTime + CastTime;

    public bool IsCastingAt(long time) => time >= StartTime && time < CastEndTime;
}

/// <summary>Collects the casts while the packets are processed, in packet order.</summary>
public sealed class SniffSpellCastBuilder
{
    private readonly List<SniffSpellCast> casts = new();
    private readonly Dictionary<UniversalGuid, SniffSpellCast> pending = new();

    public List<SniffSpellCast> Casts => casts;

    public SniffSpellCast Start(long time, UniversalGuid caster, uint spell, uint castTime, UniversalGuid target, Vector3? targetPosition)
    {
        // a unit casts one spell at a time: a new start gives up the one it was casting
        if (pending.Remove(caster, out var previous) && !previous.Went && previous.FailTime == SniffSpellCast.Never)
            previous.FailTime = Math.Min(time, previous.StartTime + previous.CastTime);
        var cast = new SniffSpellCast
        {
            Spell = spell,
            Caster = caster,
            Target = target,
            TargetPosition = targetPosition,
            StartTime = time,
            CastTime = castTime
        };
        casts.Add(cast);
        pending[caster] = cast;
        return cast;
    }

    public SniffSpellCast Go(long time, UniversalGuid caster, uint spell, UniversalGuid target, Vector3? targetPosition, UniversalGuid[] hitTargets)
    {
        if (pending.TryGetValue(caster, out var cast) && cast.Spell == spell && !cast.Went)
            pending.Remove(caster);
        else
        {
            // instant (or triggered) spell: no start packet
            cast = new SniffSpellCast { Spell = spell, Caster = caster, StartTime = time };
            casts.Add(cast);
        }
        cast.GoTime = time;
        if (!target.IsEmpty())
            cast.Target = target;
        if (targetPosition.HasValue)
            cast.TargetPosition = targetPosition;
        cast.HitTargets = hitTargets;
        return cast;
    }

    public void Fail(long time, UniversalGuid caster, uint spell)
    {
        if (pending.TryGetValue(caster, out var cast) && cast.Spell == spell)
        {
            pending.Remove(caster);
            if (!cast.Went)
                cast.FailTime = time;
        }
    }
}
