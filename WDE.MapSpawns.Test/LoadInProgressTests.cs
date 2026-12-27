using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using WDE.MapRenderer.Managers;

namespace WDE.MapSpawns.Test;

public class LoadInProgressTests
{
    private readonly Dictionary<int, Task<string?>> inProgress = new();

    private async Task<string?> Load(int key, Func<Task<string?>> read)
    {
        if (inProgress.TryGetValue(key, out var other))
            return await other;

        var completion = new TaskCompletionSource<string?>();
        inProgress[key] = completion.Task;
        using var guard = new LoadInProgress<int, string>(inProgress, key, completion);

        var result = await read();
        inProgress.Remove(key);
        completion.SetResult(result);
        return result;
    }

    [SetUp]
    public void SetUp() => inProgress.Clear();

    [Test]
    public async Task TheOnesWhoWaitGetNothingWhenTheLoadFails()
    {
        var file = new TaskCompletionSource<string?>();
        var first = Load(1, () => file.Task);
        var second = Load(1, () => throw new InvalidOperationException("the second one only waits"));

        file.SetException(new FormatException("broken file"));

        Assert.ThrowsAsync<FormatException>(async () => await first);
        Assert.IsNull(await second);
        Assert.IsFalse(inProgress.ContainsKey(1), "the next one can try again");
    }

    [Test]
    public async Task ALoadWhichEndsWellIsLeftAsItIs()
    {
        var file = new TaskCompletionSource<string?>();
        var first = Load(1, () => file.Task);
        var second = Load(1, () => throw new InvalidOperationException("the second one only waits"));

        file.SetResult("model");

        Assert.AreEqual("model", await first);
        Assert.AreEqual("model", await second);
        Assert.IsFalse(inProgress.ContainsKey(1));
    }

    [Test]
    public async Task ALoadWhichStartedLaterIsNotTakenAway()
    {
        var completion = new TaskCompletionSource<string?>();
        var newer = new TaskCompletionSource<string?>();
        inProgress[1] = newer.Task;
        new LoadInProgress<int, string>(inProgress, 1, completion).Dispose();

        Assert.IsNull(await completion.Task);
        Assert.AreSame(newer.Task, inProgress[1]);
    }
}
