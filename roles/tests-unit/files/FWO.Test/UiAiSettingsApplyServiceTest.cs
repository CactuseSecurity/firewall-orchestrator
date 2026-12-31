using FWO.Ai.Client;
using FWO.Data.Ai;
using FWO.Ui.Services;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Tests the service having the AI harness read the AI settings after saving: the request with the token of the UI
/// session, the message of each state of the harness, the warning for a harness that does not answer, and the text of a
/// message with the reason of the harness, which is shown as text.
/// </summary>
[TestFixture]
[Parallelizable]
internal class UiAiSettingsApplyServiceTest
{
    private const string kAccessToken = "header.payload.signature";
    private const string kReason = "The credential 5 of the AI provider was not found.";
    private const string kMarkupReason = "<img src=\"x\" onerror='alert(1)'> & \"quoted\"";

    private static readonly List<TestCaseData> kResultMessages =
    [
        new TestCaseData(AiSettingsApplyResult.Applied, AiSettingsApplyService.kAppliedTextKey, false).SetName("Applied"),
        new TestCaseData(AiSettingsApplyResult.NotConfigured, AiSettingsApplyService.kNotConfiguredTextKey, false).SetName("NotConfigured"),
        new TestCaseData(AiSettingsApplyResult.Invalid(kReason), AiSettingsApplyService.kInvalidTextKey, true).SetName("Invalid"),
        new TestCaseData(AiSettingsApplyResult.ReadFailed, AiSettingsApplyService.kReadFailedTextKey, true).SetName("ReadFailed"),
        new TestCaseData(new AiSettingsApplyResult { Status = (AiSettingsApplyStatus)99 }, AiSettingsApplyService.kNotConfirmedTextKey, true)
            .SetName("UnknownStatus")
    ];

    [TestCaseSource(nameof(kResultMessages))]
    public async Task ApplyAsync_ReturnsMessageOfTheResult(AiSettingsApplyResult result, string textKey, bool isWarning)
    {
        IAiSettingsRefreshClient refreshClient = CreateRefreshClient(result);
        AiSettingsApplyService service = new(refreshClient, CreateTokenSource());

        AiSettingsApplyMessage message = await service.ApplyAsync();

        Assert.That(message.TextKey, Is.EqualTo(textKey));
        Assert.That(message.IsWarning, Is.EqualTo(isWarning));
        Assert.That(message.Detail, Is.EqualTo(result.Detail));
    }

    [Test]
    public async Task ApplyAsync_SendsTheTokenOfTheSession()
    {
        Func<CancellationToken, Task<string?>>? usedTokenProvider = null;
        IAiSettingsRefreshClient refreshClient = Substitute.For<IAiSettingsRefreshClient>();
        refreshClient.RefreshSettingsAsync(Arg.Do<Func<CancellationToken, Task<string?>>>(provider => usedTokenProvider = provider), Arg.Any<CancellationToken>())
            .Returns(AiSettingsApplyResult.Applied);
        AiSettingsApplyService service = new(refreshClient, CreateTokenSource());

        await service.ApplyAsync();

        Assert.That(usedTokenProvider, Is.Not.Null);
        Assert.That(await usedTokenProvider!(CancellationToken.None), Is.EqualTo(kAccessToken));
    }

    [Test]
    public async Task ApplyAsync_WhenHarnessDoesNotAnswer_ReturnsNotConfirmedWarning()
    {
        IAiSettingsRefreshClient refreshClient = Substitute.For<IAiSettingsRefreshClient>();
        refreshClient.RefreshSettingsAsync(Arg.Any<Func<CancellationToken, Task<string?>>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new AgentClientException(AgentClientFailure.Unavailable, "The AI harness could not be reached."));
        AiSettingsApplyService service = new(refreshClient, CreateTokenSource());

        AiSettingsApplyMessage message = await service.ApplyAsync();

        Assert.That(message.TextKey, Is.EqualTo(AiSettingsApplyService.kNotConfirmedTextKey));
        Assert.That(message.IsWarning, Is.True);
        Assert.That(message.Detail, Is.Null);
    }

    [Test]
    public async Task ApplyAsync_WhenCancelled_PassesCancellationOn()
    {
        IAiSettingsRefreshClient refreshClient = Substitute.For<IAiSettingsRefreshClient>();
        refreshClient.RefreshSettingsAsync(Arg.Any<Func<CancellationToken, Task<string?>>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException());
        AiSettingsApplyService service = new(refreshClient, CreateTokenSource());

        await Assert.CatchAsync<OperationCanceledException>(() => service.ApplyAsync());
    }

    [Test]
    public void GetText_WithDetail_AppendsItUnchangedToTheLocalizedText()
    {
        SimulatedUserConfig userConfig = new();
        AiSettingsApplyMessage message = new(AiSettingsApplyService.kInvalidTextKey, kMarkupReason, true);

        string text = message.GetText(userConfig);

        Assert.That(text, Is.EqualTo($"{userConfig.GetText(AiSettingsApplyService.kInvalidTextKey)} {kMarkupReason}"));
    }

    [Test]
    public void GetText_WithoutDetail_IsTheLocalizedText()
    {
        SimulatedUserConfig userConfig = new();
        AiSettingsApplyMessage message = new(AiSettingsApplyService.kAppliedTextKey, null, false);

        Assert.That(message.GetText(userConfig), Is.EqualTo(userConfig.GetText(AiSettingsApplyService.kAppliedTextKey)));
    }

    [Test]
    public void Ctor_WithoutClientOrTokenSource_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => _ = new AiSettingsApplyService(null!, CreateTokenSource()));
        Assert.Throws<ArgumentNullException>(() => _ = new AiSettingsApplyService(Substitute.For<IAiSettingsRefreshClient>(), null!));
    }

    /// <summary>
    /// Creates a refresh client returning the given result.
    /// </summary>
    private static IAiSettingsRefreshClient CreateRefreshClient(AiSettingsApplyResult result)
    {
        IAiSettingsRefreshClient refreshClient = Substitute.For<IAiSettingsRefreshClient>();
        refreshClient.RefreshSettingsAsync(Arg.Any<Func<CancellationToken, Task<string?>>>(), Arg.Any<CancellationToken>()).Returns(result);
        return refreshClient;
    }

    /// <summary>
    /// Creates a token source returning the token of the test user.
    /// </summary>
    private static IAccessTokenSource CreateTokenSource()
    {
        IAccessTokenSource accessTokenSource = Substitute.For<IAccessTokenSource>();
        accessTokenSource.GetAccessToken().Returns(kAccessToken);
        return accessTokenSource;
    }
}
