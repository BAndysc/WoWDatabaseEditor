using System;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.MapRenderer;
using WDE.Module.Attributes;

namespace WDE.MapSpawns.PositionPicker;

/// <summary>One pick in flight: created on the UI thread, armed and answered by <see cref="Rendering.PositionPicker.PositionPickerModule"/>
/// on the game thread.</summary>
public sealed class PendingPositionPick
{
    public PendingPositionPick(WorldPositionPickRequest request, bool viewWasOpen)
    {
        Request = request;
        ViewWasOpen = viewWasOpen;
    }

    public WorldPositionPickRequest Request { get; }

    /// <summary>The 3D view was open before the pick: it most likely shows the right map already. A request
    /// without a map moves the camera to its current value only then (on a freshly opened view that's a
    /// guess of the map, the coordinates would land somewhere random).</summary>
    public bool ViewWasOpen { get; }

    public TaskCompletionSource<PickedWorldPosition?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Cancel() => Result.TrySetResult(null);
}

[AutoRegister]
[SingleInstance]
public class WorldPositionPickerService : IWorldPositionPickerService
{
    private readonly IGameView gameView;
    // editor UI services, used only when a pick is requested: lazy, so the 3D half also runs in hosts without
    // them (RenderingTester)
    private readonly Lazy<IDocumentManager> documentManagerLazy;
    private readonly Lazy<IModalDialogSuspender> dialogSuspenderLazy;
    private IDocumentManager documentManager => documentManagerLazy.Value;
    private IModalDialogSuspender dialogSuspender => dialogSuspenderLazy.Value;
    private volatile PendingPositionPick? pending;

    public WorldPositionPickerService(IGameView gameView,
        Lazy<IDocumentManager> documentManager,
        Lazy<IModalDialogSuspender> dialogSuspender)
    {
        this.gameView = gameView;
        documentManagerLazy = documentManager;
        dialogSuspenderLazy = dialogSuspender;
    }

    public bool IsSupported => true;

    /// <summary>The pick the game module should arm (read on the game thread).</summary>
    public PendingPositionPick? Pending => pending;

    // UI thread: the awaits below resume there, so the tab and the dialogs are restored on it
    public async Task<PickedWorldPosition?> PickPosition(WorldPositionPickRequest request)
    {
        pending?.Cancel(); // a new pick replaces one still waiting

        var previousDocument = documentManager.ActiveDocument;
        bool viewWasOpen = documentManager.OpenedDocuments.Any(d => d is GameViewModel);
        var pick = new PendingPositionPick(request, viewWasOpen);
        using (dialogSuspender.SuspendOpenDialogs())
        {
            try
            {
                // without a view nobody would ever answer the pick
                if (await gameView.Open() is not { } game || !await game.WaitForInitialized)
                    return null;
            }
            catch (Exception e)
            {
                Console.WriteLine("Position picker: couldn't open the 3D view: " + e.Message);
                return null;
            }

            pending = pick;
            PickedWorldPosition? result;
            try
            {
                result = await pick.Result.Task;
            }
            finally
            {
                if (pending == pick)
                    pending = null;
            }

            // back to the tab the pick started from (the 3D view stays open in the background)
            if (previousDocument != null && documentManager.OpenedDocuments.Contains(previousDocument))
                documentManager.ActiveDocument = previousDocument;
            return result;
        }
    }
}
