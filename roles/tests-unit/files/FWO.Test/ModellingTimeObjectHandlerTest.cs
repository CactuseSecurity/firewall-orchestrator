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
    /// <summary>
    /// Tests the time objects of the network modelling: taking over a time object with the same period, generated names
    /// with counter against FWO and firewall names, changes only without foreign usage and deletion only without usage.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ModellingTimeObjectHandlerTest
    {
        private const int kAppId = 5;
        private const int kOtherAppId = 6;
        private static readonly DateOnly kEnd = new(2030, 12, 31);

        private sealed class TimeObjectApiConnection : SimulatedApiConnection
        {
            public List<ModellingTimeObject> SameEnd { get; set; } = [];
            public List<ModellingTimeObject> ByName { get; set; } = [];
            public List<FirewallTimeObjectName> FirewallNames { get; set; } = [];
            public List<ModellingConnection> Usage { get; set; } = [];
            public List<string> Queries { get; } = [];
            public object? LastVariables { get; private set; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
                QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                LastVariables = variables;
                object result = query switch
                {
                    _ when query == ModellingQueries.getTimeObjectsByEndDate => SameEnd,
                    _ when query == ModellingQueries.getTimeObjectsByName => ByName,
                    _ when query == ModellingQueries.getFirewallTimeObjectNames => FirewallNames,
                    _ when query == ModellingQueries.getTimeObjectUsage => Usage,
                    _ when query == ModellingQueries.getTimeObjectsForApp => new List<ModellingTimeObject> { new() { Id = 1, Name = "20301231", EndDate = kEnd } },
                    _ when query == ModellingQueries.newTimeObject => new ReturnIdWrapper { ReturnIds = [new ReturnId { NewId = 42 }] },
                    _ when query == ModellingQueries.updateTimeObject => new ReturnId(),
                    _ when query == ModellingQueries.deleteTimeObject => new object(),
                    _ => throw new AssertionException($"Unexpected query: {query}")
                };
                return Task.FromResult((QueryResponseType)result);
            }

            public static object? Variable(object? variables, string name) => variables?.GetType().GetProperty(name)?.GetValue(variables);
        }

        private static UserConfig Config(string namingConvention = "")
        {
            UserConfig userConfig = new();
            userConfig.User.Name = "imat";
            userConfig.User.Ownerships = [kAppId];
            userConfig.ModNamingConvention = namingConvention;
            userConfig.Translate = new Dictionary<string, string>
            {
                ["E5102"] = "E5102",
                ["E9048"] = "E9048",
                ["E9049"] = "E9049",
                ["E9050"] = "E9050",
                ["E9051"] = "E9051",
                ["time_object_not_editable"] = "not_editable",
                ["add_time_object"] = "add",
                ["edit_time_object"] = "edit",
                ["delete_time_object"] = "delete",
                ["fetch_data"] = "fetch"
            };
            return userConfig;
        }

        private static (ModellingTimeObjectHandler Handler, List<string> Messages) Handler(TimeObjectApiConnection apiConnection, string namingConvention = "")
        {
            List<string> messages = [];
            ModellingTimeObjectHandler handler = new(apiConnection, Config(namingConvention), new FwoOwner { Id = kAppId },
                (_, _, message, _) => messages.Add(message));
            return (handler, messages);
        }

        [Test]
        public async Task Save_CreatesATimeObjectWithAGeneratedName()
        {
            TimeObjectApiConnection apiConnection = new();
            (ModellingTimeObjectHandler handler, _) = Handler(apiConnection);
            handler.Create();
            handler.StartDate = new DateOnly(2000, 1, 1);
            handler.EndDate = kEnd;

            ModellingTimeObject? saved = await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(saved?.Id, Is.EqualTo(42));
                Assert.That(saved?.Name, Is.EqualTo("20301231"));
                Assert.That(saved?.StartDate, Is.Null, "a start until today means at once");
                Assert.That(handler.TimeObjects, Has.Member(saved));
                Assert.That(handler.EditMode, Is.False);
                Assert.That(TimeObjectApiConnection.Variable(apiConnection.LastVariables, "endDate"), Is.EqualTo("2030-12-31"));
                Assert.That(TimeObjectApiConnection.Variable(apiConnection.LastVariables, "appId"), Is.EqualTo(kAppId));
            });
        }

        [Test]
        public async Task Save_TakesOverAnExistingTimeObjectWithTheSamePeriod()
        {
            ModellingTimeObject existing = new() { Id = 7, Name = "20301231", EndDate = kEnd };
            TimeObjectApiConnection apiConnection = new() { SameEnd = [existing] };
            (ModellingTimeObjectHandler handler, _) = Handler(apiConnection);
            handler.Create();
            handler.EndDate = kEnd;

            ModellingTimeObject? saved = await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(saved, Is.SameAs(existing));
                Assert.That(apiConnection.Queries, Does.Not.Contain(ModellingQueries.newTimeObject));
                Assert.That(handler.TimeObjects, Has.Member(existing));
            });
        }

        [Test]
        public async Task Save_CountsUpAgainstFwoAndForeignFirewallNames()
        {
            TimeObjectApiConnection apiConnection = new()
            {
                SameEnd = [new() { Id = 7, Name = "20301231", StartDate = new DateOnly(2030, 7, 1), EndDate = kEnd }],
                ByName = [new() { Id = 7, Name = "20301231", EndDate = kEnd }],
                FirewallNames = [new() { Name = "20301231" }, new() { Name = "20301231_2" }]
            };
            (ModellingTimeObjectHandler handler, _) = Handler(apiConnection);
            handler.Create();
            handler.EndDate = kEnd;

            ModellingTimeObject? saved = await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(saved?.Name, Is.EqualTo("20301231_3"));
                Assert.That(TimeObjectApiConnection.Variable(apiConnection.LastVariables, "name"), Is.EqualTo("20301231_3"));
            });
        }

        [Test]
        public async Task GenerateName_OwnNamesOnTheFirewallAreNotForeign()
        {
            TimeObjectApiConnection apiConnection = new()
            {
                ByName = [new() { Id = 3, Name = "20301231", EndDate = kEnd }],
                FirewallNames = [new() { Name = "20301231" }]
            };
            (ModellingTimeObjectHandler handler, _) = Handler(apiConnection);
            await handler.Edit(new ModellingTimeObject { Id = 3, Name = "20301231", EndDate = kEnd });

            Assert.That(await handler.GenerateName(kEnd), Is.EqualTo("20301231"));
        }

        [Test]
        public async Task Save_RefusesMissingEndStartAfterEndAndNoFreeName()
        {
            TimeObjectApiConnection apiConnection = new() { FirewallNames = [new() { Name = "ima301231" }] };
            (ModellingTimeObjectHandler handler, List<string> messages) = Handler(apiConnection, "{\"timeObjectUserChars\":3,\"timeObjectDateFormat\":\"yyMMdd\"}");
            handler.Create();
            ModellingTimeObject? withoutEnd = await handler.Save();
            handler.StartDate = new DateOnly(2031, 1, 1);
            handler.EndDate = kEnd;
            ModellingTimeObject? startAfterEnd = await handler.Save();
            handler.StartDate = null;
            apiConnection.FirewallNames = [.. Enumerable.Range(2, 98).Select(counter => new FirewallTimeObjectName { Name = $"ima301231_{counter}" })
                .Append(new FirewallTimeObjectName { Name = "ima301231" })];
            ModellingTimeObject? withCounter = await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(withoutEnd, Is.Null);
                Assert.That(startAfterEnd, Is.Null);
                Assert.That(messages, Is.EqualTo(new List<string> { "E5102", "E9051" }));
                Assert.That(withCounter?.Name, Is.EqualTo("i10301231"), "from counter 10 on the counter replaces the end of the user part");
            });
        }

        [Test]
        public async Task Edit_TimeObjectUsedByOtherAppsCannotBeChanged()
        {
            TimeObjectApiConnection apiConnection = new()
            {
                Usage = [new() { Id = 1, Name = "own", AppId = kAppId }, new() { Id = 2, Name = "foreign", AppId = kOtherAppId }]
            };
            (ModellingTimeObjectHandler handler, List<string> messages) = Handler(apiConnection);
            await handler.Edit(new ModellingTimeObject { Id = 3, Name = "20301231", EndDate = kEnd });

            ModellingTimeObject? saved = await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(handler.UsedByOtherApps, Is.True);
                Assert.That(handler.IsOtherApp(apiConnection.Usage[1]), Is.True);
                Assert.That(handler.IsOtherApp(apiConnection.Usage[0]), Is.False);
                Assert.That(saved, Is.Null);
                Assert.That(messages.Single(), Is.EqualTo("not_editable"));
            });
        }

        [Test]
        public async Task Edit_StartChangeKeepsTheNameAndEndChangeRenames()
        {
            TimeObjectApiConnection apiConnection = new() { Usage = [new() { Id = 1, Name = "own", AppId = kAppId }] };
            (ModellingTimeObjectHandler handler, _) = Handler(apiConnection);
            await handler.Load();
            await handler.Edit(handler.TimeObjects[0]);
            handler.StartDate = new DateOnly(2030, 7, 1);
            ModellingTimeObject? startChanged = await handler.Save();
            await handler.Edit(handler.TimeObjects[0]);
            handler.EndDate = new DateOnly(2031, 6, 30);
            ModellingTimeObject? endChanged = await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(startChanged?.Name, Is.EqualTo("20301231"));
                Assert.That(startChanged?.StartDate, Is.EqualTo(new DateOnly(2030, 7, 1)));
                Assert.That(endChanged?.Name, Is.EqualTo("20310630"));
                Assert.That(handler.TimeObjects.Single().Name, Is.EqualTo("20310630"));
                Assert.That(apiConnection.Queries, Does.Not.Contain(ModellingQueries.newTimeObject));
            });
        }

        [Test]
        public async Task Edit_ToThePeriodOfAnotherTimeObjectIsRefused()
        {
            TimeObjectApiConnection apiConnection = new() { SameEnd = [new() { Id = 9, Name = "20301231_2", EndDate = kEnd }] };
            (ModellingTimeObjectHandler handler, List<string> messages) = Handler(apiConnection);
            await handler.Edit(new ModellingTimeObject { Id = 3, Name = "20301231", StartDate = new DateOnly(2030, 7, 1), EndDate = kEnd });
            handler.StartDate = null;

            ModellingTimeObject? saved = await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(saved, Is.Null);
                Assert.That(messages.Single(), Is.EqualTo("E9048 20301231_2"));
            });
        }

        [Test]
        public async Task Delete_OnlyUnusedTimeObjects()
        {
            TimeObjectApiConnection apiConnection = new() { Usage = [new() { Id = 1, Name = "own", AppId = kAppId }] };
            (ModellingTimeObjectHandler handler, List<string> messages) = Handler(apiConnection);
            await handler.Load();
            await handler.RequestDelete(handler.TimeObjects[0]);
            bool deleteOfUsedAsked = handler.DeleteMode;
            apiConnection.Usage = [];
            await handler.RequestDelete(handler.TimeObjects[0]);
            bool deleteOfUnusedAsked = handler.DeleteMode;
            await handler.Delete();

            Assert.Multiple(() =>
            {
                Assert.That(deleteOfUsedAsked, Is.False);
                Assert.That(messages.Single(), Is.EqualTo("E9050"));
                Assert.That(deleteOfUnusedAsked, Is.True);
                Assert.That(handler.DeleteMode, Is.False);
                Assert.That(handler.TimeObjects, Is.Empty);
            });
        }

        [Test]
        public async Task Suggestions_AreOnlyLoadedWhenCreatingWithAnEnd()
        {
            TimeObjectApiConnection apiConnection = new() { SameEnd = [new() { Id = 7, Name = "20301231", EndDate = kEnd }] };
            (ModellingTimeObjectHandler handler, _) = Handler(apiConnection);
            handler.Create();
            await handler.RefreshSuggestions();
            int withoutEnd = handler.SameEndDate.Count;
            handler.EndDate = kEnd;
            await handler.RefreshSuggestions();

            Assert.Multiple(() =>
            {
                Assert.That(withoutEnd, Is.Zero);
                Assert.That(handler.SameEndDate.Single().Id, Is.EqualTo(7));
            });
        }

        [Test]
        public async Task Preview_ShowsTheGeneratedNameForNewTimeObjectsAndChangedEnds()
        {
            TimeObjectApiConnection apiConnection = new() { ByName = [new() { Id = 9, Name = "20301231", StartDate = new DateOnly(2030, 1, 1), EndDate = kEnd }] };
            (ModellingTimeObjectHandler handler, _) = Handler(apiConnection);
            handler.Create();
            string? withoutEnd = handler.PreviewName;
            handler.EndDate = kEnd;
            await handler.RefreshSuggestions();
            string? newName = handler.PreviewName;

            await handler.Edit(new ModellingTimeObject { Id = 9, Name = "20301231", StartDate = new DateOnly(2030, 1, 1), EndDate = kEnd });
            await handler.RefreshSuggestions();
            string? unchangedEnd = handler.PreviewName;
            handler.EndDate = new DateOnly(2031, 1, 31);
            await handler.RefreshSuggestions();
            string? changedEnd = handler.PreviewName;

            Assert.Multiple(() =>
            {
                Assert.That(withoutEnd, Is.Empty);
                Assert.That(newName, Is.EqualTo("20301231_2"), "the name of the other time object is taken");
                Assert.That(unchangedEnd, Is.Empty, "a time object keeps its name while its end stays");
                Assert.That(changedEnd, Is.EqualTo("20310131"));
                Assert.That(handler.SameEndDate, Is.Empty, "suggestions are only made for new time objects");
            });
        }

        [Test]
        public async Task Admin_MayChangeTimeObjectsOfOtherApps()
        {
            TimeObjectApiConnection apiConnection = new() { Usage = [new() { Id = 2, Name = "foreign", AppId = kOtherAppId }] };
            UserConfig userConfig = Config();
            userConfig.User.Roles = [Roles.Admin];
            ModellingTimeObjectHandler handler = new(apiConnection, userConfig, new FwoOwner { Id = kAppId }, (_, _, _, _) => { });
            await handler.Edit(new ModellingTimeObject { Id = 3, Name = "20301231", EndDate = kEnd });

            Assert.That(handler.UsedByOtherApps, Is.False);
        }
    }
}
