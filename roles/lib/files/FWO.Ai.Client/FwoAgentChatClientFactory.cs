using AGUI.Client;
using FWO.Ai.Client.AgUi;
using FWO.Data.Ai;
using Microsoft.Extensions.AI;

namespace FWO.Ai.Client;

/// <summary>
/// Creates the chat clients of the FWO agent on the AG-UI endpoint of the FWO AI harness, published by the middleware's
/// Apache at <c>&lt;middleware server uri&gt;agui</c>, and sends the stop requests of the harness
/// (<c>&lt;middleware server uri&gt;agui/stop</c>) and its settings refreshes (<c>&lt;middleware server uri&gt;agui/settings/refresh</c>).
/// Each chat client is the AG-UI chat client of the AG-UI .NET SDK (<see cref="AGUIChatClient"/>) on a transport sending
/// the runs with the user's JWT. The harness is stateless: a caller sends the whole conversation with every run, see
/// <see cref="AgentConversation"/>.
/// </summary>
public sealed class FwoAgentChatClientFactory : IFwoAgentChatClientFactory, IAiSettingsRefreshClient, IDisposable
{
    /// <summary>
    /// Path of the AG-UI endpoint relative to the middleware server uri. Keep in step with HarnessServerSetup.kAgUiPath
    /// of the harness and ai_harness_agui_path of the installer.
    /// </summary>
    public const string kAgUiPath = "agui";

    /// <summary>
    /// Path of the stop request relative to the middleware server uri, below the AG-UI path, so that the Apache passes it
    /// on to the harness as well. Keep in step with HarnessServerSetup.kStopPath of the harness.
    /// </summary>
    public const string kStopPath = kAgUiPath + "/stop";

    /// <summary>
    /// Path of the settings refresh relative to the middleware server uri, below the AG-UI path, so that the Apache passes
    /// it on to the harness as well. Keep in step with HarnessServerSetup.kSettingsRefreshPath of the harness.
    /// </summary>
    public const string kSettingsRefreshPath = kAgUiPath + "/settings/refresh";

    /// <summary>
    /// Longest time to wait for the answer to a settings refresh: longer than the harness waits for the reading of the
    /// settings (HarnessSettings.kDefaultSettingsRefreshWaitTime, 30 seconds).
    /// </summary>
    public static readonly TimeSpan kSettingsRefreshTimeout = TimeSpan.FromSeconds(40);

    /// <summary>Maximum size of the answer to a settings refresh (64 KiB): a status and the reason of unusable settings.</summary>
    internal const long kMaxSettingsRefreshResponseBytes = 64L * 1024;

    /// <summary>
    /// Longest time a caller waits for a run it stopped to end before it drops the connection: longer than the longest
    /// time the harness lets a tool call finish after a stop (HarnessSettings.kMaxToolStopGraceSeconds, 20 seconds).
    /// </summary>
    public static readonly TimeSpan kStopWaitTime = TimeSpan.FromSeconds(30);

    /// <summary>Longest time to wait for the answer to a stop request.</summary>
    internal static readonly TimeSpan kStopRequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Default idle timeout of a run: the longest time the harness may send nothing, while the client waits for the
    /// response or reads it. The harness sends a keep-alive event after 15 seconds without an update (KeepAliveAgent.kDefaultInterval
    /// of the harness), so the idle timeout is four keep-alive intervals and only ends a run whose harness or connection
    /// is gone. How long the model may take is bounded by the harness (request timeout of the AI settings).
    /// </summary>
    public static readonly TimeSpan kDefaultIdleTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Default of the maximum size of the response of a run (64 MiB): the answer, the tool calls and the snapshot of the
    /// conversation.
    /// </summary>
    internal const long kMaxResponseBytes = 64L * 1024 * 1024;

    /// <summary>Longest idle timeout the cancellation of a run supports.</summary>
    internal static readonly TimeSpan kMaxIdleTimeout = TimeSpan.FromMilliseconds(int.MaxValue);

    /// <summary>
    /// Lifetime of a pooled connection of an own HTTP client, so that a changed address of the middleware host is
    /// picked up.
    /// </summary>
    internal static readonly TimeSpan kPooledConnectionLifetime = TimeSpan.FromMinutes(2);

    private readonly HttpClient httpClient;
    private readonly bool ownsHttpClient;
    private readonly TimeSpan idleTimeout;
    private bool disposed;

    /// <summary>
    /// Creates a factory with an HTTP client of its own, which it disposes.
    /// </summary>
    /// <param name="middlewareServerUri">Uri of the middleware server, e.g. https://host:8888/</param>
    /// <param name="idleTimeout">Longest time the harness may send nothing during a run; <see cref="kDefaultIdleTimeout"/> if null</param>
    /// <exception cref="ArgumentException">The uri is relative or uses another scheme than http or https.</exception>
    public FwoAgentChatClientFactory(Uri middlewareServerUri, TimeSpan? idleTimeout = null)
    {
        Endpoint = AgUiEndpoint.Create(middlewareServerUri);
        StopEndpoint = AgUiEndpoint.CreateStop(middlewareServerUri);
        SettingsRefreshEndpoint = AgUiEndpoint.CreateSettingsRefresh(middlewareServerUri);
        this.idleTimeout = ValidateIdleTimeout(idleTimeout);
        httpClient = CreateHttpClient();
        ownsHttpClient = true;
    }

    /// <summary>
    /// Creates a factory using the given HTTP client, which it does not dispose.
    /// </summary>
    /// <param name="httpClient">HTTP client to send the runs with</param>
    /// <param name="middlewareServerUri">Uri of the middleware server, e.g. https://host:8888/</param>
    /// <param name="idleTimeout">Longest time the harness may send nothing during a run; <see cref="kDefaultIdleTimeout"/> if null</param>
    /// <exception cref="ArgumentException">The uri is relative or uses another scheme than http or https.</exception>
    public FwoAgentChatClientFactory(HttpClient httpClient, Uri middlewareServerUri, TimeSpan? idleTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        Endpoint = AgUiEndpoint.Create(middlewareServerUri);
        StopEndpoint = AgUiEndpoint.CreateStop(middlewareServerUri);
        SettingsRefreshEndpoint = AgUiEndpoint.CreateSettingsRefresh(middlewareServerUri);
        this.idleTimeout = ValidateIdleTimeout(idleTimeout);
        this.httpClient = httpClient;
        ownsHttpClient = false;
    }

    /// <summary>The AG-UI endpoint the runs are posted to.</summary>
    internal Uri Endpoint { get; }

    /// <summary>The endpoint the stop requests are posted to.</summary>
    internal Uri StopEndpoint { get; }

    /// <summary>The endpoint the settings refreshes are posted to.</summary>
    internal Uri SettingsRefreshEndpoint { get; }

    /// <summary>Longest time to wait for the answer to a settings refresh, see <see cref="kSettingsRefreshTimeout"/>.</summary>
    internal TimeSpan SettingsRefreshTimeout { get; init; } = kSettingsRefreshTimeout;

    /// <summary>The HTTP client the runs are sent with.</summary>
    internal HttpClient HttpClient => httpClient;

    /// <summary>Longest time the harness may send nothing during a run.</summary>
    internal TimeSpan IdleTimeout => idleTimeout;

    /// <summary>Maximum size of the response of a run, see <see cref="kMaxResponseBytes"/>.</summary>
    internal long MaxResponseBytes { get; init; } = kMaxResponseBytes;

    /// <inheritdoc/>
    /// <exception cref="ObjectDisposedException">The factory has been disposed.</exception>
    public IChatClient CreateChatClient(Func<CancellationToken, Task<string?>> accessTokenProvider)
    {
        ArgumentNullException.ThrowIfNull(accessTokenProvider);
        ObjectDisposedException.ThrowIf(disposed, this);
        FwoAgUiTransport transport = new(httpClient, Endpoint, accessTokenProvider, MaxResponseBytes, idleTimeout);
        AGUIChatClient aguiChatClient = new(new AGUIChatClientOptions { Transport = transport });
        return new FwoAgentChatClient(aguiChatClient);
    }

    /// <inheritdoc/>
    /// <exception cref="ArgumentException">The run id is blank.</exception>
    /// <exception cref="ObjectDisposedException">The factory has been disposed.</exception>
    public Task<bool> StopRunAsync(string runId, Func<CancellationToken, Task<string?>> accessTokenProvider, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentNullException.ThrowIfNull(accessTokenProvider);
        ObjectDisposedException.ThrowIf(disposed, this);
        return AgUiStopRequest.SendAsync(httpClient, StopEndpoint, runId, accessTokenProvider, kStopRequestTimeout, cancellationToken);
    }

    /// <inheritdoc/>
    /// <exception cref="ObjectDisposedException">The factory has been disposed.</exception>
    public Task<AiSettingsApplyResult> RefreshSettingsAsync(Func<CancellationToken, Task<string?>> accessTokenProvider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accessTokenProvider);
        ObjectDisposedException.ThrowIf(disposed, this);
        return AgUiSettingsRefreshRequest.SendAsync(httpClient, SettingsRefreshEndpoint, accessTokenProvider, SettingsRefreshTimeout,
            kMaxSettingsRefreshResponseBytes, cancellationToken);
    }

    /// <summary>
    /// Disposes the HTTP client if the factory created it.
    /// </summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        if (ownsHttpClient)
        {
            httpClient.Dispose();
        }
    }

    /// <summary>
    /// Creates an HTTP client of its own: certificates are validated against the trust store of the host (where the
    /// FWO internal CA is installed), redirects are not followed so that the token is only sent to the endpoint, and
    /// the idle timeout bounds a run instead of the timeout of the client.
    /// </summary>
    private static HttpClient CreateHttpClient()
    {
        SocketsHttpHandler handler = new() { PooledConnectionLifetime = kPooledConnectionLifetime, AllowAutoRedirect = false };
        return new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>
    /// Returns the idle timeout, the default if none is given.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The timeout is not positive or too long.</exception>
    private static TimeSpan ValidateIdleTimeout(TimeSpan? idleTimeout)
    {
        TimeSpan timeout = idleTimeout ?? kDefaultIdleTimeout;
        if (timeout <= TimeSpan.Zero || timeout > kMaxIdleTimeout)
        {
            throw new ArgumentOutOfRangeException(nameof(idleTimeout), "The idle timeout must be positive and at most 24 days.");
        }
        return timeout;
    }
}
