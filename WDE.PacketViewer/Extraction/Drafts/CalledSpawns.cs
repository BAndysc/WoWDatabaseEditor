using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Creatures which are only there after the player did something, again and again: a script summons them.</summary>
public static class CalledSpawns
{
    /// <summary>They come that soon after it.</summary>
    private const int SoonMs = 1000;
    /// <summary>So long after it another one can take the place of one which died in the battle.</summary>
    private const int BattleMs = 120_000;
    /// <summary>Once can be the respawn of somebody.</summary>
    private const int FewestTimes = 2;

    /// <param name="events">of the sniff</param>
    /// <param name="entries">of the creatures</param>
    /// <param name="cause">what the player did before one of them came</param>
    /// <param name="isSignal">the cause does nothing else than to tell a script of the server: who comes in that very moment comes because of it, also when it was seen only once</param>
    /// <returns>the entries with how often they were called: none came without the cause, or only while its battle went on</returns>
    public static IReadOnlyDictionary<uint, int> Find(IReadOnlyList<SniffEvent> events, IReadOnlySet<uint> entries, SceneTrigger cause, bool isSignal = false)
    {
        var called = new Dictionary<uint, HashSet<int>>();
        var (alone, atOnce) = (new HashSet<uint>(), new HashSet<uint>());
        (int Packet, long TimeMs)? last = null;
        foreach (var e in events)
        {
            // (the player did it to one of them, so they were there before)
            if (e is { Type: SniffEventType.Spawn, IsOfCreature: true, Entry: { } entry } && entries.Contains(entry) && (entry != cause.Entry || cause.IsGameObject))
            {
                if (last is not { } before || e.TimeMs - before.TimeMs > SoonMs)
                {
                    if (last == null || !called.ContainsKey(entry) || e.TimeMs - last.Value.TimeMs > BattleMs)
                        alone.Add(entry);
                }
                else
                {
                    if (called.TryGetValue(entry, out var times))
                        times.Add(before.Packet);
                    else
                        called.Add(entry, [before.Packet]);
                    if (isSignal && e.TimeMs - before.TimeMs <= SceneBuilder.SameMomentMs)
                        atOnce.Add(entry);
                }
            }
            else if (SceneTrigger.Of(e)?.IsSameAs(cause) == true)
                last = (e.Packet, e.TimeMs);
        }
        return called.Where(c => (c.Value.Count >= FewestTimes || atOnce.Contains(c.Key)) && !alone.Contains(c.Key)).ToDictionary(c => c.Key, c => c.Value.Count);
    }
}
