using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Generic;
using FWO.Middleware.Server;
using FWO.Services.Generic;
using GraphQL.Client.Http;
using Microsoft.IdentityModel.Tokens;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Covers the restriction of generic recertification to device types per owner responsible type (#5788):
    /// maintaining the assignments, their display and the JWT claim derived from them.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class GenericRecertScopeTest
    {
        private const string kResponsiblesClaim = "x-hasura-generic-recert-responsibles";

        private sealed class ScopeApiConnection : SimulatedApiConnection
        {
            public List<GenericRecertDevType> Assignments { get; set; } = [];
            public List<(string Query, object? Variables)> Calls { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                Calls.Add((query, variables));
                object result = query == GenericQueries.getGenericRecertDevTypes ? Assignments : new object();
                return Task.FromResult((QueryResponseType)result);
            }
        }

        [Test]
        public async Task GetDevTypesByResponsibleType_GroupsAndSorts()
        {
            ScopeApiConnection api = new()
            {
                Assignments = [new() { OwnerResponsibleTypeId = 1, DevTypId = 1002 }, new() { OwnerResponsibleTypeId = 1, DevTypId = 1001 }, new() { OwnerResponsibleTypeId = 2, DevTypId = 1001 }]
            };

            Dictionary<int, List<int>> devTypes = await new GenericRecertScopeService(api).GetDevTypesByResponsibleType();

            Assert.That(devTypes[1], Is.EqualTo([1001, 1002]));
            Assert.That(devTypes[2], Is.EqualTo([1001]));
        }

        [Test]
        public async Task SetDevTypes_ReplacesAssignmentsOfTheResponsibleType()
        {
            ScopeApiConnection api = new();

            await new GenericRecertScopeService(api).SetDevTypes(5, [1001, 1001, 1002]);

            (string query, object? variables) = api.Calls.Single();
            List<object> devTypes = (List<object>)variables!.GetType().GetProperty("devTypes")!.GetValue(variables)!;
            Assert.Multiple(() =>
            {
                Assert.That(query, Is.EqualTo(GenericQueries.setGenericRecertDevTypes));
                Assert.That(variables.GetType().GetProperty("ownerResponsibleTypeId")!.GetValue(variables), Is.EqualTo(5));
                Assert.That(devTypes, Has.Count.EqualTo(2));
                Assert.That(devTypes[0].GetType().GetProperty("owner_responsible_type_id")!.GetValue(devTypes[0]), Is.EqualTo(5));
            });
        }

        [Test]
        public void DisplayDevTypes_UsesDeviceTypeNamesOrIds()
        {
            List<GenericKeyConfig> keyConfigs =
            [
                new() { DevTypId = 1001, DeviceType = new DeviceType { Name = "Skyhigh Web Gateway", Version = "12ff" } },
                new() { DevTypId = 1002 }
            ];

            Assert.That(GenericRecertScopeService.DisplayDevTypes([1001, 1002, 1099], keyConfigs), Is.EqualTo("Skyhigh Web Gateway 12ff, 1002, 1099"));
            Assert.That(GenericRecertScopeService.DisplayDevTypes([], keyConfigs), Is.Empty);
        }

        [TestCase(new int[0], "{}")]
        [TestCase(new[] { 11, 12 }, "{11,12}")]
        public void Jwt_AlwaysCarriesGenericRecertResponsibles(int[] responsibleIds, string expectedClaim)
        {
            using RSA rsa = RSA.Create(2048);
            JwtWriter writer = new(new RsaSecurityKey(rsa));
            UiUser user = new() { Name = "user", Dn = "cn=user", Roles = ["recertifier"], GenericRecertResponsibleIds = [.. responsibleIds] };

            string jwt = writer.CreateJWT(user, TimeSpan.FromMinutes(5));

            JwtSecurityToken token = new JwtSecurityTokenHandler().ReadJwtToken(jwt);
            Assert.That(token.Claims.Single(claim => claim.Type == kResponsiblesClaim).Value, Is.EqualTo(expectedClaim));
        }
    }
}
