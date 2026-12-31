using System.Collections.Concurrent;
using System.ComponentModel;
using WDE.Common.MPQ;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Services;

namespace WDE.SniffRenderer.Rendering;

/// <summary>A sniff_replay_control call: applied by the open replay on the game thread (SniffGameModule.Update),
/// which answers with the replay state.</summary>
public sealed class SniffReplayControlRequest
{
    public string? Sniff { get; init; }
    public double? SeekSeconds { get; init; }
    public bool? Playing { get; init; }
    public float? Speed { get; init; }
    public bool? FollowPlayer { get; init; }
    public bool GoToPlayer { get; init; }
    public bool ToNextEvent { get; init; }
    public bool ToPreviousEvent { get; init; }
    public uint? SelectEntry { get; init; }
    public string? SelectGuid { get; init; }
    public bool GoToSelected { get; init; }
    public bool? SniffDayTime { get; init; }
    public bool? NamesOfUnseen { get; init; }
    public DatabaseSpawnsShown? DatabaseSpawns { get; init; }
    public bool? VisibilityRing { get; init; }
    public bool? FightTexts { get; init; }
    public bool? ClassSpells { get; init; }
    public FilterChange? ChangeFilter { get; init; }
    public bool PlayFiltered { get; init; }
    public int Nearby { get; init; }
    public TaskCompletionSource<SniffReplayControlOutput> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>Hands MCP requests (any thread) to the open sniff replay (game thread): of more than one to the one which was
/// asked for, else to the one opened last. Requests nobody takes time out.</summary>
[AutoRegister]
[SingleInstance]
public class SniffReplayMcpBroker
{
    private readonly ConcurrentQueue<SniffReplayControlRequest> pending = new();
    // in the order they were opened
    private readonly List<(object Replay, string SniffName)> open = new();

    public void Enqueue(SniffReplayControlRequest request) => pending.Enqueue(request);

    public void Opened(object replay, string sniffName)
    {
        lock (open)
            open.Add((replay, sniffName));
    }

    public void Closed(object replay)
    {
        lock (open)
            open.RemoveAll(o => ReferenceEquals(o.Replay, replay));
    }

    public string[] OpenSniffs
    {
        get
        {
            lock (open)
                return open.Select(o => o.SniffName).ToArray();
        }
    }

    /// <summary>The next request, if it is for this replay</summary>
    public bool TryTake(object replay, out SniffReplayControlRequest request)
    {
        request = null!;
        if (!pending.TryPeek(out var next))
            return false;
        lock (open)
        {
            int index = open.Count - 1;
            while (index >= 0 && next.Sniff != null && !open[index].SniffName.Contains(next.Sniff, StringComparison.OrdinalIgnoreCase))
                index--;
            // of a sniff which was closed meanwhile: whoever is here takes it away, it is not theirs
            if (index < 0)
            {
                pending.TryDequeue(out _);
                return false;
            }
            if (!ReferenceEquals(open[index].Replay, replay))
                return false;
        }
        return pending.TryDequeue(out request!);
    }
}

public sealed class SniffReplayControlInput
{
    [Description("When the replays of more sniffs are open: (a part of) the name of the sniff whose replay is meant, by default the one opened last")]
    public string? Sniff { get; init; }

    [Description("Jump to this time of the replay, in seconds from the start")]
    public double? SeekSeconds { get; init; }

    [Description("true = play, false = pause")]
    public bool? Playing { get; init; }

    [Description("Playback speed, e.g. 0.25, 1, 2, 8; negative plays backwards")]
    public float? Speed { get; init; }

    [Description("Keep the camera on the sniffing player while playing")]
    public bool? FollowPlayer { get; init; }

    [Description("Move the camera to the sniffing player now (switching the 3D view to the sniff's map if needed)")]
    public bool GoToPlayer { get; init; }

    [Description("Jump to the next moment when the player accepted, completed, turned in or failed a quest, or somebody said something")]
    public bool ToNextEvent { get; init; }

    [Description("Like ToNextEvent, to the previous such moment")]
    public bool ToPreviousEvent { get; init; }

    [Description("Select the unit or gameobject of this entry which is there at this time of the replay, the nearest to the player (the replay window shows what it does); 0 clears the selection")]
    public uint? SelectEntry { get; init; }

    [Description("Select this object of the sniff: the full guid as sniff_objects and sniff_events give it, or its last hex digits when they are of one object only. Players can be selected this way")]
    public string? SelectGuid { get; init; }

    [Description("Move the camera to the selected unit or gameobject")]
    public bool GoToSelected { get; init; }

    [Description("true = the 3D view has the time of the day which it was in the sniff, false = the time of the view stays as it is set there")]
    public bool? SniffDayTime { get; init; }

    [Description("false = no names above units which have nothing to draw (triggers and other helpers of scripts), true = they are shown again")]
    public bool? NamesOfUnseen { get; init; }

    [Description("Which spawns of the database are drawn while the replay is open: missing = only those which the sniff doesn't have (at first), all, none")]
    public DatabaseSpawnsShown? DatabaseSpawns { get; init; }

    [Description("true = a circle around the player shows how far it sees others, as the sniff tells it (visibilityRange of the answer); false = no circle")]
    public bool? VisibilityRing { get; init; }

    [Description("false = nothing is written above the units of a fight (the health of the hurt, the spell which is cast, the hits which are taken), e.g. for a clean screenshot; true = it is written again")]
    public bool? FightTexts { get; init; }

    [Description("false = the spells of classes which players and their pets cast (attacks, heals, talents) are hidden, what items and quests cast stays; true = they are shown again")]
    public bool? ClassSpells { get; init; }

    [Description("Changes the filter of the sniff with the selected object (selectEntry / selectGuid can be in the same call): only_this, only_entry (all with its entry), add_this, add_entry (besides what the filter shows), hide_this, hide_entry. The replay goes on as it is until playFiltered")]
    public FilterChange? ChangeFilter { get; init; }

    [Description("true = the replay starts again with only what the filter of the sniff shows now, at the same time. Call it when filterChanged of the answer is true")]
    public bool PlayFiltered { get; init; }

    [Description("Also return this many of the units and gameobjects of the sniff which are the nearest to the player at this time of the replay (at most 100)")]
    public int Nearby { get; init; }
}

public sealed class SniffReplayNearbyObject
{
    public required string Guid { get; init; }
    public uint Entry { get; init; }
    public required string Name { get; init; }
    public bool IsGameObject { get; init; }
    public float Distance { get; init; }
    public required float[] Position { get; init; }
    [Description("null when the sniff never said the health of it")]
    public int? HealthPercent { get; init; }
    public bool InCombat { get; init; }
}

public sealed class SniffReplayControlOutput
{
    public required string SniffName { get; init; }
    public double TimeSeconds { get; init; }
    public double TotalSeconds { get; init; }
    public bool Playing { get; init; }
    public float Speed { get; init; }
    public bool FollowPlayer { get; init; }
    public int ReplayMapId { get; init; }
    public int ViewMapId { get; init; }

    [Description("The maps which the server laid over the map of the player at this time (terrain swaps): the ground of the view is theirs where they have any.")]
    public uint[]? TerrainSwaps { get; init; }
    public float[]? PlayerPosition { get; init; }

    [Description("From how far the player saw others, in yards: how far away they were when the server told of them, over the whole sniff. Null when the sniff doesn't tell")]
    public float? VisibilityRange { get; init; }

    [Description("From how far the things which are seen from far away were seen, in yards. Null when the sniff has none")]
    public float? FarVisibilityRange { get; init; }
    public string? SelectedGuid { get; init; }
    public uint? SelectedEntry { get; init; }
    public string? SelectedName { get; init; }
    public float[]? SelectedPosition { get; init; }
    public long? SelectedHealth { get; init; }
    public long? SelectedMaxHealth { get; init; }
    public string? SelectedTargetGuid { get; init; }
    public string? SelectedTargetName { get; init; }
    [Description("Of a selected unit which is shown: the animation it loops, the one its model really has for it (after fallbacks), if it moves and how fast (yards per second).")]
    public string? SelectedAnimation { get; init; }
    public string? SelectedAnimationPlayed { get; init; }
    public bool? SelectedMoving { get; init; }
    public float? SelectedSpeed { get; init; }
    public bool SniffDayTime { get; init; }
    [Description("The filter of the sniff shows something else than what is played")]
    public bool FilterChanged { get; init; }
    [Description("Only when asked for with 'nearby': the nearest first")]
    public SniffReplayNearbyObject[]? Nearby { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SniffReplayControlTool : McpTool<SniffReplayControlInput, SniffReplayControlOutput>
{
    private readonly SniffReplayMcpBroker broker;
    private readonly Lazy<IMpqService> mpqService;

    public SniffReplayControlTool(SniffReplayMcpBroker broker, Lazy<IMpqService> mpqService)
    {
        this.broker = broker;
        this.mpqService = mpqService;
    }

    public override string Name => "sniff_replay_control";
    public override string Description => "Controls the sniff replay shown in the 3D view (start one with packet_dump and the 'Sniff Replay' dumper): seek, jump to the next or previous quest event or text, play/pause, speed, follow or go to the sniffing player, select a unit or gameobject by its entry and go to it. All arguments are optional - with none it only returns the replay state (with what is selected, if anything).";
    public override bool Mutating => true;

    protected override async Task<SniffReplayControlOutput> Execute(SniffReplayControlInput input, CancellationToken token)
    {
        if (input.Sniff != null && broker.OpenSniffs is { Length: > 0 } sniffs && !sniffs.Any(s => s.Contains(input.Sniff, StringComparison.OrdinalIgnoreCase)))
            throw new McpToolException($"No replay of the sniff '{input.Sniff}' is open, there are: {string.Join(", ", sniffs)}");
        var request = new SniffReplayControlRequest
        {
            Sniff = input.Sniff,
            SeekSeconds = input.SeekSeconds,
            Playing = input.Playing,
            Speed = input.Speed,
            FollowPlayer = input.FollowPlayer,
            GoToPlayer = input.GoToPlayer,
            ToNextEvent = input.ToNextEvent,
            ToPreviousEvent = input.ToPreviousEvent,
            SelectEntry = input.SelectEntry,
            SelectGuid = input.SelectGuid,
            GoToSelected = input.GoToSelected,
            SniffDayTime = input.SniffDayTime,
            NamesOfUnseen = input.NamesOfUnseen,
            DatabaseSpawns = input.DatabaseSpawns,
            VisibilityRing = input.VisibilityRing,
            FightTexts = input.FightTexts,
            ClassSpells = input.ClassSpells,
            ChangeFilter = input.ChangeFilter,
            PlayFiltered = input.PlayFiltered,
            Nearby = input.Nearby
        };
        broker.Enqueue(request);
        var winner = await Task.WhenAny(request.Done.Task, Task.Delay(5000, token));
        token.ThrowIfCancellationRequested();
        if (winner != request.Done.Task)
        {
            request.Done.TrySetCanceled();
            throw new McpToolException(mpqService.Value.IsConfigured()
                ? "No sniff replay is open in the 3D view - start one with packet_dump and the 'Sniff Replay' dumper."
                : "The 3D view can't show a replay: the folder of the game client is not set in the settings, or is not there now.");
        }
        return await request.Done.Task;
    }
}
