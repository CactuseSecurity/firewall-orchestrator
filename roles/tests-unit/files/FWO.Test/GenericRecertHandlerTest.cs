using FWO.Api.Client.Queries;
using FWO.Data.Generic;
using FWO.Recert;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class GenericRecertHandlerTest
    {
        private const string kUserDn = "cn=recertifier,dc=test";

        private static SimulatedUserConfig CreateUserConfig()
        {
            return new SimulatedUserConfig
            {
                RecertificationPeriod = 30,
                User = { Dn = kUserDn }
            };
        }

        private static GenericConfigItem Item(long id, int? ownerId, GenericRecertAction action, int? ownerInterval = null)
        {
            return new GenericConfigItem
            {
                Id = id,
                OwnerId = ownerId,
                SelectedAction = action,
                Owner = ownerId == null ? null : new GenericItemOwner { Id = ownerId.Value, RecertInterval = ownerInterval }
            };
        }

        private static object[] Decisions(SimulatedGenericApiConnection api)
        {
            return [.. api.VariablesOf(GenericQueries.addGenericRecertifications)
                .SelectMany(variables => SimulatedGenericApiConnection.Read<object[]>(variables, "recertifications"))];
        }

        [Test]
        public async Task RecertifyItems_WritesSelectedDecisionsOnly()
        {
            SimulatedGenericApiConnection api = new();
            GenericRecertHandler handler = new(api, CreateUserConfig());

            int written = await handler.RecertifyItems(
                [Item(1, 7, GenericRecertAction.Recertify, 90), Item(2, 7, GenericRecertAction.Decertify), Item(3, 7, GenericRecertAction.None)],
                "ok");

            object[] decisions = Decisions(api);
            Assert.Multiple(() =>
            {
                Assert.That(written, Is.EqualTo(2));
                Assert.That(decisions, Has.Length.EqualTo(2));
                Assert.That(SimulatedGenericApiConnection.Read<long>(decisions[0], "config_item_id"), Is.EqualTo(1));
                Assert.That(SimulatedGenericApiConnection.Read<bool>(decisions[0], "recertified"), Is.True);
                Assert.That(SimulatedGenericApiConnection.Read<string>(decisions[0], "user_dn"), Is.EqualTo(kUserDn));
                Assert.That(SimulatedGenericApiConnection.Read<bool>(decisions[1], "recertified"), Is.False);
            });
        }

        [Test]
        public async Task RecertifyItems_SendsNoDatesTheDatabaseOrTheReaderSets()
        {
            SimulatedGenericApiConnection api = new();

            await new GenericRecertHandler(api, CreateUserConfig()).RecertifyItems([Item(1, 7, GenericRecertAction.Recertify)], null);

            object decision = Decisions(api).Single();
            Assert.Multiple(() =>
            {
                Assert.That(decision.GetType().GetProperty("next_recert_date"), Is.Null);
                Assert.That(decision.GetType().GetProperty("recert_date"), Is.Null);
            });
        }

        [Test]
        public async Task RecertifyItems_WritesLargeSelectionsInChunks()
        {
            SimulatedGenericApiConnection api = new();
            List<GenericConfigItem> items = [.. Enumerable.Range(0, GenericRecertHandler.kMaxDecisionsPerCall + 1)
                .Select(index => Item(index, 7, GenericRecertAction.Recertify))];

            int written = await new GenericRecertHandler(api, CreateUserConfig()).RecertifyItems(items, null);

            Assert.That(written, Is.EqualTo(GenericRecertHandler.kMaxDecisionsPerCall + 1));
            Assert.That(api.VariablesOf(GenericQueries.addGenericRecertifications), Has.Count.EqualTo(2));
        }

        [Test]
        public async Task RecertifyOwner_WritesOwnerAndItemDecisionsInOneCall()
        {
            SimulatedGenericApiConnection api = new() { OwnerRecertId = 55 };
            GenericItemOwner owner = new() { Id = 7, RecertInterval = 60 };

            long? ownerRecertId = await new GenericRecertHandler(api, CreateUserConfig()).RecertifyOwner(owner,
                [Item(1, 7, GenericRecertAction.None), Item(2, 8, GenericRecertAction.None)], "all fine");

            object? ownerVariables = api.VariablesOf(GenericQueries.addGenericOwnerRecertification).Single();
            List<object> decisions = SimulatedGenericApiConnection.Read<List<object>>(ownerVariables, "recertifications");
            Assert.Multiple(() =>
            {
                Assert.That(ownerRecertId, Is.EqualTo(55));
                Assert.That(api.Calls, Has.Count.EqualTo(1), "owner and item decisions must be written in one transaction");
                Assert.That(SimulatedGenericApiConnection.Read<string>(ownerVariables, "userDn"), Is.EqualTo(kUserDn));
                Assert.That(SimulatedGenericApiConnection.Read<int>(ownerVariables, "ownerId"), Is.EqualTo(7));
                Assert.That(decisions, Has.Count.EqualTo(1));
                Assert.That(SimulatedGenericApiConnection.Read<long>(decisions[0], "config_item_id"), Is.EqualTo(1));
                Assert.That(SimulatedGenericApiConnection.Read<bool>(decisions[0], "recertified"), Is.True);
            });
        }

        [Test]
        public async Task RecertifyOwner_ReturnsNullWhenNothingWasWritten()
        {
            SimulatedGenericApiConnection api = new() { OwnerRecertId = null };

            long? ownerRecertId = await new GenericRecertHandler(api, CreateUserConfig()).RecertifyOwner(new GenericItemOwner { Id = 7 },
                [Item(1, 7, GenericRecertAction.None)], null);

            Assert.That(ownerRecertId, Is.Null);
            Assert.That(api.VariablesOf(GenericQueries.addGenericRecertifications), Is.Empty);
        }
    }
}
