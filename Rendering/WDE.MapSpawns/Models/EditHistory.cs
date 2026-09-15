namespace WDE.MapSpawns.Models;

/// <summary>One undoable edit of a 3D tool editor: an action object that captured the touched
/// values BEFORE the mutation (and keeps its after-values current while a continuous gesture is
/// open) and applies them back by plain assignment. Undo/redo never re-run editor logic - they
/// only restore captured data, so an action cannot "invert" incorrectly.</summary>
public interface IEditAction
{
    /// <summary>Human-readable operation name ("Move point"...), surfaced by
    /// <see cref="EditHistory.NextUndo"/> for tooltips.</summary>
    string Description { get; }

    void Undo();
    void Redo();
}

/// <summary>
/// The bounded action-based undo/redo stack shared by the 3D tool editors (one instance per
/// editor service / edited document). Continuous gestures (a per-frame drag, per-keystroke
/// typing) stay ONE action: the first edit pushes it, subsequent edits of the same
/// (gestureKind, gestureKey) within the coalesce window fetch it via
/// <see cref="TryContinueGesture{T}"/> and update its after-values in place - no allocation on
/// the hot path. Undo/redo and any push break the open gesture, so a later same-kind edit starts
/// a new step.
/// </summary>
public sealed class EditHistory
{
    private const int MaxSteps = 64;
    private const long CoalesceWindowMs = 1000;

    private readonly List<IEditAction> undoStack = new();
    private readonly List<IEditAction> redoStack = new();

    // the open gesture: the last pushed action while its (kind, key) keeps repeating in-window.
    // kind 0 = "never coalesces" by convention (structural one-shot edits).
    private int gestureKind;
    private long gestureKey;
    private long gestureTime;
    private IEditAction? gestureAction;

    public bool CanUndo => undoStack.Count > 0;
    public bool CanRedo => redoStack.Count > 0;

    /// <summary>Name of the operation Undo/Redo would apply, null when the stack is empty.</summary>
    public string? NextUndo => undoStack.Count > 0 ? undoStack[^1].Description : null;
    public string? NextRedo => redoStack.Count > 0 ? redoStack[^1].Description : null;

    /// <summary>The still-open gesture action for (kind, key), or null - then the caller must
    /// construct and <see cref="Push"/> a new action. Callers update the returned action's
    /// after-values in place; the sliding window keeps a long drag one step.</summary>
    public T? TryContinueGesture<T>(int kind, long key) where T : class, IEditAction
    {
        long now = Environment.TickCount64;
        if (kind != 0 && kind == gestureKind && key == gestureKey &&
            now - gestureTime <= CoalesceWindowMs &&
            undoStack.Count > 0 && ReferenceEquals(undoStack[^1], gestureAction) &&
            gestureAction is T action)
        {
            gestureTime = now;
            return action;
        }
        return null;
    }

    /// <summary>Records an already-applied edit. Pass a non-zero <paramref name="gestureKind"/>
    /// (+ key) to open a gesture that subsequent same-kind edits coalesce into.</summary>
    public void Push(IEditAction action, int gestureKind = 0, long gestureKey = 0)
    {
        redoStack.Clear();
        undoStack.Add(action);
        if (undoStack.Count > MaxSteps)
            undoStack.RemoveAt(0);

        this.gestureKind = gestureKind;
        this.gestureKey = gestureKey;
        gestureTime = Environment.TickCount64;
        gestureAction = gestureKind != 0 ? action : null;
    }

    public bool Undo()
    {
        if (undoStack.Count == 0)
            return false;
        var action = undoStack[^1];
        undoStack.RemoveAt(undoStack.Count - 1);
        action.Undo();
        redoStack.Add(action);
        BreakGesture();
        return true;
    }

    public bool Redo()
    {
        if (redoStack.Count == 0)
            return false;
        var action = redoStack[^1];
        redoStack.RemoveAt(redoStack.Count - 1);
        action.Redo();
        undoStack.Add(action);
        BreakGesture();
        return true;
    }

    /// <summary>Drops both stacks (map load / revert - the discarded edits must not stay undoable).</summary>
    public void Clear()
    {
        undoStack.Clear();
        redoStack.Clear();
        BreakGesture();
    }

    /// <summary>Closes the open gesture so the next same-kind edit starts a new undo step.</summary>
    public void BreakGesture()
    {
        gestureAction = null;
        gestureKind = 0;
    }
}
