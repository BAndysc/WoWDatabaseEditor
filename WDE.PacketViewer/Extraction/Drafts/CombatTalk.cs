using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>When a creature says something again and again in its fights, in milliseconds.</summary>
/// <param name="First">from the beginning of each fight</param>
/// <param name="Pauses">between the lines</param>
public sealed record LineTimer(IReadOnlyList<int> First, IReadOnlyList<int> Pauses);

/// <summary>What a creature says when it spawns (Spawn), when a fight begins (Aggro), or when it dies (Death). LowHealth = it runs for help, Timed = again and again.
/// The line has the other texts it says instead, no text = none.</summary>
public sealed record CombatLine(CombatCast When, int Chance, int HealthPct, SceneStep Line)
{
    /// <summary>Only when it is timed.</summary>
    public LineTimer? Timer { get; init; }

    /// <summary>The moment of a line.</summary>
    public static string NameOf(CombatCast when) => when switch
    {
        CombatCast.Aggro => "at the beginning of a fight", CombatCast.Death => "when it dies", CombatCast.Spawn => "when it spawns", CombatCast.Timed => "again and again in fights", _ => ""
    };
}

/// <summary>Finds the lines of the fights in the events of sniffs.</summary>
public sealed class CombatTalk
{
    /// <summary>The line can come before the packet with the combat flag.</summary>
    private const int BeforeAggroMs = 1000, AfterAggroMs = 1500;
    private const int BeforeDeathMs = 300, AfterDeathMs = 500;
    private const int AfterSpawnMs = 1500;
    /// <summary>With less fights the chance can't be told.</summary>
    private const int FightsToTellChance = 3;
    private const int DefaultFleeHealth = 15;
    public const string FleeText = "%s attempts to run away in fear!";

    private sealed class OfEntry
    {
        public int Fights, Deaths, Spawns, Fled, KilledAtOnce;
        public float FleeHealth;
        public Dictionary<CombatCast, Dictionary<string, (SniffEvent first, int count)>> Lines { get; } = new() { [CombatCast.Aggro] = new(), [CombatCast.Death] = new(), [CombatCast.Spawn] = new() };
        /// <summary>What was said right after a spawn, also when a fight began then.</summary>
        public HashSet<string> SaidAfterSpawn { get; } = new();
        /// <summary>The lines at other times.</summary>
        public Dictionary<string, int> Elsewhere { get; } = new();
    }

    private readonly Dictionary<uint, OfEntry> entries = new();
    private sealed class Fight
    {
        public long Start;
        public long? Death;
        public bool Spoke;
    }

    /// <summary>The last one of each creature.</summary>
    private readonly Dictionary<string, Fight> fights = new();
    /// <summary>When the creatures spawned which did not speak yet.</summary>
    private readonly Dictionary<string, long> spawned = new();
    /// <summary>The last line of a creature, when nothing tells yet what it is for.</summary>
    private readonly Dictionary<string, SniffEvent> pending = new();

    public void Add(SniffEvent e)
    {
        if (e.Guid is not { } guid || e.Entry is not { } entry || e.Type is not (SniffEventType.Spawn or SniffEventType.Chat or SniffEventType.CombatEnter or SniffEventType.CombatExit or SniffEventType.Death))
            return;
        if (!entries.TryGetValue(entry, out var data))
            data = entries[entry] = new OfEntry();
        switch (e.Type)
        {
            case SniffEventType.Spawn:
                data.Spawns++;
                spawned[guid] = e.TimeMs;
                break;
            case SniffEventType.CombatEnter:
                data.Fights++;
                fights[guid] = new Fight { Start = e.TimeMs };
                if (Take(guid, e.TimeMs - BeforeAggroMs) is { } before)
                    AddLine(data, fights[guid], before);
                break;
            case SniffEventType.CombatExit when fights.TryGetValue(guid, out var over) && over.Death == null:
                fights.Remove(guid);
                break;
            case SniffEventType.Death:
                data.Deaths++;
                // killed by one hit: the combat flag never came
                if (!fights.TryGetValue(guid, out var fight) || fight.Death != null)
                {
                    data.Fights++;
                    fight = fights[guid] = new Fight { Start = e.TimeMs };
                }
                fight.Death = e.TimeMs;
                if (Take(guid, e.TimeMs - BeforeDeathMs) is { } last)
                    AddLine(data, fight, last);
                break;
            case SniffEventType.Chat when e.Text == FleeText:
                data.Fled++;
                data.FleeHealth = Math.Max(data.FleeHealth, e.HealthPct ?? 0);
                break;
            case SniffEventType.Chat when !string.IsNullOrEmpty(e.Text):
                // (a fight can begin with the spawn)
                if (spawned.TryGetValue(guid, out var since) && e.TimeMs - since <= AfterSpawnMs)
                    data.SaidAfterSpawn.Add(e.Text);
                if (fights.TryGetValue(guid, out var current) && (e.TimeMs - current.Start <= AfterAggroMs || e.TimeMs - current.Death <= AfterDeathMs))
                    AddLine(data, current, e);
                else if (spawned.Remove(guid, out var spawnTime) && e.TimeMs - spawnTime <= AfterSpawnMs)
                    Count(data.Lines[CombatCast.Spawn], e);
                else
                {
                    Forget(guid);
                    pending[guid] = e;
                }
                break;
        }
    }

    public void EndOfSniff()
    {
        foreach (var guid in pending.Keys.ToList())
            Forget(guid);
        fights.Clear();
        spawned.Clear();
    }

    // when it was killed at once the first line is the one of the aggro: more creatures have it
    private static void AddLine(OfEntry data, Fight fight, SniffEvent e)
    {
        var atStart = !fight.Spoke && e.TimeMs - fight.Start <= AfterAggroMs;
        // a second line at the beginning
        if (!atStart && fight.Death == null)
            return;
        if (atStart && fight.Death - fight.Start <= AfterAggroMs)
            data.KilledAtOnce++;
        fight.Spoke = true;
        Count(data.Lines[atStart ? CombatCast.Aggro : CombatCast.Death], e);
    }

    private static void Count(Dictionary<string, (SniffEvent first, int count)> lines, SniffEvent e) => lines[e.Text!] = lines.TryGetValue(e.Text!, out var said) ? (said.first, said.count + 1) : (e, 1);

    private SniffEvent? Take(string guid, long since) => pending.TryGetValue(guid, out var line) && line.TimeMs >= since && pending.Remove(guid) ? line : null;

    private void Forget(string guid)
    {
        if (!pending.Remove(guid, out var line))
            return;
        var elsewhere = entries[line.Entry!.Value].Elsewhere;
        elsewhere[line.Text!] = elsewhere.GetValueOrDefault(line.Text!) + 1;
    }

    /// <summary>What was said at these moments, no matter if it was said at others, too.</summary>
    public IReadOnlyList<(CombatCast When, string Text)> SaidAt(uint entry) => entries.TryGetValue(entry, out var data) ? [.. data.Lines.SelectMany(l => l.Value.Keys.Select(text => (l.Key, text))), .. data.SaidAfterSpawn.Select(text => (CombatCast.Spawn, text))] : [];

    public int SpawnsOf(uint entry) => entries.TryGetValue(entry, out var data) ? data.Spawns : 0;

    public List<CombatLine> LinesOf(uint entry, List<string> notes)
    {
        var result = new List<CombatLine>();
        if (!entries.TryGetValue(entry, out var data))
            return result;
        foreach (var (when, times, what) in new[] { (CombatCast.Aggro, data.Fights, "beginnings of fights"), (CombatCast.Death, data.Deaths, "deaths"), (CombatCast.Spawn, data.Spawns, "spawns") })
        {
            // what it says at any time is there by accident
            var said = data.Lines[when].Where(l => l.Value.count > data.Elsewhere.GetValueOrDefault(l.Key)).OrderByDescending(l => l.Value.count).ToList();
            if (said.Count == 0)
                continue;
            // every time something else, and mostly nothing: events make single ones say something, not the spawn
            if (when == CombatCast.Spawn && said.Count > 1 && said.All(l => l.Value.count == 1) && said.Count * 2 <= times)
            {
                notes.Add($"{said.Count} of {times} spawns say something, each another line: rather parts of an event, they are not drafted: {string.Join(", ", said.Select(l => $"'{l.Key}'"))}");
                continue;
            }
            var count = Math.Min(said.Sum(l => l.Value.count), times);
            var chance = times >= FightsToTellChance ? Math.Clamp((int)MathF.Round(count * 20f / times) * 5, 5, 100) : 100;
            var first = said[0].Value.first;
            result.Add(new CombatLine(when, chance, 0, new SceneStep
            {
                Kind = SceneStepKind.Talk, Entry = entry, Time = 0, Text = first.Text, Id = (uint)(first.Emote ?? 0), Voice = first.Sound ?? 0, ChatType = first.ChatType, Language = first.Language,
                TargetsSelf = true, OtherTexts = said.Count > 1 ? said.Skip(1).Select(l => l.Key).ToList() : null
            }));
            notes.Add($"Speaks at {count} of {times} {what}{(times < FightsToTellChance ? ", too few to tell the chance" : "")}: {string.Join(", ", said.Select(l => $"'{l.Key}'"))}");
        }
        if (data.KilledAtOnce > 0 && result.Any(l => l.When == CombatCast.Aggro))
            notes.Add($"It was killed at once {data.KilledAtOnce} times: the line at the beginning of the fight can be the one of its death");
        if (data.Fled > 0)
        {
            // the health it had was just below the limit
            var health = data.FleeHealth > 0 ? Math.Max(DefaultFleeHealth, (int)MathF.Ceiling(data.FleeHealth / 5) * 5) : DefaultFleeHealth;
            result.Add(new CombatLine(CombatCast.LowHealth, 100, health, new SceneStep { Kind = SceneStepKind.Talk, Entry = entry, Time = 0, TargetsSelf = true }));
            notes.Add($"Ran for help {data.Fled} times");
        }
        return result;
    }
}
