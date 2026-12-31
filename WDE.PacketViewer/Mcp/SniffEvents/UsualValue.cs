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

    /// <summary>The ones which it left and got again while it was in sight: a script switches them.</summary>
    public IReadOnlyCollection<uint> Switched => switched ?? (IReadOnlyCollection<uint>)[];
    private HashSet<uint>? switched;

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
                (switched ??= []).UnionWith([value, last]);
            (before, now) = (last, value);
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
