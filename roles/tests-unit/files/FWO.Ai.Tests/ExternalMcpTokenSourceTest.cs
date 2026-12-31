using FWO.Ai.Harness.Mcp;
using FWO.Basics.OAuth;
using NUnit.Framework;

namespace FWO.Ai.Tests;

[TestFixture]
internal class ExternalMcpTokenSourceTest
{
    private static readonly DateTimeOffset kStart = new(2026, 12, 17, 8, 0, 0, TimeSpan.Zero);
    private static readonly OAuthClientCredentials kCredentials = new(new Uri("https://auth.example.test/token"), "client", "secret");
    private OAuthTokenClient tokenClient = null!;
    private int resolutions;

    [SetUp]
    public void SetUp()
    {
        tokenClient = new OAuthTokenClient();
        resolutions = 0;
    }

    [TearDown]
    public void TearDown()
    {
        tokenClient.Dispose();
    }

    /// <summary>Verifies that the provider is kept until its lifetime ends, and resolved again then.</summary>
    [Test]
    public async Task GetProvider_KeepsTheProviderForItsLifetime()
    {
        ManualTimeProvider clock = new(kStart);
        ExternalMcpTokenSource source = new();

        CachedOAuthTokenProvider first = await source.GetProviderAsync(Resolve, clock, CancellationToken.None);
        clock.Now = kStart + ExternalMcpTokenSource.kLifetime - TimeSpan.FromSeconds(1);
        CachedOAuthTokenProvider beforeExpiry = await source.GetProviderAsync(Resolve, clock, CancellationToken.None);
        clock.Now = kStart + ExternalMcpTokenSource.kLifetime;
        CachedOAuthTokenProvider afterExpiry = await source.GetProviderAsync(Resolve, clock, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(beforeExpiry, Is.SameAs(first));
            Assert.That(afterExpiry, Is.Not.SameAs(first));
            Assert.That(resolutions, Is.EqualTo(2));
        });
    }

    /// <summary>
    /// Verifies that a provider marked stale is resolved again, and that marking an older provider stale keeps the one
    /// resolved meanwhile.
    /// </summary>
    [Test]
    public async Task MarkStale_ResolvesAgainButKeepsAProviderResolvedMeanwhile()
    {
        ManualTimeProvider clock = new(kStart);
        ExternalMcpTokenSource source = new();

        CachedOAuthTokenProvider first = await source.GetProviderAsync(Resolve, clock, CancellationToken.None);
        source.MarkStale(first);
        CachedOAuthTokenProvider second = await source.GetProviderAsync(Resolve, clock, CancellationToken.None);
        source.MarkStale(first);
        CachedOAuthTokenProvider third = await source.GetProviderAsync(Resolve, clock, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(third, Is.SameAs(second));
            Assert.That(resolutions, Is.EqualTo(2));
        });
    }

    /// <summary>Verifies that callers arriving during a resolution wait for it instead of starting their own.</summary>
    [Test]
    public async Task GetProvider_ConcurrentCallersShareOneResolution()
    {
        ManualTimeProvider clock = new(kStart);
        ExternalMcpTokenSource source = new();
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<CachedOAuthTokenProvider> first = source.GetProviderAsync(token => ResolveAfter(gate.Task, token), clock, CancellationToken.None);
        Task<CachedOAuthTokenProvider> second = source.GetProviderAsync(token => ResolveAfter(gate.Task, token), clock, CancellationToken.None);
        gate.SetResult();
        CachedOAuthTokenProvider[] providers = await Task.WhenAll(first, second);

        Assert.Multiple(() =>
        {
            Assert.That(providers[1], Is.SameAs(providers[0]));
            Assert.That(resolutions, Is.EqualTo(1));
        });
    }

    /// <summary>Verifies that a caller that stops waiting does not cancel the resolution another caller waits for.</summary>
    [Test]
    public async Task GetProvider_StoppedCallerDoesNotCancelTheResolutionForOthers()
    {
        ManualTimeProvider clock = new(kStart);
        ExternalMcpTokenSource source = new();
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource stop = new();

        Task<CachedOAuthTokenProvider> stopped = source.GetProviderAsync(token => ResolveAfter(gate.Task, token), clock, stop.Token);
        Task<CachedOAuthTokenProvider> waiting = source.GetProviderAsync(token => ResolveAfter(gate.Task, token), clock, CancellationToken.None);
        await stop.CancelAsync();
        gate.SetResult();

        Assert.That(async () => await stopped, Throws.InstanceOf<OperationCanceledException>());
        Assert.That(await waiting, Is.Not.Null);
        Assert.That(resolutions, Is.EqualTo(1));
    }

    /// <summary>Verifies that a failed resolution reaches the caller and is not kept, so the next call resolves again.</summary>
    [Test]
    public async Task GetProvider_FailedResolutionIsThrownAndRetriedOnTheNextCall()
    {
        ManualTimeProvider clock = new(kStart);
        ExternalMcpTokenSource source = new();
        int calls = 0;
        async Task<CachedOAuthTokenProvider> FailOnce(CancellationToken token)
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                await Task.Yield();
                throw new HttpRequestException("The discovery metadata is unavailable.");
            }
            return await Resolve(token);
        }

        Assert.That(async () => await source.GetProviderAsync(FailOnce, clock, CancellationToken.None), Throws.InstanceOf<HttpRequestException>());
        CachedOAuthTokenProvider provider = await source.GetProviderAsync(FailOnce, clock, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(provider, Is.Not.Null);
            Assert.That(calls, Is.EqualTo(2));
        });
    }

    private Task<CachedOAuthTokenProvider> Resolve(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref resolutions);
        return Task.FromResult(new CachedOAuthTokenProvider(tokenClient, kCredentials, ownsTokenClient: false));
    }

    private async Task<CachedOAuthTokenProvider> ResolveAfter(Task gate, CancellationToken cancellationToken)
    {
        await gate;
        return await Resolve(cancellationToken);
    }
}
