using FWO.Ai.Mcp;
using FWO.Ai.Mcp.Help;
using FWO.Api.Client.Queries;
using FWO.Basics;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;
using System.Text.Json;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests reading the texts of the help pages from the API with the JWT of the caller.
/// </summary>
[TestFixture]
internal class McpHelpTextSourceTest
{
    private const string kAccessToken = "caller-token";
    private const string kGerman = "German";
    private const string kTitleKey = "title";
    private const string kTextKey = "H1";
    private const string kEnglishOnlyKey = "H2";
    private const string kMissingKey = "H3";

    private static readonly List<string> kKeys = [kTitleKey, kTextKey, kEnglishOnlyKey, kMissingKey];
    private static readonly List<string> kGermanAndEnglish = [kGerman, GlobalConst.kEnglish];
    private static readonly List<string> kEnglishOnly = [GlobalConst.kEnglish];
    private static readonly List<string> kNoKeys = [];
    private static readonly List<string> kCallerToken = [kAccessToken];
    private static readonly List<string> kTooManyKeys = Enumerable.Range(0, HelpTextSource.kMaxKeys + 1).Select(index => $"H{index}").ToList();

    /// <summary>
    /// Points the GraphQL query files at the repository when the tests do not run on an installed system.
    /// </summary>
    [OneTimeSetUp]
    public void UseRepositoryQueries()
    {
        AiTestTokens.UseRepositoryQueries();
    }

    /// <summary>
    /// Verifies that a customized text wins over the text of the language, which wins over the English text, and that a
    /// key without text is left out.
    /// </summary>
    [Test]
    public async Task GetTextsAsync_PrefersCustomizedThenLanguageThenEnglishText()
    {
        HelpTextApiConnection connection = CreateConnection();
        HelpTextSource source = CreateSource(connection, $"Bearer {kAccessToken}");

        Dictionary<string, string> texts = await source.GetTextsAsync(kKeys, kGerman, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(texts[kTitleKey], Is.EqualTo("Angepasster Titel"));
            Assert.That(texts[kTextKey], Is.EqualTo("Deutscher Text"));
            Assert.That(texts[kEnglishOnlyKey], Is.EqualTo("English only"));
            Assert.That(texts.ContainsKey(kMissingKey), Is.False);
        });
    }

    /// <summary>
    /// Verifies that the texts are read with the JWT of the caller, for the language and English, and that the
    /// connection is disposed.
    /// </summary>
    [Test]
    public async Task GetTextsAsync_ReadsWithTheJwtOfTheCaller()
    {
        HelpTextApiConnection connection = CreateConnection();
        HelpTextSource source = CreateSource(connection, $"bearer {kAccessToken}");

        await source.GetTextsAsync(kKeys, kGerman, CancellationToken.None);

        List<string> expectedQueries = [AiQueries.getHelpTexts, AiQueries.getHelpCustomTexts];
        Assert.Multiple(() =>
        {
            Assert.That(connection.AuthHeaders, Is.EqualTo(kCallerToken));
            Assert.That(connection.Queries, Is.EqualTo(expectedQueries));
            Assert.That(GetStrings(connection.Variables[0], "languages"), Is.EqualTo(kGermanAndEnglish));
            Assert.That(GetStrings(connection.Variables[0], "keys"), Is.EqualTo(kKeys));
            Assert.That(connection.Variables[1].GetProperty("language").GetString(), Is.EqualTo(kGerman));
            Assert.That(connection.Disposed, Is.True);
        });
    }

    /// <summary>
    /// Verifies that English texts are read in English only, a customized English text winning over the English text.
    /// </summary>
    [Test]
    public async Task GetTextsAsync_InEnglish_ReadsEnglishOnly()
    {
        HelpTextApiConnection connection = CreateConnection();
        HelpTextSource source = CreateSource(connection, $"Bearer {kAccessToken}");

        Dictionary<string, string> texts = await source.GetTextsAsync(kKeys, GlobalConst.kEnglish, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(GetStrings(connection.Variables[0], "languages"), Is.EqualTo(kEnglishOnly));
            Assert.That(texts[kTextKey], Is.EqualTo("Customized English text"));
            Assert.That(texts[kTitleKey], Is.EqualTo("English title"));
        });
    }

    /// <summary>
    /// Verifies that no keys need no API call, and that too many keys are refused.
    /// </summary>
    [Test]
    public async Task GetTextsAsync_WithoutKeysOrTooManyKeys()
    {
        HelpTextApiConnection connection = CreateConnection();
        HelpTextSource source = CreateSource(connection, $"Bearer {kAccessToken}");

        Dictionary<string, string> texts = await source.GetTextsAsync(kNoKeys, kGerman, CancellationToken.None);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(texts, Is.Empty);
            Assert.That(connection.Queries, Is.Empty);
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => source.GetTextsAsync(kTooManyKeys, kGerman, CancellationToken.None));
        });
    }

    /// <summary>
    /// Verifies that a cancelled call stops waiting for the API and disposes the connection.
    /// </summary>
    [Test]
    public async Task GetTextsAsync_Cancelled_StopsWaitingAndDisposesTheConnection()
    {
        HelpTextApiConnection connection = CreateConnection();
        TaskCompletionSource neverAnswered = new();
        connection.Delay = neverAnswered.Task;
        HelpTextSource source = CreateSource(connection, $"Bearer {kAccessToken}");
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        await Assert.CatchAsync<OperationCanceledException>(() => source.GetTextsAsync(kKeys, kGerman, cancellation.Token));
        Assert.That(connection.Disposed, Is.True);
    }

    /// <summary>
    /// Verifies that the texts cannot be read outside of a request carrying the bearer token of a user.
    /// </summary>
    [TestCase(null)]
    [TestCase("")]
    [TestCase("Basic dXNlcjpwd2Q=")]
    [TestCase("Bearer")]
    [TestCase("Bearer ")]
    public void GetCallerAccessToken_WithoutBearerToken_Throws(string? authorization)
    {
        HttpContextAccessor httpContextAccessor = new() { HttpContext = CreateHttpContext(authorization) };
        CallerApiConnectionFactory connections = new(httpContextAccessor, _ => throw new AssertionException("must not connect"));

        Assert.Throws<InvalidOperationException>(() => connections.Connect());
    }

    /// <summary>
    /// Verifies that the texts cannot be read without a current request.
    /// </summary>
    [Test]
    public void GetCallerAccessToken_WithoutRequest_Throws()
    {
        CallerApiConnectionFactory connections = new(new HttpContextAccessor(), _ => throw new AssertionException("must not connect"));

        Assert.Throws<InvalidOperationException>(() => connections.GetCallerAccessToken());
    }

    /// <summary>
    /// Creates a connection holding German, English and customized texts.
    /// </summary>
    private static HelpTextApiConnection CreateConnection()
    {
        return new HelpTextApiConnection()
            .WithText(kTitleKey, kGerman, "Deutscher Titel")
            .WithText(kTitleKey, GlobalConst.kEnglish, "English title")
            .WithCustomText(kTitleKey, kGerman, "Angepasster Titel")
            .WithCustomText(kTextKey, GlobalConst.kEnglish, "Customized English text")
            .WithText(kTextKey, kGerman, "Deutscher Text")
            .WithText(kTextKey, GlobalConst.kEnglish, "English text")
            .WithText(kEnglishOnlyKey, GlobalConst.kEnglish, "English only");
    }

    /// <summary>
    /// Creates a text source reading from the given connection in a request with the given authorization header.
    /// </summary>
    private static HelpTextSource CreateSource(HelpTextApiConnection connection, string authorization)
    {
        HttpContextAccessor httpContextAccessor = new() { HttpContext = CreateHttpContext(authorization) };
        HelpTextApiConnector connector = new(connection);
        return new HelpTextSource(new CallerApiConnectionFactory(httpContextAccessor, connector.Connect));
    }

    /// <summary>
    /// Creates a request with the given authorization header; none if null.
    /// </summary>
    private static DefaultHttpContext CreateHttpContext(string? authorization)
    {
        DefaultHttpContext httpContext = new();
        if (authorization != null)
        {
            httpContext.Request.Headers.Authorization = authorization;
        }
        return httpContext;
    }

    /// <summary>
    /// Returns the strings of an array variable.
    /// </summary>
    private static List<string> GetStrings(JsonElement variables, string name)
    {
        return variables.GetProperty(name).EnumerateArray().Select(element => element.GetString() ?? "").ToList();
    }
}
