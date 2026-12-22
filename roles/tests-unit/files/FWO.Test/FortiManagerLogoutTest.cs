using FWO.DeviceAutoDiscovery;
using NUnit.Framework;
using RestSharp;
using System.Net;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class FortiManagerLogoutTest
    {
        [Test]
        public void BuildLogoutBody_PutsTheSessionOnTheTopLevel()
        {
            using JsonDocument body = JsonDocument.Parse(JsonSerializer.Serialize(FortiManagerClient.BuildLogoutBody("sid-1")));
            JsonElement root = body.RootElement;

            Assert.Multiple(() =>
            {
                Assert.That(root.GetProperty("session").GetString(), Is.EqualTo("sid-1"));
                Assert.That(root.GetProperty("method").GetString(), Is.EqualTo("exec"));
                JsonElement logoutParams = root.GetProperty("params")[0];
                Assert.That(logoutParams.GetProperty("url").GetString(), Is.EqualTo("/sys/logout"));
                Assert.That(logoutParams.TryGetProperty("session", out _), Is.False);
            });
        }

        [TestCase(HttpStatusCode.OK, 0, true)]
        [TestCase(HttpStatusCode.OK, -11, false)]
        [TestCase(HttpStatusCode.InternalServerError, 0, false)]
        public void IsSuccessfulLogout_ChecksTheJsonRpcStatus(HttpStatusCode httpStatus, int rpcCode, bool expected)
        {
            RestResponse<FmApiLogoutResponse> response = new(new RestRequest())
            {
                StatusCode = httpStatus,
                ResponseStatus = ResponseStatus.Completed,
                IsSuccessStatusCode = httpStatus == HttpStatusCode.OK,
                Data = new FmApiLogoutResponse { Result = [new FmApiLogoutResult { Status = new FmApiStatus { Code = rpcCode } }] }
            };

            Assert.That(FortiManagerClient.IsSuccessfulLogout(response), Is.EqualTo(expected));
        }

        [Test]
        public void IsSuccessfulLogout_RefusesAnAnswerWithoutResult()
        {
            RestResponse<FmApiLogoutResponse> response = new(new RestRequest())
            {
                StatusCode = HttpStatusCode.OK,
                ResponseStatus = ResponseStatus.Completed,
                IsSuccessStatusCode = true,
                Data = new FmApiLogoutResponse()
            };

            Assert.That(FortiManagerClient.IsSuccessfulLogout(response), Is.False);
        }
    }
}
