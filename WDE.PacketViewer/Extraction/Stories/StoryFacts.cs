using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Stories;

/// <summary>Tells in a few lines what goes on in a scene.</summary>
internal static class StoryFacts
{
    private const int MaxNames = 4;
    /// <summary>A shorter move is only a step.</summary>
    private const uint LongMoveMs = 5000;
    /// <summary>A line which was said longer before has nothing to do with what the player does.</summary>
    private const int RightBeforeMs = 5000;

    public static bool IsLongMove(SniffEvent e) => e is { Type: SniffEventType.Move, DurationMs: >= LongMoveMs };

    private static List<uint> CreditsOf(IReadOnlyList<SniffEvent> events, QuestScene scene)
    {
        var credits = new List<uint>();
        for (int i = events.FirstOfPacket(scene.Trigger.Packet); i < events.Count && events[i].Packet <= scene.Ranges[0].To; ++i)
            if (events[i] is { Type: SniffEventType.QuestKillCredit } credit && credit.Quest == scene.Quest && (credit.Entry ?? credit.Id) is { } wanted && !credits.Contains(wanted))
                credits.Add(wanted);
        return credits;
    }

    /// <summary>Of the first time when the player did it.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="objects">of the sniff</param>
    /// <param name="scene">what happens</param>
    /// <param name="database">for the names</param>
    /// <param name="others">what else the player does: who comes or speaks only after a later step belongs to that one</param>
    /// <param name="hasLines">false = the reader gets all of them elsewhere</param>
    public static List<string> Of(IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects, QuestScene scene, IStoryDatabase database, IReadOnlyList<QuestScene> others, bool hasLines = true)
    {
        var (from, to) = scene.Ranges[0];
        var (come, lines, boards) = (new List<uint>(), new List<SniffEvent>(), new List<string>());
        var moves = new Dictionary<(uint Entry, string Guid), long>();
        for (int i = events.FirstOfPacket(from); i < events.Count && events[i].Packet <= to; ++i)
        {
            var e = events[i];
            // the player gets on something: it is no actor
            if (e is { Type: SniffEventType.VehicleEnter, Target: { } vehicle } && scene.Actors.Contains(vehicle) && (e.Guid == null || !scene.Actors.Contains(e.Guid)) && objects.TryGetValue(vehicle, out var ridden))
                boards.Add(database.Object(ridden.Entry, false));
            if (e.Guid is not { } guid || e.Entry is not { } entry || !scene.Actors.Contains(guid) || others.Any(l => l.Trigger.Packet > scene.Trigger.Packet && l.Trigger.Packet <= e.Packet && l.Ranges[0].To >= e.Packet && l.Actors.Contains(guid)))
                continue;
            if (e.Type == SniffEventType.Spawn && e.IsOfCreature)
                come.Add(entry);
            else if (e.Type == SniffEventType.Chat)
                lines.Add(e);
            else if (IsLongMove(e) && e.DurationMs is { } ms)
                moves[(entry, guid)] = moves.GetValueOrDefault((entry, guid)) + ms;
        }

        var facts = new List<string>();
        if (come.Count > 0)
            facts.Add($"Appear: {Join(come.CountBy(entry => entry).Select(c => database.Object(c.Key, false) + (c.Value > 1 ? $" ×{c.Value}" : "")))}");
        if (scene.Ride is { } ride && objects.TryGetValue(ride.Vehicle, out var mount))
        {
            var name = database.Object(mount.Entry, false);
            boards.RemoveAll(board => board == name);
            facts.Add(Describe(ride, name, scene.Quest, database));
        }
        facts.AddRange(boards.Distinct().Select(name => $"The player gets on {name}"));
        if (scene.Step == QuestStep.Action && ItemsOf(events, scene.Trigger) is { Count: > 0 } items)
            facts.Add($"It gives the player {Join(items.Select(database.Item))}");
        if (scene is { Trigger.Type: SniffEventType.PlayerEnterAreatrigger, FirstActors.Count: 0 } && CreditsOf(events, scene) is { Count: > 0 } credits)
            facts.Add($"Nobody is needed for it, a script of the area trigger gives the credit at once: {Join(credits.Select(credit => database.Object(credit, false)))}");
        facts.AddRange(moves.GroupBy(m => m.Key.Entry, m => m.Value).OrderByDescending(ways => ways.Max()).Take(MaxNames).Select(ways => DescribeWays(database.Object(ways.Key, false), [.. ways])));
        // (the end of a fight, or a talk of others: it only happened to be then)
        if (scene.Step == QuestStep.Action)
            lines.RemoveAll(l => l.TimeMs < scene.Trigger.TimeMs - RightBeforeMs);
        var before = lines.Where(l => l.TimeMs < scene.Trigger.TimeMs - SceneBuilder.SameMomentMs).ToList();
        if (hasLines)
            facts.AddRange([.. Describe(before).Select(line => $"Before it: {line}"), .. Describe([.. lines.Except(before)])]);
        if (scene.Trigger.Spell is > 0 and var spell)
            foreach (var entry in scene.Actors.Select(a => objects.GetValueOrDefault(a)).Where(o => o is { IsCreature: true }).Select(o => o!.Entry).Distinct())
                if (HitResults.Of(events, objects, entry, spell).AuraOfCredit is { } aura)
                    facts.Add($"{database.Object(entry, false)} gives a credit for {database.Spell(spell)} only while it has the aura {database.Spell(aura)}");
                else if (HitOutcomes.Of(events, objects, entry, spell) is { IsChoice: true } outcomes)
                    facts.Add($"{database.Object(entry, false)} answers {database.Spell(spell)} in two ways: {outcomes.Describe()}");
        return facts;
    }

    /// <param name="who">all of them</param>
    /// <param name="ways">how long each is on its way</param>
    private static string DescribeWays(string who, IReadOnlyList<long> ways) =>
        ways.Count == 1 ? $"{who} is on its way for {ways[0].Seconds()}" : $"{who} ×{ways.Count} are on their way, the longest one for {ways.Max().Seconds()}";

    /// <summary>What a script gives comes that soon.</summary>
    private const int GivesAfterMs = 1000;

    /// <returns>none when the player loots something or gets a reward in that time</returns>
    private static IReadOnlyList<uint> ItemsOf(IReadOnlyList<SniffEvent> events, SniffEvent deed)
    {
        var items = new List<uint>();
        for (int i = events.FirstAt(deed.TimeMs); i < events.Count && events[i].TimeMs <= deed.TimeMs + GivesAfterMs; ++i)
            if (events[i].Type is SniffEventType.Loot or SniffEventType.QuestReward or SniffEventType.QuestAccept)
                return [];
            else if (events[i] is { Type: SniffEventType.ItemReceived, Id: { } item } && !items.Contains(item))
                items.Add(item);
        return items;
    }

    private static string Describe(PlayerRide ride, string vehicle, uint quest, IStoryDatabase database)
    {
        var casts = ride.Casts.OrderByDescending(c => c.Value).Select(c => $"{database.Spell(c.Key)}{(c.Value > 1 ? $" ×{c.Value}" : "")}").ToList();
        return $"The player sits on {vehicle} {(ride.ToMs is { } end ? $"for {(end - ride.FromMs).Seconds()}" : "(when it gets off is not in the sniff)")}" + (casts.Count > 0 ? $", which casts {Join(casts)}" : "")
            + (ride.Credits.TryGetValue(quest, out var credits) && credits > 0 ? $". The quest gets credit then ({credits.Times()})" : "");
    }

    /// <summary>What an enemy of the player says is garbled, unless the player knows its language.</summary>
    private static IEnumerable<string> Describe(IReadOnlyList<SniffEvent> lines)
    {
        var unclear = lines.Where(l => l.UnclearText != null).ToList();
        var clear = lines.Where(l => l.Text is { Length: > 0 }).ToList();
        if (clear.Count > 0)
            yield return $"{Count(clear)}, the first one: \"{clear[0].Text}\"";
        if (unclear.Count > 0)
            yield return $"{Count(unclear)} in a language which the player does not understand, e.g. \"{unclear[0].UnclearText!.Trim()}\"";

        static string Count(List<SniffEvent> some) => $"{some.Count} {(some.Count == 1 ? "line" : "lines")}";
    }

    internal static string Join(IEnumerable<string> all)
    {
        var list = all.ToList();
        return string.Join(", ", list.Take(MaxNames)) + (list.Count > MaxNames ? $" and {list.Count - MaxNames} more" : "");
    }
}
