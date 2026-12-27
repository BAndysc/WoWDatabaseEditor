using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Talks of creatures outside of combat: where they are in the sniff, who takes part and what starts them.</summary>
[AutoRegister]
[SingleInstance]
public class SceneExtractor : ISniffCandidateExtractor
{
    /// <summary>A longer silence ends the scene.</summary>
    private const int MaxPause = 20000;
    /// <summary>What the actors do that long before the first line and after the last one belongs to the scene.</summary>
    private const int Margin = 8000;
    /// <summary>A line this close to a fight or a death is the one of the fight.</summary>
    private const int CombatLineTime = 3000;
    private const int TriggerTime = 5000;
    private const float MaxDistance = 60;
    private const int MaxShownLines = 12;
    private const int MaxActors = 8;

    private readonly ICachedDatabaseProvider database;
    private readonly ISniffScriptUsageProvider? scriptUsage;

    public SceneExtractor(ICachedDatabaseProvider database, IEnumerable<ISniffScriptUsageProvider> scriptUsage)
    {
        this.database = database;
        this.scriptUsage = scriptUsage.FirstOrDefault();
    }

    public string Kind => "scene";
    public string Description => "Talks of creatures outside of combat: the packet range, the actors, what starts them and how often they are repeated, for sniff_scene_draft";

    public sealed class Scene
    {
        public required int Sniff { get; init; }
        public required List<SniffEvent> Lines { get; init; }
        public required int FromPacket { get; init; }
        public required int ToPacket { get; init; }
        public required long StartMs { get; init; }
        public string? Trigger { get; init; }
        public List<string> Actors => Lines.Select(l => l.Guid!).Distinct().ToList();
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var scenes = new List<Scene>();
        for (int i = 0; i < context.Sniffs.Count; ++i)
            scenes.AddRange(Find(context.Sniffs[i].Events, context.Sniffs[i].Objects.Values, i));

        // the same lines of the same creatures are plays of one scene: a play can lack a line which was not heard
        var groups = new List<List<Scene>>();
        foreach (var scene in scenes.OrderByDescending(s => s.Lines.Count))
        {
            var said = scene.Lines.Select(l => (l.Entry, l.Text)).ToHashSet();
            var same = groups.FirstOrDefault(g => g[0].Lines.Count(l => said.Contains((l.Entry, l.Text))) * 2 >= said.Count);
            if (same != null)
                same.Add(scene);
            else
                groups.Add(new List<Scene> { scene });
        }

        var usages = scriptUsage == null ? null : await scriptUsage.FindTexts(scenes.SelectMany(s => s.Lines).Select(l => l.Text!).Distinct().ToList());
        foreach (var plays in groups)
        {
            token.ThrowIfCancellationRequested();
            var scene = plays[0];
            var entries = scene.Lines.Select(l => l.Entry!.Value).Distinct().ToList();
            if (context.OnlyEntry is { } only && !entries.Contains(only) || entries.Any(e => database.GetCachedCreatureTemplate(e) == null))
                continue;

            var texts = scene.Lines.Select(l => (entry: l.Entry!.Value, text: l.Text!)).Distinct().ToList();
            int scripted = 0;
            foreach (var (entry, text) in texts)
                if (usages != null
                        ? usages.TryGetValue(text, out var usage) && usage.Scripts.Count > 0
                        : context.ScriptsOf(database.GetCachedCreatureTemplate(entry)!) != null && (await database.GetCreatureTextsByEntryAsync(entry)).Any(t => SceneText.Same(t.Text, text)))
                    scripted++;
            if (scripted == texts.Count && !context.IncludeExisting)
                continue;

            var notes = new List<string>();
            if (scripted > 0)
                notes.Add($"{scripted} of {texts.Count} lines are scripted already");
            var triggers = plays.Where(p => p.Trigger != null).GroupBy(p => p.Trigger!).OrderByDescending(g => g.Count()).ToList();
            foreach (var trigger in triggers.Take(3))
                notes.Add($"Right before it ({trigger.Count()} of {plays.Count} times): {trigger.Key}");
            var starts = plays.Where(p => p.Sniff == scene.Sniff).Select(p => p.StartMs).Order().ToList();
            if (starts.Count > 1)
                notes.Add($"Played {starts.Count} times in this sniff, every {starts.Zip(starts.Skip(1), (a, b) => b - a).Min() / 1000} - {starts.Zip(starts.Skip(1), (a, b) => b - a).Max() / 1000} s");
            if (context.Sniffs.Count > 1)
                notes.Add($"It is in the sniffs: {string.Join(", ", plays.Select(p => p.Sniff).Distinct().Order())} (position in documentIndexes)");
            var names = string.Join(", ", entries.Take(4).Select(e => $"{database.GetCachedCreatureTemplate(e)?.Name} ({e})"));
            result.Add(new SniffCandidate
            {
                Id = $"scene:{entries[0]}:{StableHash(texts[0].text):x}", Kind = Kind, Entry = entries[0], Notes = notes, SniffGuids = scene.Actors.Take(MaxActors).ToList(),
                Packets = new List<int> { scene.FromPacket, scene.ToPacket },
                Confidence = scene.Trigger != null || plays.Count > 1 ? ExtractionConfidence.High : entries.Count > 1 ? ExtractionConfidence.Medium : ExtractionConfidence.Low,
                Title = $"{names}: {scene.Lines.Count} lines, \"{Shorten(texts[0].text)}\"",
                Details = new
                {
                    sniff = scene.Sniff, fromPacket = scene.FromPacket, toPacket = scene.ToPacket, actors = scene.Actors.Take(MaxActors).ToList(),
                    lines = scene.Lines.Take(MaxShownLines).Select(l => $"{l.TimeMs - scene.StartMs} ms {l.Entry}: {l.Text}").ToList(),
                    plays = plays.Skip(1).Take(10).Select(p => new { sniff = p.Sniff, fromPacket = p.FromPacket, toPacket = p.ToPacket }).ToList()
                }
            });
        }
    }

    public static List<Scene> Find(IReadOnlyList<SniffEvent> events, IEnumerable<SniffObjectInfo> objects, int sniff)
    {
        var fights = new Dictionary<string, List<(long from, long to)>>();
        var positions = objects.Where(o => o.FirstPosition != null).GroupBy(o => o.Guid).ToDictionary(g => g.Key, g => ToVector(g.First().FirstPosition!));
        foreach (var e in events)
        {
            if (e.Guid == null || e.Type is not ("combat_enter" or "combat_exit" or "death"))
                continue;
            if (!fights.TryGetValue(e.Guid, out var list))
                list = fights[e.Guid] = new();
            if (e.Type == "combat_enter")
                list.Add((e.TimeMs - CombatLineTime, long.MaxValue));
            else if (list.Count > 0 && list[^1].to == long.MaxValue)
                list[^1] = (list[^1].from, e.TimeMs + CombatLineTime);
            else
                list.Add((e.TimeMs - CombatLineTime, e.TimeMs + CombatLineTime));
        }

        var open = new List<(Vector3 at, int? map, List<SniffEvent> lines)>();
        var done = new List<List<SniffEvent>>();
        foreach (var e in events)
        {
            if (e.Guid == null)
                continue;
            if (e.Type != "chat" || string.IsNullOrEmpty(e.Text) || e.Entry is null or 0 || e.ObjectType is not ("Creature" or "Vehicle") ||
                fights.TryGetValue(e.Guid, out var list) && list.Any(f => e.TimeMs >= f.from && e.TimeMs <= f.to))
            {
                if (e.Type is "move" or "jump" && e.Position is { } position)
                    positions[e.Guid] = ToVector(position);
                continue;
            }
            for (int i = open.Count - 1; i >= 0; --i)
                if (e.TimeMs - open[i].lines[^1].TimeMs > MaxPause)
                {
                    done.Add(open[i].lines);
                    open.RemoveAt(i);
                }
            var at = positions.GetValueOrDefault(e.Guid);
            var index = open.FindIndex(o => o.map == e.Map && (o.lines.Any(l => l.Guid == e.Guid) || Vector3.Distance(o.at, at) < MaxDistance));
            if (index == -1)
                open.Add((at, e.Map, new List<SniffEvent> { e }));
            else
            {
                open[index].lines.Add(e);
                open[index] = (at, e.Map, open[index].lines);
            }
        }
        done.AddRange(open.Select(o => o.lines));

        var result = new List<Scene>();
        foreach (var lines in done)
        {
            // the same line again and again is not a talk
            if (lines.Select(l => l.Text).Distinct().Count() < 2)
                continue;
            var actors = lines.Select(l => l.Guid!).ToHashSet();
            long start = lines[0].TimeMs, end = lines[^1].TimeMs;
            int from = lines[0].Packet, to = lines[^1].Packet;
            string? trigger = null;
            // events are in the order of time
            for (int i = LowerBound(events, start - Margin); i < events.Count && events[i].TimeMs <= end + Margin; ++i)
            {
                var e = events[i];
                if (e.TimeMs <= start && e.TimeMs >= start - TriggerTime && TriggerOf(e, actors) is { } found)
                    trigger = found;
                if (e.Guid == null || !actors.Contains(e.Guid) || e.Type is not ("chat" or "emote" or "move" or "jump" or "spell_cast" or "spell_cast_start" or "despawn"))
                    continue;
                from = Math.Min(from, e.Packet);
                to = Math.Max(to, e.Packet);
            }
            result.Add(new Scene { Sniff = sniff, Lines = lines, FromPacket = from, ToPacket = to, StartMs = start, Trigger = trigger });
        }
        return result;
    }

    private static string? TriggerOf(SniffEvent e, HashSet<string> actors) => e.Type switch
    {
        "quest_accept" => $"quest {e.Quest} is accepted",
        "quest_reward" => $"quest {e.Quest} is rewarded",
        "gossip_select" => $"the player selects gossip \"{e.Text}\" of menu {e.Id}",
        "player_use_item" => $"the player uses an item, spell {e.Spell}",
        "player_use_gameobject" => $"the player uses gameobject {e.Entry}",
        "player_spell_click" => $"the player clicks {e.Entry}",
        "player_enter_areatrigger" => $"the player enters areatrigger {e.Id}",
        "spawn" when e.Guid != null && actors.Contains(e.Guid) => $"{e.Entry} is spawned",
        _ => null
    };

    private static int LowerBound(IReadOnlyList<SniffEvent> events, long time)
    {
        int low = 0, high = events.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (events[middle].TimeMs < time)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    private static Vector3 ToVector(float[] p) => new(p[0], p[1], p[2]);

    private static string Shorten(string text) => text.Length > 60 ? text[..60] + "..." : text;

    /// <summary>string.GetHashCode is different in every run.</summary>
    private static uint StableHash(string text) => text.Aggregate(2166136261, (hash, c) => (hash ^ c) * 16777619);
}
