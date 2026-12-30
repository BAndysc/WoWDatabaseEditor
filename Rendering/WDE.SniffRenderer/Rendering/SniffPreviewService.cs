using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Prism.Events;
using WDE.MapRenderer;
using WDE.MapSpawns.Mcp;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.Phases;
using WDE.MapSpawns.Models.Waypoints;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction;
using WDE.QueryGenerators.Base;
using Vector3 = System.Numerics.Vector3;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Paths go to the waypoint tool, spawns are placed as new spawns which are not saved yet.</summary>
[AutoRegister]
[SingleInstance]
public class SniffPreviewService : ISniffPreviewService
{
    /// <summary>The first start of the 3D view can take long.</summary>
    private static readonly TimeSpan StartTime = TimeSpan.FromSeconds(60);
    private const float CameraHeight = 15;
    /// <summary>Spawns further apart can't be seen all at once: the first one is shown.</summary>
    private const float MaxSpawnsRadius = 60;
    private const float CameraDistance = 25;

    private readonly IEventAggregator eventAggregator;
    private readonly Lazy<IGameView> gameView;
    private readonly IGamePhaseService gamePhases;
    private readonly IEnumerable<ISpawnPhaseProvider> phaseProviders;

    public SniffPreviewService(IEventAggregator eventAggregator, Lazy<IGameView> gameView, IGamePhaseService gamePhases,
        IEnumerable<ISpawnPhaseProvider> phaseProviders)
    {
        this.gamePhases = gamePhases;
        this.phaseProviders = phaseProviders;
        this.eventAggregator = eventAggregator;
        this.gameView = gameView;
    }

    public async Task Show(IReadOnlyList<SniffPreview> previews)
    {
        if (previews.Count == 0)
            return;
        WDE.Common.USAGE.Count("3d_action", ("action", "sniff_suggestion"));
        var paths = previews.OfType<SniffPreview.Path>().ToList();
        var spawns = previews.OfType<SniffPreview.Spawn>().ToList();
        // the camera sees all of what is opened
        var places = paths.Count > 0 ? paths[0].Points.Select(p => new Vector3(p.X, p.Y, p.Z)).ToList() : spawns.Select(s => s.Position).ToList();
        var center = (places.Aggregate(Vector3.Min) + places.Aggregate(Vector3.Max)) / 2;
        var radius = places.Max(p => Vector3.Distance(p, center));
        if (paths.Count == 0 && radius > MaxSpawnsRadius)
            (center, radius) = (places[0], 0);

        if (await gameView.Value.Open() == null || !await FlyTo(previews[0].Map, center, radius))
            return;

        if (paths.Count > 0)
            eventAggregator.GetEvent<WaypointImportRequestedEvent>().Publish(new WaypointImportRequest
            {
                Map = paths[0].Map, AttachEntry = paths[0].Entry, AttachGuid = paths[0].Guid, OfEntry = paths[0].OfEntry, Comment = paths[0].Comment, Points = paths[0].Points.ToList(),
                Movement = paths[0].Movement, IsOneSpline = paths[0].IsOneSpline,
                Others = paths.Skip(1).Where(p => p.Map == paths[0].Map).Select(p => (IReadOnlyList<Vector3>)p.Points.Select(w => new Vector3(w.X, w.Y, w.Z)).ToList()).ToList()
            });
        // (sniffs have ids of phases, not masks)
        bool withPhases = phaseProviders.Any(p => p.PhaseIdColumn != null);
        if (withPhases)
            ShowPhases(spawns);
        foreach (var spawn in spawns)
            eventAggregator.GetEvent<SpawnCreateRequestedEvent>().Publish(new SpawnCreateRequest(spawn.IsCreature, spawn.Entry, spawn.Map, spawn.Position, spawn.Orientation, spawn.Rotation,
                withPhases && spawn.Phase is { } phase ? new SpawnPhase(0, (int)phase, 0) : null, Select: spawns.Count == 1));
    }

    /// <summary>The new spawns would be hidden otherwise.</summary>
    private void ShowPhases(List<SniffPreview.Spawn> spawns)
    {
        foreach (var spawn in spawns)
        {
            if (spawn.Phase is not { } phase)
                continue;
            // with no phase chosen the spawns of the default one are shown, this has to stay so
            if (gamePhases.ActivePhases.Count == 0)
                gamePhases.GetOrAddPhase(GamePhaseService.DefaultPhase).Active = true;
            gamePhases.GetOrAddPhase(phase).Active = true;
        }
    }

    private async Task<bool> FlyTo(int map, Vector3 center, float radius)
    {
        // a view which has just been opened doesn't listen yet
        var end = DateTime.UtcNow + StartTime;
        while (DateTime.UtcNow < end)
        {
            var request = new CameraFlyToRequest { Map = map, Position = center + new Vector3(CameraDistance + radius * 0.6f, 0, CameraHeight + radius), LookAt = center, Fly = false };
            eventAggregator.GetEvent<CameraFlyToRequestedEvent>().Publish(request);
            if (await Task.WhenAny(request.Done.Task, Task.Delay(1000)) == request.Done.Task)
                return !request.Done.Task.IsCanceled;
        }
        return false;
    }

}
