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

    /// <summary>It comes into sight.</summary>
    public void See(uint value, DateTime now)
    {
        ++times;
        Count(value, 1);
        (current, since, isCounted) = (value, now, true);
    }

    /// <summary>It gets another value while it is in sight.</summary>
    public void Change(uint value, DateTime now)
    {
        if (!isCounted || value == current)
            return;
        Count(current, -1);
        isCounted = now - since <= UntilSettled;
        if (isCounted)
            Count(value, 1);
        current = value;
    }

    /// <summary>From now on it does what a player made it do: what it had until then is its own, no matter what comes.</summary>
    public void Settle() => isCounted = false;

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
