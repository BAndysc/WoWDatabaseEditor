using WDE.Common.Services;
using WDE.Common.Utils;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>From when until when a spell is not ready. One of no length = it is ready from then on.</summary>
public readonly record struct SpellWait(long Start, long End)
{
    public bool IsOver(long time) => time >= End;

    /// <summary>1 when it has just begun, 0 when it is over</summary>
    public float LeftAt(long time) => IsOver(time) || time < Start ? 0 : (End - time) / (float)(End - Start);
}

/// <summary>When the spells of the action bars of a sniff are ready. The server seldom tells it: the client counts from
/// the casts, with its own data of the spells, and so does this.</summary>
public sealed class ActionBarCooldowns
{
    private readonly Dictionary<(UniversalGuid Unit, uint Spell), List<SpellWait>> waits = new();
    private readonly Dictionary<UniversalGuid, List<SniffSpellCast>> casts = new();

    /// <param name="replay">with the bars, the casts and what the server told of cooldowns</param>
    /// <param name="spells">of the bars; what is not there has only the cooldowns which the server told</param>
    public ActionBarCooldowns(SniffReplay replay, IReadOnlyDictionary<uint, SpellButton> spells)
    {
        var spellsOf = new Dictionary<UniversalGuid, HashSet<uint>>();
        for (int i = 0; i < replay.ActionBars.Count; ++i)
        {
            if (replay.ActionBars.GetEntry(i).Value is not { } bar)
                continue;
            if (!spellsOf.TryGetValue(bar.Unit, out var ofUnit))
            {
                spellsOf[bar.Unit] = ofUnit = new HashSet<uint>();
                casts[bar.Unit] = new List<SniffSpellCast>();
            }
            foreach (var button in bar.Buttons)
                ofUnit.Add(button.Spell);
        }
        if (spellsOf.Count == 0)
            return;

        var events = new List<Event>();
        foreach (var cast in replay.SpellCasts)
        {
            if (!casts.TryGetValue(cast.Caster, out var ofUnit))
                continue;
            ofUnit.Add(cast);
            events.Add(new Event(cast.StartTime, cast.Caster, cast.Spell, EventKind.Start, 0));
            if (cast.Went)
                events.Add(new Event(cast.GoTime, cast.Caster, cast.Spell, EventKind.Went, 0));
        }
        foreach (var cooldown in replay.Cooldowns)
        {
            var unit = cooldown.Unit.IsEmpty() ? replay.ActionBars.GetValueAt(cooldown.Time)?.Unit ?? default : cooldown.Unit;
            if (spellsOf.ContainsKey(unit))
                events.Add(new Event(cooldown.Time, unit, cooldown.Spell, cooldown.Kind switch
                {
                    SniffCooldownKind.Begins => EventKind.Begins,
                    SniffCooldownKind.Cleared => EventKind.Cleared,
                    _ => EventKind.Told
                }, cooldown.Duration));
        }

        // what is told comes with the cast it is of, or right after it: it has the last word
        foreach (var happened in events.OrderBy(static e => e.Time).ThenBy(static e => e.Kind))
            Apply(in happened, spellsOf[happened.Unit], spells);
    }

    private enum EventKind { Start, Went, Begins, Told, Cleared }

    private readonly record struct Event(long Time, UniversalGuid Unit, uint Spell, EventKind Kind, uint Duration);

    private void Apply(in Event happened, HashSet<uint> spellsOfBar, IReadOnlyDictionary<uint, SpellButton> spells)
    {
        switch (happened.Kind)
        {
            case EventKind.Told:
                if (happened.Duration > 0)
                    Set(happened.Unit, happened.Spell, new SpellWait(happened.Time, happened.Time + happened.Duration));
                return;
            case EventKind.Cleared:
                Set(happened.Unit, happened.Spell, new SpellWait(happened.Time, happened.Time));
                return;
        }

        if (!spells.TryGetValue(happened.Spell, out var cast) || happened.Kind == EventKind.Went && cast.WaitsForEvent)
            return;
        foreach (var spell in spellsOfBar)
        {
            var other = spells.GetValueOrDefault(spell);
            var wait = TimeSpan.Zero;
            if (happened.Kind == EventKind.Start)
            {
                if (spell == happened.Spell || cast.GlobalCategory != 0 && other.GlobalCategory == cast.GlobalCategory)
                    wait = cast.GlobalCooldown;
            }
            else
            {
                if (spell == happened.Spell)
                    wait = cast.Cooldown;
                if ((spell == happened.Spell || cast.Category != 0 && other.Category == cast.Category) && cast.CategoryCooldown > wait)
                    wait = cast.CategoryCooldown;
            }
            var end = happened.Time + (long)wait.TotalMilliseconds;
            // a short one doesn't end a long one
            if (wait > TimeSpan.Zero && end > Find(happened.Unit, spell, happened.Time).End)
                Set(happened.Unit, spell, new SpellWait(happened.Time, end));
        }
    }

    private void Set(UniversalGuid unit, uint spell, SpellWait wait)
    {
        if (!waits.TryGetValue((unit, spell), out var ofSpell))
            waits[(unit, spell)] = ofSpell = new List<SpellWait>();
        ofSpell.Add(wait);
    }

    /// <summary>The last wait of a spell which began until a time, an empty one when there was none</summary>
    public SpellWait Find(UniversalGuid unit, uint spell, long time) =>
        waits.TryGetValue((unit, spell), out var ofSpell) && ofSpell.LastUntil(time, static wait => wait.Start) is >= 0 and var last ? ofSpell[last] : default;

    /// <summary>Is the unit casting the spell, or did it just cast it?</summary>
    /// <param name="unit">of a bar</param>
    /// <param name="spell">to look for</param>
    /// <param name="time">of the replay</param>
    /// <param name="shown">for how long in milliseconds a cast is seen after it went off</param>
    public bool IsPressed(UniversalGuid unit, uint spell, long time, long shown)
    {
        if (!casts.TryGetValue(unit, out var ofUnit))
            return false;
        for (int i = ofUnit.LastUntil(time, static cast => cast.StartTime); i >= 0; --i)
        {
            var cast = ofUnit[i];
            if (cast.Spell == spell)
                return time < cast.CastEndTime + shown;
            if (time > cast.StartTime + LongestCast)
                return false;
        }
        return false;
    }

    // no need to look farther back
    private const long LongestCast = 15_000;
}
