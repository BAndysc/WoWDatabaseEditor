using System;
using System.Numerics;
using System.Threading.Tasks;
using WDE.Module.Attributes;

namespace WDE.Common.Services;

public sealed class WorldPositionPickRequest
{
    /// <summary>What is being picked, shown in the 3D view ("Target position", "Spawn position"...).</summary>
    public string? Title { get; init; }

    /// <summary>The map to pick on; null = the map the 3D view shows.</summary>
    public int? MapId { get; init; }

    /// <summary>The current value: the camera starts there when it is set (and not 0,0,0).</summary>
    public Vector3? Initial { get; init; }

    /// <summary>The current orientation, kept when the user just clicks (no facing drag).</summary>
    public float? InitialOrientation { get; init; }

    /// <summary>false = only a position is picked (e.g. waypoint-like targets without a facing).</summary>
    public bool WithOrientation { get; init; } = true;
}

/// <summary>A picked point. <c>HasOrientation</c> is false when the user only clicked: <c>Orientation</c>
/// is then the request's InitialOrientation (or 0) and callers may keep their own value.</summary>
public readonly record struct PickedWorldPosition(int MapId, float X, float Y, float Z, float Orientation, bool HasOrientation);

/// <summary>
/// Picks a world position in the 3D view: switches to (or opens) the 3D view with the position picker
/// active, the user clicks a point (click-drag sets the facing), then it switches back to the tab that
/// was active before. Open modal dialogs are moved aside for the time of the pick.
/// </summary>
[UniqueProvider]
public interface IWorldPositionPickerService
{
    /// <summary>false when the 3D view is not available in this build/configuration.</summary>
    bool IsSupported { get; }

    /// <summary>null when the user cancelled (Esc, another tool, the 3D view closed).</summary>
    Task<PickedWorldPosition?> PickPosition(WorldPositionPickRequest request);
}

[FallbackAutoRegister]
public class NoWorldPositionPickerService : IWorldPositionPickerService
{
    public bool IsSupported => false;
    public Task<PickedWorldPosition?> PickPosition(WorldPositionPickRequest request) => Task.FromResult<PickedWorldPosition?>(null);
}

/// <summary>
/// Moves the open modal dialogs out of the way (detached from their owner, so the main window takes
/// input again, and out of sight) without closing them - for interactions that need the main window
/// while a dialog is open, like picking a position in the 3D view. Dispose the result to bring them back.
/// </summary>
[UniqueProvider]
public interface IModalDialogSuspender
{
    IDisposable SuspendOpenDialogs();
}

[FallbackAutoRegister]
public class NoModalDialogSuspender : IModalDialogSuspender
{
    public IDisposable SuspendOpenDialogs() => new EmptyDisposable();

    private sealed class EmptyDisposable : IDisposable
    {
        public void Dispose() { }
    }
}
