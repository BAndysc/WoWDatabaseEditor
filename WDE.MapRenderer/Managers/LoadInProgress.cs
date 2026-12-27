using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace WDE.MapRenderer.Managers;

/// <summary>
/// Stands by a load which others can wait for. When the load ends without an answer (an exception in the middle of
/// it), the ones who wait get "nothing" and the load is no longer in progress: without this they waited for ever,
/// and with them everything which waited for them.
/// Use: <c>using var guard = new LoadInProgress&lt;K, V&gt;(inProgress, key, completion);</c> right after the task of
/// the completion is put to the dictionary.
/// </summary>
public readonly struct LoadInProgress<TKey, TResult> : IDisposable where TKey : notnull
{
    private readonly Dictionary<TKey, Task<TResult?>> inProgress;
    private readonly TKey key;
    private readonly TaskCompletionSource<TResult?> completion;

    public LoadInProgress(Dictionary<TKey, Task<TResult?>> inProgress, TKey key, TaskCompletionSource<TResult?> completion)
    {
        this.inProgress = inProgress;
        this.key = key;
        this.completion = completion;
    }

    public void Dispose()
    {
        if (completion.Task.IsCompleted)
            return;
        if (inProgress.TryGetValue(key, out var task) && task == completion.Task)
            inProgress.Remove(key);
        completion.TrySetResult(default);
    }
}
