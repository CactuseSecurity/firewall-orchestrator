using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using FWO.Api.Client;
using FWO.Basics;
using FWO.Data.Middleware;
using FWO.Middleware.Server;
using FWO.Middleware.Server.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class NormalizedConfigControllerTest
    {
        /// <summary>
        /// Records every query, so that a rejected request can be shown to reach neither the directory nor the api.
        /// </summary>
        private sealed class RecordingApiConnection : SimulatedApiConnection
        {
            public List<string> Queries { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                throw new InvalidOperationException("no query expected");
            }
        }

        private static MethodInfo Endpoint()
        {
            return typeof(NormalizedConfigController).GetMethod(nameof(NormalizedConfigController.Get))
                ?? throw new InvalidOperationException("Get not found");
        }

        private static NormalizedConfigController CreateController(ApiConnection apiConnection)
        {
            ClaimsPrincipal caller = new(new ClaimsIdentity([new Claim("unique_name", "caller"), new Claim("x-hasura-user-id", "3")], "test"));
            return new NormalizedConfigController(new JwtWriter(new RsaSecurityKey(RSA.Create(2048))), [], apiConnection)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = caller } }
            };
        }

        [Test]
        public void EndpointCarriesTheExpensiveRateLimitAndRequestSizeLimit()
        {
            MethodInfo endpoint = Endpoint();

            Assert.Multiple(() =>
            {
                Assert.That(endpoint.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName, Is.EqualTo(ApiRateLimiting.kExpensivePolicy));
                Assert.That(endpoint.GetCustomAttribute<RequestSizeLimitAttribute>(), Is.Not.Null);
                Assert.That(endpoint.GetCustomAttribute<DisableRateLimitingAttribute>(), Is.Null);
                Assert.That(endpoint.GetCustomAttribute<AuthorizeAttribute>()?.Roles, Does.Contain(Roles.Importer));
            });
        }

        [Test]
        public async Task AFailureIsAnsweredWithoutItsDetails()
        {
            NormalizedConfigController controller = CreateController(new RecordingApiConnection());

            IActionResult result = await controller.Get(new NormalizedConfigGetParameters { ManagementIds = [1] });

            ObjectResult error = (ObjectResult)result;
            Assert.Multiple(() =>
            {
                Assert.That(error.StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
                Assert.That(error.Value, Is.EqualTo(NormalizedConfigController.kGenericErrorMessage));
            });
        }

        [Test]
        public async Task AnInvalidRequestIsRejectedWithAllErrorsBeforeAnyQuery()
        {
            RecordingApiConnection apiConnection = new();
            NormalizedConfigController controller = CreateController(apiConnection);

            IActionResult result = await controller.Get(new NormalizedConfigGetParameters
            {
                ManagementIds = [1, 2],
                ConfigTime = new string('1', NormalizedConfigGetParameters.kMaxConfigTimeLength + 1)
            });

            ValidationProblemDetails problem = (ValidationProblemDetails)((BadRequestObjectResult)result).Value!;
            Assert.Multiple(() =>
            {
                Assert.That(problem.Errors.Keys, Is.EquivalentTo((List<string>)["mgm-ids", "config-time"]));
                Assert.That(problem.Errors["mgm-ids"], Is.EqualTo((List<string>)[NormalizedConfigGetParameters.kManagementIdsDescription]));
                Assert.That(apiConnection.Queries, Is.Empty);
            });
        }
    }
}
