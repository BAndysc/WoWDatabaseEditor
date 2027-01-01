using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Extraction;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <param name="Document">its index</param>
/// <param name="Sniff">its events</param>
public readonly record struct SniffDocument(int Document, SniffEventCollector Sniff);

public sealed record ScriptPlay
{
    public required int DocumentIndex { get; init; }
    public required int FromPacket { get; init; }
    public required int ToPacket { get; init; }
    public required IReadOnlyList<string> Actors { get; init; }
    [Description("How many of the steps which could be compared are right, in percent. Omitted = none could be compared, e.g. the creature was out of sight")]
    public int? Score { get; init; }
}

public sealed record WrongPlayedStep
{
    public required ScriptRow Place { get; init; }
    public required string What { get; init; }
    public required VerificationResult Result { get; init; }
    public required string? Why { get; init; }
    [Description("In how many of the compared plays it is wrong")]
    public required int WrongIn { get; init; }
    [Description("In how many plays it could be compared")]
    public required int ComparedIn { get; init; }
}

public sealed record PlayedScript
{
    public required string Script { get; init; }
    public required string StartedBy { get; init; }
    [Description("How often its start happened in the sniffs")]
    public required int Happened { get; init; }
    [Description("How many of the steps are right in most of the plays, in percent. What the creature does and the script does not is not counted. Omitted = nothing could be compared")]
    public int? Score { get; init; }
    [Description("The steps which are wrong in most of the plays")]
    public required IReadOnlyList<WrongPlayedStep> Wrong { get; init; }
    [Description("Where it was compared. For all details, also for what the script lacks, call sniff_verify_scene with this packet range and these actors")]
    public required IReadOnlyList<ScriptPlay> Plays { get; init; }
    [Description("The pause between the start and the first step is another one in the sniff")]
    public string? WrongStart { get; init; }
}

public sealed record PlayedScripts
{
    [Description("The ones whose start happened in the sniffs")]
    public required IReadOnlyList<PlayedScript> Played { get; init; }
    [Description("The start of these never happened in the sniffs, so nothing tells if they are right")]
    public required IReadOnlyList<string> NeverStarted { get; init; }

    /// <returns>null = nothing is wrong in them</returns>
    public string? DescribeWrong() =>
        Played.Where(p => p.Wrong.Count > 0 || p.WrongStart != null).Select(p => $"{p.Script}{(p.Score is { } score ? $" (score {score})" : "")}").ToList() is { Count: > 0 } wrong
            ? $"The score is only about fights and timers, but scenes of the script are wrong: {string.Join(", ", wrong)}, see scenes.played" : null;
}

/// <summary>Finds in the sniffs every time when the scripts of a creature had to start, and compares what came then.</summary>
public sealed class ScriptPlays(ISniffSceneReader reader, ISniffScriptReader creatures, IDatabaseProvider database, IDbcSpellService spells, IHitScriptsProvider? hitScripts)
{
    /// <summary>More of the same tell nothing new.</summary>
    private const int MaxPlays = 5;
    private const int MaxSceneMs = 5 * 60 * 1000;
    /// <summary>The sniff can be late.</summary>
    private const int LateMs = 3000;
    /// <summary>The script starts at once, so what comes much later has another pause.</summary>
    private const int StartToleranceMs = 1500;
    private const int EarlyLineMs = 500;

    /// <param name="Play">where it is</param>
    /// <param name="Verified">null = the creature did nothing, or the script did not have to start</param>
    /// <param name="WrongStartMs">how much later than its start the script fits, null = it is right</param>
    private readonly record struct ComparedPlay(ScriptPlay Play, SceneVerification? Verified, long? WrongStartMs);

    /// <returns>null = the creature has no script with a start which a sniff shows</returns>
    public async Task<PlayedScripts?> Verify(uint entry, IReadOnlyList<SniffDocument> sniffs, ScriptDrafts drafts, CancellationToken token)
    {
        var scenes = await reader.Read(new SceneScripts(null, null, drafts),
            new SceneContent(entry, [entry], []) { Spells = spells, Hits = SpellHits.Of(sniffs.Select(s => s.Sniff), entry),
            SummonerEntry = sniffs.Select(s => s.Sniff.ObjectsByGuid().SummonerOf(entry)).FirstOrDefault(s => s != null),
            NeverFights = !sniffs.Any(s => s.Sniff.Events.Any(e => e.IsFightOf(entry))) });
        var ownScripts = new Dictionary<uint, ScriptedScene>();
        var played = new List<PlayedScript>();
        var neverStarted = new List<string>();
        foreach (var scene in scenes)
        {
            if (scene is not { Trigger: { } trigger, NeverStarts: null } || !IsMoreThanFights(scene, trigger))
                continue;
            token.ThrowIfCancellationRequested();
            var others = scenes.Where(s => s != scene).ToList();
            foreach (var actor in scene.Steps.Select(s => s.Entry).Distinct())
            {
                if (!ownScripts.TryGetValue(actor, out var own))
                    own = ownScripts[actor] = ScriptedScene.OfCreature(actor, await creatures.ReadCreature(actor, actor, drafts));
                others.Add(own);
            }
            var happened = 0;
            var plays = new List<ComparedPlay>();
            foreach (var (document, sniff) in sniffs)
            {
                var objects = sniff.ObjectsByGuid();
                var starts = TriggerOccurrences.Find(trigger, sniff.Events, entry, objects);
                happened += starts.Count;
                for (int i = 0; i < starts.Count && plays.Count < MaxPlays; ++i)
                    if (await Compare(entry, scene, others, new SniffDocument(document, sniff), starts[i], EndOf(scene, starts, i)) is { } play)
                        plays.Add(play);
            }
            if (happened == 0)
                neverStarted.Add($"{scene.Name}: {trigger}");
            else
                played.Add(Summarize(scene, trigger, happened, plays));
        }
        return played.Count + neverStarted.Count == 0 ? null : new PlayedScripts { Played = played, NeverStarted = neverStarted };
    }

    /// <summary>The lines and the spells of a spawn, of a fight and of a death are compared with all fights.</summary>
    private static bool IsMoreThanFights(ScriptedScene scene, ScriptedTrigger trigger) =>
        trigger.Kind is not (SceneTriggerKind.Spawn or SceneTriggerKind.Aggro or SceneTriggerKind.Death or SceneTriggerKind.LowHealth) ||
        scene.Steps.Any(s => s.Place.Script != scene.Name || s.Kind is not (SceneStepKind.Talk or SceneStepKind.Cast));

    /// <summary>The same creature begins again with the next start.</summary>
    private static long EndOf(ScriptedScene scene, List<TriggerOccurrence> starts, int index)
    {
        var length = scene.Steps.Count == 0 ? 0 : scene.Steps.Max(s => Math.Max(s.Time.Max, s.Arrival.Max));
        var end = starts[index].TimeMs + Math.Min(length, MaxSceneMs) + LateMs;
        for (int i = index + 1; i < starts.Count && starts[i].TimeMs < end; ++i)
            if (starts[i].Actor == starts[index].Actor && starts[i].TimeMs > starts[index].TimeMs + SceneBuilder.SameMomentMs)
                return starts[i].TimeMs - 1;
        return end;
    }

    /// <returns>null = nobody with the script was there</returns>
    private async Task<ComparedPlay?> Compare(uint entry, ScriptedScene scene, IReadOnlyList<ScriptedScene> others, SniffDocument document, TriggerOccurrence start, long endMs)
    {
        var events = document.Sniff.Events;
        int from = events.FirstAt(start.TimeMs - SceneBuilder.SameMomentMs), to = events.FirstAt(endMs + 1) - 1;
        if ((start.Actor ?? FindActor(document.Sniff, from, to, entry, start.Place)) is not { } main)
            return null;
        from = WithEarlyLines(events, from, main);
        var actors = new List<string> { main };
        foreach (var other in scene.Steps.Select(s => s.Entry).Where(e => e != entry && e != 0).Distinct())
            if (FindActor(document.Sniff, from, to, other, PlaceOf(events, main, from, to)) is { } actor)
                actors.Add(actor);
        var play = new ScriptPlay { DocumentIndex = document.Document, FromPacket = events[from].Packet, ToPacket = events[to].Packet, Actors = actors };
        // the notes are about drafts
        var seen = await SniffScene.Load(document.Sniff, actors, play.FromPacket, play.ToPacket, spells, database, hitScripts, []);
        if (seen.Steps.Count == 0)
            return new ComparedPlay(play, null, null);
        var triggeredAt = start.TimeMs - seen.StartMs;
        var verified = seen.Verify(scene, others, spells, triggeredAt);
        if (scene.StartsSometimes && verified.Matched == 0)
            return new ComparedPlay(play, null, null);
        var late = verified.StartsAt - triggeredAt;
        return new ComparedPlay(play with { Score = ScoreOf(verified) }, verified, verified.Matched > 0 && Math.Abs(late) > StartToleranceMs ? late : null);
    }

    /// <summary>What a summoned creature says at once can come before the packet which shows it.</summary>
    private static int WithEarlyLines(IReadOnlyList<SniffEvent> events, int from, string actor)
    {
        for (int i = from - 1; i >= 0 && events[from].TimeMs - events[i].TimeMs <= SceneBuilder.SameMomentMs + EarlyLineMs; --i)
            if (events[i].Guid == actor)
            {
                if (events[i].Type != SniffEventType.Chat)
                    break;
                return WithEarlyLines(events, i, actor);
            }
        return from;
    }

    private static int? ScoreOf(SceneVerification verified)
    {
        int right = verified.Steps.Count(s => s.Result == VerificationResult.Confirmed), compared = verified.Steps.Count(s => s.Result != VerificationResult.CantTell);
        return Amounts.Percent(right, compared);
    }


    /// <summary>The one of the entry which acts from one event to the other: the closest one to the place, without a place the first one.</summary>
    private static string? FindActor(SniffEventCollector sniff, int from, int to, uint entry, ScenePosition? near)
    {
        var events = sniff.Events;
        var objects = sniff.ObjectsByGuid();
        string? closest = null;
        var distance = float.MaxValue;
        for (int i = from; i <= to; ++i)
        {
            if (events[i] is not { Guid: { } guid, IsOfCreature: true } e || e.Entry != entry || !SceneBuilder.IsStep(e))
                continue;
            if (near is not { } place)
                return guid;
            var away = ScenePosition.Of(e.Position ?? objects.GetValueOrDefault(guid)?.FirstPosition) is { } at ? at.DistanceTo(place) : float.MaxValue;
            if (closest == null || away < distance)
                (closest, distance) = (guid, away);
        }
        return closest;
    }

    private static ScenePosition? PlaceOf(IReadOnlyList<SniffEvent> events, string actor, int from, int to)
    {
        for (int i = from; i <= to; ++i)
            if (events[i].Guid == actor && ScenePosition.Of(events[i].Position) is { } place)
                return place;
        return null;
    }

    private static PlayedScript Summarize(ScriptedScene scene, ScriptedTrigger trigger, int happened, IReadOnlyList<ComparedPlay> plays)
    {
        var wrong = new List<WrongPlayedStep>();
        var compared = 0;
        // a step can have several checks, e.g. for a buddy which is too far away
        foreach (var step in plays.SelectMany(p => p.Verified?.Steps ?? []).Where(s => s.Result != VerificationResult.CantTell).GroupBy(s => (s.Place, s.What)))
        {
            ++compared;
            var (all, bad) = (step.Count(), step.Where(s => s.Result != VerificationResult.Confirmed).ToList());
            if (bad.Count * 2 > all)
                wrong.Add(new WrongPlayedStep { Place = step.Key.Place, What = step.Key.What, Result = bad[0].Result, Why = bad[0].Why, WrongIn = bad.Count, ComparedIn = all });
        }
        var starts = plays.Where(p => p.Verified is { Matched: > 0 }).ToList();
        var wrongStarts = starts.Select(p => p.WrongStartMs).OfType<long>().ToList();
        return new PlayedScript
        {
            Script = scene.Name, StartedBy = trigger.ToString(), Happened = happened, Score = Amounts.Percent(compared - wrong.Count, compared), Wrong = wrong, Plays = [.. plays.Select(p => p.Play)],
            WrongStart = wrongStarts.Count * 2 <= starts.Count ? null
                : $"The steps are right only when the script starts {string.Join(", ", wrongStarts.Select(ms => $"{ms.Seconds()}"))} after its trigger: " +
                    "change the first pause, or something else starts it"
        };
    }
}
