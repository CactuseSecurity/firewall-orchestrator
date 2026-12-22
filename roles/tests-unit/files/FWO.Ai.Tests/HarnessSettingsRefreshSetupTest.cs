using FWO.Ai.Harness.Agent;
using FWO.Ai.Harness.Hosting;
using FWO.Ai.Harness.Settings;
using FWO.Data.Ai;
using FWO.Data.Middleware;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests the background service reading the AI settings periodically, and the service setup wiring it to the agent
/// factory holder.
/// </summary>
[TestFixture]
internal class HarnessSettingsRefreshSetupTest
{
    private const int kExpectedLoads = 3;
    private static readonly TimeSpan kShortInterval = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan kLongInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan kWaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan kPollInterval = TimeSpan.FromMilliseconds(10);

    /// <summary>
    /// Verifies that the service reads the settings at start and again after each interval, also after a failed
    /// reading, and stops when asked to.
    /// </summary>
    [Test]
    public async Task RefreshService_ReadsSettingsUntilStopped()
    {
        FakeAiSettingsSource source = new() { Failure = new HttpRequestException("API not reachable") };
        using AgentFactoryHolder holder = new();
        AiSettingsRefresher refresher = new(source, holder, _ => throw new InvalidOperationException("no factory expected"));
        using AiSettingsRefreshService service = new(refresher, new AiSettingsRefreshTrigger(), kShortInterval);

        await service.StartAsync(CancellationToken.None);
        bool readRepeatedly = await WaitUntil(() => source.Loads >= kExpectedLoads);
        await service.StopAsync(CancellationToken.None);
        int loadsAfterStop = source.Loads;
        await Task.Delay(kShortInterval * 5);

        Assert.That(readRepeatedly, Is.True);
        Assert.That(source.Loads, Is.EqualTo(loadsAfterStop));
        Assert.That(service.ExecuteTask?.IsCompletedSuccessfully, Is.True);
    }

    /// <summary>
    /// Verifies that a requested reading starts at once instead of after the interval, and that the request gets the
    /// result of that reading.
    /// </summary>
    [Test]
    public async Task RefreshService_WithRequest_ReadsAtOnceAndAnswersWithResult()
    {
        FakeAiSettingsSource source = new() { Settings = new AiRuntimeSettings(new AiSettings()) };
        using AgentFactoryHolder holder = new();
        AiSettingsRefresher refresher = new(source, holder, _ => throw new InvalidOperationException("no factory expected"));
        AiSettingsRefreshTrigger trigger = new();
        using AiSettingsRefreshService service = new(refresher, trigger, kLongInterval);

        await service.StartAsync(CancellationToken.None);
        bool readAtStart = await WaitUntil(() => source.Loads == 1);
        AiSettingsApplyResult result = await trigger.RequestRefreshAsync().WaitAsync(kWaitTimeout);
        int loadsAfterRequest = source.Loads;
        await service.StopAsync(CancellationToken.None);

        Assert.That(readAtStart, Is.True);
        Assert.That(result.Status, Is.EqualTo(AiSettingsApplyStatus.NotConfigured));
        Assert.That(loadsAfterRequest, Is.EqualTo(2));
    }

    /// <summary>
    /// Verifies that a request still open when the service stops is cancelled rather than left waiting.
    /// </summary>
    [Test]
    public async Task RefreshService_WhenStopped_CancelsOpenRequests()
    {
        BlockingAiSettingsSource source = new();
        using AgentFactoryHolder holder = new();
        AiSettingsRefresher refresher = new(source, holder, _ => throw new InvalidOperationException("no factory expected"));
        AiSettingsRefreshTrigger trigger = new();
        using AiSettingsRefreshService service = new(refresher, trigger, kLongInterval);

        await service.StartAsync(CancellationToken.None);
        await source.Started.WaitAsync(kWaitTimeout);
        Task<AiSettingsApplyResult> request = trigger.RequestRefreshAsync();
        await service.StopAsync(CancellationToken.None);

        await Assert.CatchAsync<OperationCanceledException>(async () => await request.WaitAsync(kWaitTimeout));
        Assert.That(service.ExecuteTask?.IsCompletedSuccessfully, Is.True);
    }

    /// <summary>
    /// Verifies that the service needs a refresher, a trigger and a positive interval.
    /// </summary>
    [Test]
    public void RefreshService_WithoutRefresherTriggerOrInterval_Throws()
    {
        using AgentFactoryHolder holder = new();
        AiSettingsRefresher refresher = new(new FakeAiSettingsSource(), holder, _ => throw new InvalidOperationException());
        AiSettingsRefreshTrigger trigger = new();

        Assert.Throws<ArgumentNullException>(() => _ = new AiSettingsRefreshService(null!, trigger, kShortInterval));
        Assert.Throws<ArgumentNullException>(() => _ = new AiSettingsRefreshService(refresher, null!, kShortInterval));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new AiSettingsRefreshService(refresher, trigger, TimeSpan.Zero));
    }

    /// <summary>
    /// Verifies that the setup registers the services reading the settings into the holder of the agent server, and
    /// that they apply the settings read with the technical user.
    /// </summary>
    [Test]
    public async Task AddFwoAiSettingsRefresh_WiresSettingsIntoHolder()
    {
        using AgentFactoryHolder holder = new();
        ServiceCollection services = new();
        services.AddSingleton(holder);
        services.AddFwoAiSettingsRefresh(new HarnessSettings());
        services.AddSingleton<IAiSettingsSource>(new FakeAiSettingsSource { Settings = new AiRuntimeSettings(CreateOllamaSettings()) });
        await using ServiceProvider serviceProvider = services.BuildServiceProvider();

        AiSettingsRefresher refresher = serviceProvider.GetRequiredService<AiSettingsRefresher>();
        await refresher.RefreshAsync(CancellationToken.None);

        Assert.That(services.Any(service => service.ServiceType == typeof(ITechnicalUserLogin)), Is.True);
        Assert.That(services.Any(service => service.ServiceType == typeof(IAiConfigReader)), Is.True);
        Assert.That(serviceProvider.GetServices<IHostedService>().OfType<AiSettingsRefreshService>().Count(), Is.EqualTo(1));
        Assert.That(holder.HasFactory, Is.True);
    }

    /// <summary>
    /// Verifies that the agent server and the settings refresh share one trigger, so that the endpoint of the agent
    /// server wakes up the reading service, whichever of both setups registers it first.
    /// </summary>
    [Test]
    public void AddFwoAiSettingsRefresh_SharesTriggerWithAgentServer()
    {
        using AgentFactoryHolder holder = new();
        ServiceCollection services = new();
        services.AddFwoAiSettingsRefresh(new HarnessSettings());
        HarnessServerSetup.AddFwoAgentServer(services, new HarnessSettings(), holder);

        int triggerRegistrations = services.Count(service => service.ServiceType == typeof(AiSettingsRefreshTrigger));

        Assert.That(triggerRegistrations, Is.EqualTo(1));
    }

    /// <summary>
    /// Verifies that the setup reads the settings with the technical user: the reader it registers gets its token from
    /// the registered login.
    /// </summary>
    [Test]
    public async Task AddFwoAiSettingsRefresh_ReaderUsesTechnicalUserLogin()
    {
        ServiceCollection services = new();
        services.AddFwoAiSettingsRefresh(new HarnessSettings());
        services.AddSingleton<ITechnicalUserLogin>(new RefusingTechnicalUserLogin());
        using ServiceProvider serviceProvider = services.BuildServiceProvider();

        IAiConfigReader reader = serviceProvider.GetRequiredService<IAiConfigReader>();
        IAiSettingsSource source = serviceProvider.GetRequiredService<IAiSettingsSource>();

        Assert.That(reader, Is.TypeOf<FwoAiConfigReader>());
        Assert.That(source, Is.TypeOf<FwoAiSettingsSource>());
        InvalidOperationException? exception = await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadSettingsAsync(CancellationToken.None));
        Assert.That(exception!.Message, Is.EqualTo(RefusingTechnicalUserLogin.kRefusal));
    }

    /// <summary>
    /// Verifies that the agent factory is created from usable settings, and that settings the chat client factory
    /// refuses are refused without naming the API key.
    /// </summary>
    [Test]
    public void CreateAgentFactory_CreatesFactoryOrRefusesSettings()
    {
        AiSettings openAiWithoutKey = CreateOllamaSettings();
        openAiWithoutKey.Provider = AiProvider.OpenAi;

        using FwoAgentFactory factory = HarnessSettingsRefreshSetup.CreateAgentFactory(new AiRuntimeSettings(CreateOllamaSettings()), null);

        Assert.That(factory, Is.Not.Null);
        Assert.Throws<ArgumentException>(() => HarnessSettingsRefreshSetup.CreateAgentFactory(new AiRuntimeSettings(openAiWithoutKey), null));
    }

    /// <summary>
    /// Waits until the condition holds, at most <see cref="kWaitTimeout"/>.
    /// </summary>
    private static async Task<bool> WaitUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + kWaitTimeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }
            await Task.Delay(kPollInterval);
        }
        return true;
    }

    /// <summary>
    /// Creates usable settings of a local Ollama, which needs no API key.
    /// </summary>
    private static AiSettings CreateOllamaSettings()
    {
        return new AiSettings
        {
            Provider = AiProvider.Ollama,
            Model = "llama3",
            Endpoint = "http://127.0.0.1:11434",
            ContextWindowTokens = HarnessTestSetup.kContextWindowTokens
        };
    }

    /// <summary>
    /// Source of the settings whose reading never ends until it is cancelled.
    /// </summary>
    private sealed class BlockingAiSettingsSource : IAiSettingsSource
    {
        private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes when the first reading has started.</summary>
        internal Task Started => started.Task;

        public async Task<AiRuntimeSettings> LoadAsync(CancellationToken cancellationToken)
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("The reading only ends by cancellation.");
        }
    }

    /// <summary>
    /// Login of a technical user that is always refused.
    /// </summary>
    private sealed class RefusingTechnicalUserLogin : ITechnicalUserLogin
    {
        internal const string kRefusal = "technical user refused";

        public Task<TokenPair> LoginAsync(CancellationToken cancellationToken)
        {
            return Task.FromException<TokenPair>(new InvalidOperationException(kRefusal));
        }

        public Task<TokenPair?> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
        {
            return Task.FromResult<TokenPair?>(null);
        }
    }
}
