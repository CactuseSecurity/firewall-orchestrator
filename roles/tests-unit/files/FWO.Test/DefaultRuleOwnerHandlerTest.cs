using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Recert;
using FWO.Test.Helpers;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class DefaultRuleOwnerHandlerTest
    {
        private static readonly FwoOwner kSuperOwner = new() { Id = FwoOwner.kSuperOwnerId, Name = "super-owner", IsDefault = true };
        private static readonly FwoOwner kPayments = new() { Id = 2, Name = "Payments" };

        /// <summary>A deactivated default owner stays visible, otherwise the page would show no default owner at all.</summary>
        [Test]
        public async Task LoadSelectableOwners_OffersActiveOwnersAndTheCurrentDefault()
        {
            DefaultOwnerApiConnection apiConnection = new();
            apiConnection.Owners.Add(new FwoOwner { Id = 5, Name = "Active" });
            apiConnection.Owners.Add(new FwoOwner { Id = 6, Name = "Inactive", Active = false });
            apiConnection.Owners.Add(new FwoOwner { Id = 7, Name = "Inactive default", Active = false, IsDefault = true });

            List<FwoOwner> owners = await new DefaultRuleOwnerHandler(apiConnection, new SimulatedUserConfig()).LoadSelectableOwners();

            Assert.That(owners.Select(owner => owner.Id), Is.EqualTo(new List<int> { 5, 7 }));
        }

        [Test]
        public async Task SetDefaultOwner_StoresTheOwnerAndNamesTheUserInTheAuditLog()
        {
            DefaultOwnerApiConnection apiConnection = new();
            SimulatedUserConfig userConfig = new();
            userConfig.User.Name = "admin1";
            DefaultRuleOwnerHandler handler = new(apiConnection, userConfig);

            string log = await ConsoleOutput.CaptureAsync(() => handler.SetDefaultOwner(kPayments, kSuperOwner));
            string logWithoutPrevious = await ConsoleOutput.CaptureAsync(() => handler.SetDefaultOwner(kSuperOwner, null));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.StoredIds, Is.EqualTo(new List<int> { 2, FwoOwner.kSuperOwnerId }));
                Assert.That(log, Does.Contain("Changed from super-owner (id=0) to Payments (id=2) by User: admin1"));
                Assert.That(logWithoutPrevious, Does.Contain("Changed from none to super-owner (id=0) by User: admin1"));
            });
        }

        /// <summary>The mutation resets the previous default owner first, so it has to be restored if the new one is gone.</summary>
        [Test]
        public async Task SetDefaultOwner_KeepsThePreviousOneIfTheOwnerWasDeleted()
        {
            DefaultOwnerApiConnection apiConnection = new() { DeletedId = kPayments.Id };
            DefaultRuleOwnerHandler handler = new(apiConnection, new SimulatedUserConfig());

            InvalidOperationException? exception = await Assert.ThrowsAsync<InvalidOperationException>(() => handler.SetDefaultOwner(kPayments, kSuperOwner));
            await Assert.ThrowsAsync<InvalidOperationException>(() => handler.SetDefaultOwner(kPayments, null));

            Assert.That(exception!.Message, Does.Contain("Payments (id=2)"));
            Assert.That(apiConnection.StoredIds, Is.EqualTo(new List<int> { FwoOwner.kSuperOwnerId }));
        }

        /// <summary>The unique index allows one default owner, so the mutation has to reset the previous one before it sets the new one.</summary>
        [Test]
        public void SetDefaultOwner_ResetsThePreviousDefaultFirst()
        {
            int reset = OwnerQueries.setDefaultOwner.IndexOf("is_default: false", StringComparison.Ordinal);
            int set = OwnerQueries.setDefaultOwner.IndexOf("_set: { is_default: true }", StringComparison.Ordinal);

            Assert.That(reset, Is.GreaterThan(0).And.LessThan(set));
        }

        private sealed class DefaultOwnerApiConnection : SimulatedApiConnection
        {
            public List<FwoOwner> Owners { get; } = [];
            public List<int> StoredIds { get; } = [];
            public int? DeletedId { get; init; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == OwnerQueries.getOwnerReferences)
                {
                    return Task.FromResult((QueryResponseType)(object)Owners);
                }
                if (query == OwnerQueries.setDefaultOwner)
                {
                    int id = (int)variables!.GetType().GetProperty("id")!.GetValue(variables)!;
                    bool exists = id != DeletedId;
                    if (exists)
                    {
                        StoredIds.Add(id);
                    }
                    return Task.FromResult((QueryResponseType)(object)new List<ReturnId> { new() { AffectedRows = 1 }, new() { AffectedRows = exists ? 1 : 0 } });
                }
                throw new InvalidOperationException($"Unexpected query: {query}");
            }
        }
    }
}
