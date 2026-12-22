using FWO.Services.RulePositioning;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
public class RulePositioningOperationScopeTest
{
    private static readonly TimeSpan kLongLimit = TimeSpan.FromMinutes(10);

    [Test]
    public async Task ShareAsync_WithoutScopeRunsWorkEveryTimeWithCallerToken()
    {
        int runs = 0;
        using CancellationTokenSource caller = new();
        CancellationToken receivedToken = default;

        for (int call = 0; call < 2; call++)
        {
            await RulePositioningOperationScope.ShareAsync("key", token =>
            {
                runs++;
                receivedToken = token;
                return Task.FromResult(runs);
            }, caller.Token);
        }

        Assert.Multiple(() =>
        {
            Assert.That(runs, Is.EqualTo(2));
            Assert.That(receivedToken, Is.EqualTo(caller.Token));
            Assert.That(RulePositioningOperationScope.IsActive, Is.False);
        });
    }

    [Test]
    public async Task ShareAsync_InScopeRunsWorkOncePerKeyWithoutCancellation()
    {
        int runs = 0;
        CancellationToken receivedToken = new(true);
        using IDisposable scope = RulePositioningOperationScope.Begin();

        int first = await RulePositioningOperationScope.ShareAsync(("graph", 1, 2), token =>
        {
            runs++;
            receivedToken = token;
            return Task.FromResult(7);
        }, CancellationToken.None);
        int second = await RulePositioningOperationScope.ShareAsync(("graph", 1, 2), _ =>
        {
            runs++;
            return Task.FromResult(8);
        }, CancellationToken.None);
        int other = await RulePositioningOperationScope.ShareAsync(("graph", 1, 3), _ => Task.FromResult(9), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(7));
            Assert.That(second, Is.EqualTo(7));
            Assert.That(other, Is.EqualTo(9));
            Assert.That(runs, Is.EqualTo(1));
            Assert.That(receivedToken.CanBeCanceled, Is.False);
        });
    }

    [Test]
    public async Task ShareAsync_CallerTimeoutKeepsRunningWorkForLaterCaller()
    {
        int runs = 0;
        TaskCompletionSource<int> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable scope = RulePositioningOperationScope.Begin();
        using CancellationTokenSource firstCaller = new();

        Task<int> first = RulePositioningOperationScope.ShareAsync("slow read", _ =>
        {
            runs++;
            return release.Task;
        }, firstCaller.Token);
        await firstCaller.CancelAsync();
        await Assert.CatchAsync<OperationCanceledException>(async () => await first);

        Task<int> second = RulePositioningOperationScope.ShareAsync("slow read", _ =>
        {
            runs++;
            return Task.FromResult(0);
        }, CancellationToken.None);
        release.SetResult(42);
        int secondResult = await second;

        Assert.Multiple(() =>
        {
            Assert.That(secondResult, Is.EqualTo(42));
            Assert.That(runs, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task ShareAsync_FailedWorkIsStartedAgain()
    {
        int runs = 0;
        using IDisposable scope = RulePositioningOperationScope.Begin();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await RulePositioningOperationScope.ShareAsync<int>("read", _ =>
        {
            runs++;
            throw new InvalidOperationException("query failed");
        }, CancellationToken.None));
        int result = await RulePositioningOperationScope.ShareAsync("read", _ =>
        {
            runs++;
            return Task.FromResult(5);
        }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(5));
            Assert.That(runs, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task ShareAsync_RejectsMissingArgumentsAndCancelledCaller()
    {
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();

        await Assert.MultipleAsync(async () =>
        {
            await Assert.ThrowsAsync<ArgumentNullException>(async () =>
                await RulePositioningOperationScope.ShareAsync(null!, _ => Task.FromResult(1), CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentNullException>(async () =>
                await RulePositioningOperationScope.ShareAsync<int>("key", null!, CancellationToken.None));
            await Assert.CatchAsync<OperationCanceledException>(async () =>
                await RulePositioningOperationScope.ShareAsync("key", _ => Task.FromResult(1), cancelled.Token));
        });
    }

    [Test]
    public void GetDeadline_WithoutScopeThrows()
    {
        Assert.Throws<InvalidOperationException>(() => RulePositioningOperationScope.GetDeadline(kLongLimit));
    }

    [Test]
    public void GetDeadline_IsSharedByNestedScopesAndStartsOnce()
    {
        using IDisposable outer = RulePositioningOperationScope.Begin();
        CancellationToken first = RulePositioningOperationScope.GetDeadline(kLongLimit);
        CancellationToken nested;
        using (RulePositioningOperationScope.Begin())
        {
            nested = RulePositioningOperationScope.GetDeadline(TimeSpan.Zero);
        }

        Assert.Multiple(() =>
        {
            Assert.That(nested, Is.EqualTo(first));
            Assert.That(first.IsCancellationRequested, Is.False);
            Assert.That(RulePositioningOperationScope.IsActive, Is.True);
        });
    }

    [Test]
    public async Task GetDeadline_IsCancelledAfterTheLimit()
    {
        using IDisposable scope = RulePositioningOperationScope.Begin();
        CancellationToken deadline = RulePositioningOperationScope.GetDeadline(TimeSpan.FromMilliseconds(20));

        await Task.Delay(Timeout.InfiniteTimeSpan, deadline).ContinueWith(_ => { }, TaskScheduler.Default);

        Assert.That(deadline.IsCancellationRequested, Is.True);
    }

    [Test]
    public async Task Begin_OuterDisposeEndsTheScopeAndItsSharing()
    {
        int runs = 0;
        IDisposable outer = RulePositioningOperationScope.Begin();
        await RulePositioningOperationScope.ShareAsync("key", _ => Task.FromResult(++runs), CancellationToken.None);
        outer.Dispose();
        outer.Dispose();

        using IDisposable next = RulePositioningOperationScope.Begin();
        await RulePositioningOperationScope.ShareAsync("key", _ => Task.FromResult(++runs), CancellationToken.None);

        Assert.That(runs, Is.EqualTo(2));
    }
}
