using System;
using System.Collections.Generic;
using WDE.PacketViewer.Extraction;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>A value of a creature which was looked at each time when it came into sight.</summary>
public sealed class UsualValue
{
    private struct Seen
    {
        public uint Value;
        public int Times;
    }

    /// <summary>In percent of the times.</summary>
    private const int MostTimes = 75;
    /// <summary>The server gives some values only a moment after it shows the creature.</summary>
    private static readonly TimeSpan UntilSettled = TimeSpan.FromSeconds(2);

    private readonly List<Seen> values = new(1);
    private int times;
    private uint current;
    private DateTime since;
    private bool isCounted;
    /// <summary>The last values while it is in sight and does what it wants, null = there was none.</summary>
    private uint? now, before;

    /// <summary>The value of most of the times, null = it is another one again and again.</summary>
    public uint? Usual
    {
        get
        {
            foreach (var seen in values)
                if (Amounts.IsAtLeast(seen.Times, times, MostTimes))
                    return seen.Value;
            return null;
        }
    }

    /// <summary>Who came into sight so often with the same value has it as its own.</summary>
    private const int EnoughTimes = 3;

    /// <summary>The ones which it left and got again while it was in sight: a script switches them. (Once it can be for something special, e.g. all listen to a talk and go on to work.)</summary>
    public IReadOnlyCollection<uint> Switched => switched == null || switches == 1 && times >= EnoughTimes && Usual != null ? [] : switched;
    private HashSet<uint>? switched;
    private int switches;

    /// <summary>It got the value in sight, and not only because the server told it a moment late.</summary>
    public bool Began(uint value) => began?.Contains(value) == true;
    private HashSet<uint>? began;

    /// <summary>It had the value at least once when it came into sight.</summary>
    public bool Had(uint value) => values.Exists(v => v.Value == value);

    /// <summary>It comes into sight.</summary>
    public void See(uint value, DateTime time)
    {
        ++times;
        Count(value, 1);
        (current, since, isCounted, now, before) = (value, time, true, value, null);
    }

    /// <summary>It gets another value while it is in sight.</summary>
    public void Change(uint value, DateTime time)
    {
        if (now is { } last && value != last)
        {
            if (value == before)
            {
                (switched ??= []).UnionWith([value, last]);
                ++switches;
            }
            (before, now) = (last, value);
            if (time - since > UntilSettled)
                (began ??= []).Add(value);
        }
        if (!isCounted || value == current)
            return;
        Count(current, -1);
        isCounted = time - since <= UntilSettled;
        if (isCounted)
            Count(value, 1);
        current = value;
    }

    /// <summary>From now on it does what a player made it do: what it had until then is its own, no matter what comes.</summary>
    public void Settle() => (isCounted, now, before) = (false, null, null);

    private void Count(uint value, int change)
    {
        for (int i = 0; i < values.Count; ++i)
            if (values[i].Value == value)
            {
                values[i] = values[i] with { Times = values[i].Times + change };
                return;
            }
        values.Add(new Seen { Value = value, Times = change });
    }
}
