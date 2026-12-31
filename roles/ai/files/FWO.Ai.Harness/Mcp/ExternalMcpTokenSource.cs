using FWO.Basics.OAuth;

namespace FWO.Ai.Harness.Mcp;

/// <summary>
/// The OAuth token provider of one external server revision, shared by the chat runs that use the revision, so that
/// discovery and the token request are not repeated on every turn. The credentials are resolved again after
/// <see cref="kLifetime"/>, after a failed resolution, or once a run reported that the token endpoint or the server
/// refused them. A replaced provider is not disposed: a run may still use it, and it holds no connection of its own, as
/// the providers share the token client of <see cref="ExternalMcpServers"/>. Thread-safe.
/// </summary>
internal sealed class ExternalMcpTokenSource
{
    /// <summary>How long resolved credentials are used before they are resolved again.</summary>
    internal static readonly TimeSpan kLifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// Time limit of one resolution. It does not depend on the run that started it, as other runs may wait for it.
    /// </summary>
    internal static readonly TimeSpan kResolveTimeout = TimeSpan.FromSeconds(8);

    private readonly Lock sync = new();
    private Resolved? kept;
    private Task<Resolved>? pending;

    /// <summary>
    /// Returns the kept provider, or resolves the credentials and creates a new one if none is kept or the kept one is
    /// older than <see cref="kLifetime"/>. Concurrent callers share one resolution; each stops waiting for it when its
    /// own token is cancelled, while the resolution goes on for the others.
    /// </summary>
    /// <param name="resolve">Resolves the credentials and creates the provider</param>
    /// <param name="clock">Clock the lifetime and the resolution timeout are measured with</param>
    /// <param name="cancellationToken">Stops waiting for the provider</param>
    internal async Task<CachedOAuthTokenProvider> GetProviderAsync(Func<CancellationToken, Task<CachedOAuthTokenProvider>> resolve,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        Task<Resolved> resolution;
        lock (sync)
        {
            if (kept != null && clock.GetUtcNow() < kept.ExpiresAt)
            {
                return kept.Provider;
            }
            pending ??= Task.Run(() => ResolveAsync(resolve, clock), CancellationToken.None);
            resolution = pending;
        }
        Resolved resolved = await resolution.WaitAsync(cancellationToken);
        return resolved.Provider;
    }

    /// <summary>
    /// Drops the given provider if it is still the kept one, so that the next run resolves the credentials again. A
    /// provider resolved meanwhile by another run is kept.
    /// </summary>
    /// <param name="provider">The provider whose token request failed or whose token the server refused</param>
    internal void MarkStale(CachedOAuthTokenProvider provider)
    {
        lock (sync)
        {
            if (kept != null && ReferenceEquals(kept.Provider, provider))
            {
                kept = null;
            }
        }
    }

    /// <summary>Resolves the credentials within the time limit and keeps the provider made from them.</summary>
    private async Task<Resolved> ResolveAsync(Func<CancellationToken, Task<CachedOAuthTokenProvider>> resolve, TimeProvider clock)
    {
        try
        {
            using CancellationTokenSource timeout = new(kResolveTimeout, clock);
            CachedOAuthTokenProvider provider = await resolve(timeout.Token);
            Resolved resolved = new(provider, clock.GetUtcNow() + kLifetime);
            lock (sync)
            {
                kept = resolved;
            }
            return resolved;
        }
        finally
        {
            lock (sync)
            {
                pending = null;
            }
        }
    }

    private sealed record Resolved(CachedOAuthTokenProvider Provider, DateTimeOffset ExpiresAt);
}
