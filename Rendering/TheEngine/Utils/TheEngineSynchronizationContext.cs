namespace TheEngine.Utils;

public sealed class TheEngineSynchronizationContext : SynchronizationContext
{
    private readonly Engine engine;
    private readonly int mainThreadId;
    private int trackedCount = 0;
    private DoubleBufferedList<WorkRequest> work;

    public TheEngineSynchronizationContext(Engine engine, int mainThreadId)
    {
        this.engine = engine;
        this.mainThreadId = mainThreadId;
        work = new();
    }

    private TheEngineSynchronizationContext(TheEngineSynchronizationContext parent)
    {
        this.engine = parent.engine;
        this.mainThreadId = parent.mainThreadId;
        this.work = parent.work;
    }

    // Send will process the call synchronously. If the call is processed on the main thread, we'll invoke it
    // directly here. If the call is processed on another thread it will be queued up like POST to be executed
    // on the main thread and it will wait. Once the main thread processes the work we can continue
    public override void Send(SendOrPostCallback callback, object? state)
    {
        if (engine.InFrame && mainThreadId == Thread.CurrentThread.ManagedThreadId)
        {
            callback(state);
        }
        else
        {
            using var waitHandle = new ManualResetEvent(false);
            work.Add(new WorkRequest(callback, state, waitHandle));
            waitHandle.WaitOne();
        }
    }

    public override void OperationStarted() { Interlocked.Increment(ref trackedCount); }
    public override void OperationCompleted() { Interlocked.Decrement(ref trackedCount); }

    // Post will add the call to a task list to be executed later on the main thread then work will continue asynchronously
    public override void Post(SendOrPostCallback callback, object state)
    {
        work.Add(new WorkRequest(callback, state));
    }

    // CreateCopy returns a new UnitySynchronizationContext object, but the queue is still shared with the original
    public override SynchronizationContext CreateCopy()
    {
        return new TheEngineSynchronizationContext(this);
    }

    /// <summary>How long the queued work runs in one frame. When a map is loaded, hundreds of loads end at about
    /// the same time: all of them continued in one frame stopped it for most of a second.</summary>
    public static double FrameBudgetMs { get; private set; } = MinFrameBudgetMs;

    private const double MinFrameBudgetMs = 8;
    private const double MaxFrameBudgetMs = 16;
    // of the time from a frame to the next one
    private const double FrameBudgetShare = 0.5;

    /// <summary>Frames which are far apart (a limit of frames, e.g. of a window in the background) have more time
    /// each, or the same load would take twice as long.</summary>
    public static void SetFrameInterval(double milliseconds) =>
        FrameBudgetMs = Math.Clamp(milliseconds * FrameBudgetShare, MinFrameBudgetMs, MaxFrameBudgetMs);

    // what was posted and has not run yet, in the order in which it came
    private readonly Queue<WorkRequest> waiting = new();

    /// <summary>Runs the work which was posted, the oldest first, until it is done or the time of the frame for it
    /// is over: the rest waits for the next frame.</summary>
    /// <param name="everything">no limit of time, e.g. when no frame is going to follow</param>
    public void ExecuteTasks(bool everything = false)
    {
        var posted = work.Collect();
        foreach (var todo in posted)
            waiting.Enqueue(todo);
        posted.Clear();

        if (waiting.Count == 0)
            return;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (waiting.TryDequeue(out var todo))
        {
            todo.Invoke();
            if (!everything && System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds >= FrameBudgetMs)
                break;
        }
    }

    private readonly struct WorkRequest
    {
        private readonly SendOrPostCallback delegateCallback;
        private readonly object? delegateState;
        private readonly ManualResetEvent? waitHandle;

        public WorkRequest(SendOrPostCallback callback, object? state, ManualResetEvent? waitHandle = null)
        {
            delegateCallback = callback;
            delegateState = state;
            this.waitHandle = waitHandle;
        }

        public void Invoke()
        {
            try
            {
                delegateCallback(delegateState);
            }
            finally
            {
                waitHandle?.Set();
            }
        }
    }
}