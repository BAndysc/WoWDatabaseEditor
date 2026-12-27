using System.Collections.Concurrent;

namespace TheEngine.Utils;

/// <summary>Threads for the long work next to the frames, e.g. reading and unpacking files. Fewer than the computer has
/// cores: with all of them taken the frame, which does a part of its work on several threads too, waits for a
/// free one.</summary>
internal sealed class BackgroundThreads : IDisposable
{
    [ThreadStatic] private static bool isBackgroundThread;

    private readonly BlockingCollection<Action> work = new();

    public BackgroundThreads()
    {
        int count = Math.Max(2, Environment.ProcessorCount / 2);
        for (int i = 0; i < count; ++i)
            new Thread(Run) { Name = "Background work " + i, IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
    }

    public static bool IsCurrent => isBackgroundThread;

    public void Post(Action action)
    {
        try
        {
            work.Add(action);
        }
        catch (InvalidOperationException)
        {
            // closed already: what still runs has to come to its end
            ThreadPool.UnsafeQueueUserWorkItem(static a => a(), action, false);
        }
    }

    private void Run()
    {
        isBackgroundThread = true;
        foreach (var action in work.GetConsumingEnumerable())
            action();
    }

    // (the threads end when they are done with what is left)
    public void Dispose() => work.CompleteAdding();
}
