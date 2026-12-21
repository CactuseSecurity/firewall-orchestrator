using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Services.Modelling;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class ModellingServiceGroupHandlerTest
    {
        private static readonly ReturnIdWrapper NewServiceGroupWrapper = new()
        {
            ReturnIds = new ReturnId[] { new ReturnId { NewId = 55 } }
        };

        private sealed class RecordingApiConnection : SimulatedApiConnection
        {
            public int NewServiceGroupCalls { get; private set; }
            public int UpdateServiceGroupCalls { get; private set; }
            public int AddLinkCalls { get; private set; }
            public int RemoveLinkCalls { get; private set; }
            public int HistoryCalls { get; private set; }
            public List<ModellingServiceGroup> GroupsWithIdString { get; set; } = [];
            public List<string> IdStringPatterns { get; } = [];
            public object? LastServiceGroupVariables { get; private set; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                if (typeof(QueryResponseType) == typeof(List<ModellingServiceGroup>) && query == ModellingQueries.getServiceGroupsByIdString)
                {
                    IdStringPatterns.Add((string)variables!.GetType().GetProperty("pattern")!.GetValue(variables)!);
                    return Task.FromResult((QueryResponseType)(object)GroupsWithIdString);
                }

                if (typeof(QueryResponseType) == typeof(ReturnIdWrapper) && query == ModellingQueries.newServiceGroup)
                {
                    LastServiceGroupVariables = variables;
                    NewServiceGroupCalls++;
                    return Task.FromResult((QueryResponseType)(object)NewServiceGroupWrapper);
                }

                if (typeof(QueryResponseType) == typeof(ReturnId) && query == ModellingQueries.updateServiceGroup)
                {
                    LastServiceGroupVariables = variables;
                    UpdateServiceGroupCalls++;
                    return Task.FromResult((QueryResponseType)(object)new ReturnId());
                }

                if (typeof(QueryResponseType) == typeof(ReturnId) && query == ModellingQueries.addServiceToServiceGroup)
                {
                    AddLinkCalls++;
                    return Task.FromResult((QueryResponseType)(object)new ReturnId());
                }

                if (typeof(QueryResponseType) == typeof(ReturnId) && query == ModellingQueries.removeServiceFromServiceGroup)
                {
                    RemoveLinkCalls++;
                    return Task.FromResult((QueryResponseType)(object)new ReturnId());
                }

                if (typeof(QueryResponseType) == typeof(ReturnIdWrapper) && query == ModellingQueries.addHistoryEntry)
                {
                    HistoryCalls++;
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper());
                }

                throw new AssertionException($"Unexpected query: {query}");
            }
        }

        private static UserConfig CreateUserConfig(string namingConvention = "")
        {
            UserConfig userConfig = new();
            userConfig.User.Name = "tester";
            userConfig.ModNamingConvention = namingConvention;
            userConfig.Translate = new Dictionary<string, string>
            {
                ["edit_service"] = "edit_service",
                ["save_service"] = "save_service",
                ["edit_service_group"] = "edit_service_group",
                ["save_service_group"] = "save_service_group",
                ["add_service_group"] = "add_service_group",
                ["delete_service"] = "delete_service",
                ["U0001"] = "U0001",
                ["E5102"] = "E5102",
                ["E9003"] = "E9003",
                ["fetch_data"] = "fetch_data"
            };
            return userConfig;
        }

        private static ModellingService CreateService(int id, string name)
        {
            return new ModellingService
            {
                Id = id,
                Name = name,
                Protocol = new NetworkProtocol { Id = 6, Name = "tcp" },
                Port = 80,
                PortEnd = 80
            };
        }

        private static ModellingServiceWrapper Wrap(ModellingService service)
        {
            return new ModellingServiceWrapper { Content = service };
        }

        [Test]
        public void CreateService_SetsGlobalStateOnNewService()
        {
            ModellingServiceGroupHandler handler = new(
                new RecordingApiConnection(),
                CreateUserConfig(),
                new FwoOwner { Id = 5 },
                [],
                new ModellingServiceGroup { IsGlobal = true },
                [],
                [],
                true,
                (_, _, _, _) => { },
                () => Task.CompletedTask);

            handler.CreateService();

            Assert.That(handler.ServiceHandler, Is.Not.Null);
            Assert.That(handler.ServiceHandler!.ActService.IsGlobal, Is.True);
        }

        [Test]
        public async Task Save_AddsServiceGroupAndLinksServices()
        {
            RecordingApiConnection apiConn = new();
            ModellingService service = CreateService(10, "svc1");
            ModellingServiceGroup serviceGroup = new()
            {
                Name = "group",
                IdString = "SG001",
                Comment = "comment",
                Services = [Wrap(service)]
            };
            List<ModellingServiceGroup> serviceGroups = [];
            List<ModellingService> availableServices = [];
            List<KeyValuePair<int, int>> availableSvcElems = [];
            ModellingServiceGroupHandler handler = new(
                apiConn,
                CreateUserConfig(),
                new FwoOwner { Id = 5 },
                serviceGroups,
                serviceGroup,
                availableServices,
                availableSvcElems,
                true,
                (_, _, _, _) => { },
                () => Task.CompletedTask);

            bool result = await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(serviceGroup.Id, Is.EqualTo(55));
                Assert.That(serviceGroups, Has.Count.EqualTo(1));
                Assert.That(availableSvcElems, Has.Count.EqualTo(1));
                Assert.That(apiConn.NewServiceGroupCalls, Is.EqualTo(1));
                Assert.That(apiConn.AddLinkCalls, Is.EqualTo(1));
                Assert.That(apiConn.HistoryCalls, Is.EqualTo(2));
            });
        }

        [Test]
        public async Task Save_UpdatesServiceGroupAndAppliesQueuedChanges()
        {
            RecordingApiConnection apiConn = new();
            ModellingService removeService = CreateService(11, "remove");
            ModellingService addService = CreateService(12, "add");
            ModellingServiceGroup serviceGroup = new()
            {
                Id = 77,
                Name = "group",
                IdString = "SG077",
                Comment = "comment",
                Services = [Wrap(removeService)]
            };
            List<ModellingServiceGroup> serviceGroups = [serviceGroup];
            List<ModellingService> availableServices = [];
            List<KeyValuePair<int, int>> availableSvcElems = [];
            ModellingServiceGroupHandler handler = new(
                apiConn,
                CreateUserConfig(),
                new FwoOwner { Id = 5 },
                serviceGroups,
                serviceGroup,
                availableServices,
                availableSvcElems,
                false,
                (_, _, _, _) => { },
                () => Task.CompletedTask);
            handler.SvcToAdd.Add(addService);
            handler.SvcToDelete = [removeService];

            bool result = await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConn.UpdateServiceGroupCalls, Is.EqualTo(1));
                Assert.That(apiConn.RemoveLinkCalls, Is.EqualTo(1));
                Assert.That(apiConn.AddLinkCalls, Is.EqualTo(1));
                Assert.That(apiConn.HistoryCalls, Is.EqualTo(3));
                Assert.That(handler.SvcToAdd, Is.Empty);
                Assert.That(handler.SvcToDelete, Is.Empty);
            });
        }

        private const string kAppPartConvention = "{\"useAppPart\":true,\"freePartLength\":3}";

        private static ModellingServiceGroupHandler Handler(RecordingApiConnection apiConn, ModellingServiceGroup serviceGroup, bool addMode,
            string namingConvention = kAppPartConvention, List<string>? messages = null)
        {
            return new ModellingServiceGroupHandler(apiConn, CreateUserConfig(namingConvention), new FwoOwner { Id = 5, ExtAppId = "APP-1234" },
                [], serviceGroup, [], [], addMode, (_, _, message, _) => messages?.Add(message), () => Task.CompletedTask);
        }

        [Test]
        public async Task InitIdString_ProposesTheNextFreeNumberBehindPatternAndAppPart()
        {
            RecordingApiConnection apiConn = new() { GroupsWithIdString = [new ModellingServiceGroup { Id = 1, IdString = "SG01234-001" }] };
            ModellingServiceGroup serviceGroup = new() { Name = "Web" };
            ModellingServiceGroupHandler handler = Handler(apiConn, serviceGroup, true);

            await handler.InitIdString();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActServiceGroup.IdString, Is.EqualTo("SG01234-002"));
                Assert.That(handler.ActServiceGroup.ManagedIdString.CombinedFixPart, Is.EqualTo("SG01234"));
                Assert.That(handler.ActServiceGroup.ManagedIdString.FreePart, Is.EqualTo("002"));
                Assert.That(apiConn.IdStringPatterns.Single(), Is.EqualTo("SG01234-%"));
            });
        }

        [Test]
        public async Task InitIdString_GlobalGroupsHaveNoAppPartAndExistingIdsStay()
        {
            ModellingServiceGroupHandler global = Handler(new RecordingApiConnection(), new ModellingServiceGroup { Name = "Web", IsGlobal = true }, true);
            ModellingServiceGroupHandler existing = Handler(new RecordingApiConnection(), new ModellingServiceGroup { Name = "Web", IdString = "SG7" }, false);
            ModellingServiceGroupHandler noAppPart = Handler(new RecordingApiConnection(), new ModellingServiceGroup { Name = "Web" }, true, "");

            await global.InitIdString();
            await existing.InitIdString();
            await noAppPart.InitIdString();

            Assert.Multiple(() =>
            {
                Assert.That(global.ActServiceGroup.IdString, Is.EqualTo("SG001"));
                Assert.That(existing.ActServiceGroup.IdString, Is.EqualTo("SG7"));
                Assert.That(noAppPart.ActServiceGroup.IdString, Is.EqualTo("SG1"));
            });
        }

        [Test]
        public async Task Save_WritesTheIdStringAndRefusesAnIdOfAnotherGroup()
        {
            RecordingApiConnection apiConn = new() { GroupsWithIdString = [new ModellingServiceGroup { Id = 9, IdString = "sg_1" }] };
            List<string> messages = [];
            ModellingServiceGroupHandler taken = Handler(apiConn, new ModellingServiceGroup { Name = "Web", IdString = "SG_1" }, true, "", messages);
            RecordingApiConnection freeConn = new();
            ModellingServiceGroupHandler free = Handler(freeConn, new ModellingServiceGroup { Name = "Web", IdString = "SG_2" }, true, "");

            bool takenSaved = await taken.Save();
            bool freeSaved = await free.Save();

            Assert.Multiple(() =>
            {
                Assert.That(takenSaved, Is.False);
                Assert.That(messages.Single(), Is.EqualTo("SG_1: E9003"));
                Assert.That(apiConn.IdStringPatterns.Single(), Is.EqualTo("SG\\_1"));
                Assert.That(freeSaved, Is.True);
                Assert.That(freeConn.LastServiceGroupVariables!.GetType().GetProperty("idString")!.GetValue(freeConn.LastServiceGroupVariables), Is.EqualTo("SG_2"));
            });
        }

        [Test]
        public async Task Save_RefusesAnIdWithoutFreePartAndKeepsAnUnchangedId()
        {
            List<string> messages = [];
            ModellingServiceGroupHandler withoutFreePart = Handler(new RecordingApiConnection(), new ModellingServiceGroup { Name = "Web", IdString = "SG" }, true, "", messages);
            RecordingApiConnection unchangedConn = new() { GroupsWithIdString = [new ModellingServiceGroup { Id = 9, IdString = "SG3" }] };
            ModellingServiceGroupHandler unchanged = Handler(unchangedConn, new ModellingServiceGroup { Id = 3, Name = "Web", IdString = "SG3" }, false, "");

            bool withoutFreePartSaved = await withoutFreePart.Save();
            bool unchangedSaved = await unchanged.Save();

            Assert.Multiple(() =>
            {
                Assert.That(withoutFreePartSaved, Is.False);
                Assert.That(messages.Single(), Is.EqualTo("E5102"));
                Assert.That(unchangedSaved, Is.True);
                Assert.That(unchangedConn.IdStringPatterns, Is.Empty);
            });
        }
    }
}
