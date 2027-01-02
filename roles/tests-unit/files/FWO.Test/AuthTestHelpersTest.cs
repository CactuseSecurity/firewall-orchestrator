using System.Net;
using FWO.Data.Middleware;
using FWO.Test.DataGenerators;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests for the messages of the shared authentication test helpers.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class AuthTestHelpersTest
    {
        private const string kAccessToken = "sample-access-value";
        private const string kRefreshToken = "sample-refresh-value";

        [Test]
        public async Task DescribeResponse_SuccessfulAnswer_LeavesOutTheBody()
        {
            using HttpResponseMessage response = new(HttpStatusCode.OK)
            {
                Content = new StringContent($"{{\"AccessToken\":\"{kAccessToken}\",\"RefreshToken\":\"{kRefreshToken}\"}}")
            };

            string description = await AuthTestHelpers.DescribeResponse(response);

            Assert.That(description, Is.EqualTo($"200 OK: {AuthTestHelpers.kBodyNotShown}"));
        }

        [TestCase(HttpStatusCode.Unauthorized, "401 Unauthorized: Try again")]
        [TestCase(HttpStatusCode.ServiceUnavailable, "503 ServiceUnavailable: Try again")]
        public async Task DescribeResponse_ErrorAnswer_ShowsStatusAndTrimmedBody(HttpStatusCode statusCode, string expected)
        {
            using HttpResponseMessage response = new(statusCode) { Content = new StringContent(" Try again\n") };

            string description = await AuthTestHelpers.DescribeResponse(response);

            Assert.That(description, Is.EqualTo(expected));
        }

        [TestCase(kAccessToken, "new-refresh-value", "access token")]
        [TestCase("new-access-value", kRefreshToken, "refresh token")]
        public void AssertTokenRotation_UnchangedToken_FailsNamingOnlyTheTokenKind(string newAccessToken, string newRefreshToken, string expectedKind)
        {
            TokenPair oldTokens = new() { AccessToken = kAccessToken, RefreshToken = kRefreshToken };
            TokenPair newTokens = new() { AccessToken = newAccessToken, RefreshToken = newRefreshToken };

            AssertionException failure = Assert.Throws<AssertionException>(() => AuthTestHelpers.AssertTokenRotation(oldTokens, newTokens))!;

            Assert.Multiple(() =>
            {
                Assert.That(failure.Message, Does.Contain(expectedKind));
                Assert.That(failure.Message, Does.Not.Contain(kAccessToken));
                Assert.That(failure.Message, Does.Not.Contain(kRefreshToken));
            });
        }

        [Test]
        public void AssertTokenRotation_BothTokensChanged_Passes()
        {
            TokenPair oldTokens = new() { AccessToken = kAccessToken, RefreshToken = kRefreshToken };
            TokenPair newTokens = new() { AccessToken = "new-access-value", RefreshToken = "new-refresh-value" };

            Assert.That(() => AuthTestHelpers.AssertTokenRotation(oldTokens, newTokens), Throws.Nothing);
        }
    }
}
