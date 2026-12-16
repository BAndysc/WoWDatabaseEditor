using System.Collections.Concurrent;
using TheEngine.ECS;

namespace TheEngine.Utils;

internal class NaiveThreadPool : System.IDisposable
{
    internal static NaiveThreadPool Pool = new();
    private Thread[] threads;
    private SemaphoreSlim[] semaphores;
    private ManualResetEventSlim[] resetEvents;
    private Action<int>? task;
    private volatile bool running;

    public static int ThreadCount => Environment.ProcessorCount;

    private NaiveThreadPool()
    {
        threads = new Thread[Environment.ProcessorCount];
        semaphores = new SemaphoreSlim[Environment.ProcessorCount];
        resetEvents = new ManualResetEventSlim[Environment.ProcessorCount];

        running = true;
        for (int i = 0; i < threads.Length; i++)
        {
            semaphores[i] = new SemaphoreSlim(0);
            resetEvents[i] = new ManualResetEventSlim(false);
            int index = i;
            threads[i] = new Thread(() => Run(index));
            threads[i].Name = "NaiveThreadPoolThread" + i;
            threads[i].Start();
        }
    }

    public void Dispose()
    {
        running = false;
        task = null;
        for (int i = 0; i < semaphores.Length; ++i)
            semaphores[i].Release();
    }

    private void Run(int index)
    {
        while (running)
        {
            try
            {
                semaphores[index].Wait();
                task?.Invoke(index);
                resetEvents[index].Set();
            }
            catch (Exception e)
            {
                if (running)
                {
                    Console.WriteLine("ERROR, Operation cancelled, but thread still running!" + e);
                    throw new Exception("ERROR, Operation cancelled, but thread still running!", e);
                }
                return;
            }
        }
        Console.WriteLine("Work thread " + index + " stopped.");
    }

    public void InvokeParallel(Action<int> action, int count)
    {
        if (count != Environment.ProcessorCount)
            throw new Exception("This is a naive thread pool, it can't really handle parallel tasks.");

        task = action;

        // the calling thread runs slice 0 itself instead of idling until the workers finish (it used
        // to wake all N workers and then block: one wake-up fewer and one more core doing work)
        for (int i = 1; i < semaphores.Length; ++i)
            semaphores[i].Release();

        try
        {
            action(0);
        }
        finally
        {
            for (int i = 1; i < resetEvents.Length; ++i)
                resetEvents[i].Wait();

            for (int i = 1; i < resetEvents.Length; ++i)
                resetEvents[i].Reset();

            task = null;
        }
    }
}
