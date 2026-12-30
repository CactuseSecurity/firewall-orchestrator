using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Data.Flow;
using FWO.Data.Workflow;
using FWO.Services.Modelling;
using FWO.Test.Mocks;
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
            public List<TimeObject> FirewallNames { get; set; } = [];
            public List<ModellingConnection> Usage { get; set; } = [];
            /// <summary>Whether the API refuses changes, as its permission filter matches no row (no result).</summary>
            public bool RefusesChanges { get; set; }
            /// <summary>Library entries (app, time object); like the primary key of the table, an entry may only exist once.</summary>
            public HashSet<(int AppId, int TimeObjectId)> Selections { get; } = [];
            public List<string> Queries { get; } = [];
            public object? LastVariables { get; private set; }
            public Dictionary<string, object?> VariablesByQuery { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
                QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                LastVariables = variables;
                VariablesByQuery[query] = variables;
                object? result = query switch
                {
                    _ when query == ModellingQueries.getTimeObjectsByEndDate => SameEnd,
                    _ when query == ModellingQueries.getTimeObjectsByNames => ByName,
                    _ when query == ModellingQueries.getFirewallTimeObjectsByNames => FirewallNames,
                    _ when query == FlowQueries.getOfferedFlowTimeObjectsByNames => new List<FlowTimeObject>(),
                    _ when query == RequestQueries.getRequestTimeObjectsByNames => new List<WfReqElement>(),
                    _ when query == RequestQueries.getImplementationTimeObjectsByNames => new List<ImplementationTimeObject>(),
                    _ when query == ModellingQueries.getTimeObjectUsage => Usage,
                    _ when query == ModellingQueries.getTimeObjectsForApp => new List<ModellingTimeObject> { new() { Id = 1, Name = "20301231", EndDate = kEnd } },
                    _ when query == ModellingQueries.newTimeObject => new ReturnIdWrapper { ReturnIds = [new ReturnId { NewId = 42 }] },
                    _ when query == ModellingQueries.updateTimeObject || query == ModellingQueries.updateTimeObjectRemoved => Updated(variables),
                    _ when query == ModellingQueries.addSelectedTimeObject => AddSelection(variables),
                    _ when query == ModellingQueries.removeSelectedTimeObject => Selections.Remove(Selection(variables)),
                    _ when query == ModellingQueries.getSelectedTimeObject => SelectionsOf(variables),
                    _ => throw new AssertionException($"Unexpected query: {query}")
                };
                return Task.FromResult((QueryResponseType)result!);
            }

            private List<TimeObjectSelection> SelectionsOf(object? variables)
            {
                (int appId, int timeObjectId) = Selection(variables);
                return Selections.Contains((appId, timeObjectId)) ? [new() { AppId = appId, TimeObjectId = timeObjectId }] : [];
            }

            private static (int AppId, int TimeObjectId) Selection(object? variables) =>
                ((int)Variable(variables, "appId")!, (int)Variable(variables, "timeObjectId")!);

            private object AddSelection(object? variables)
            {
                if (!Selections.Add(Selection(variables)))
                {
                    throw new InvalidOperationException("duplicate key value violates unique constraint selected_time_objects_pkey");
                }
                return new object();
            }

            public static object? Variable(object? variables, string name) => variables?.GetType().GetProperty(name)?.GetValue(variables);

            private ReturnId? Updated(object? variables) => RefusesChanges ? null : new ReturnId { UpdatedId = (int)Variable(variables, "id")! };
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
                ["remove_time_object_from_list"] = "remove",
                ["E9052"] = "E9052",
                ["E9053"] = "E9053",
                ["fetch_data"] = "fetch"
            };
            return userConfig;
        }

        private static (ModellingTimeObjectHandler Handler, List<string> Messages) Handler(TimeObjectApiConnection apiConnection, string namingConvention = "")
        {
            List<string> messages = [];
            UserConfig userConfig = Config(namingConvention);
            ModellingTimeObjectHandler handler = new(apiConnection, userConfig, new FwoOwner { Id = kAppId },
                (_, _, message, _) => messages.Add(message), TimeObjectNameMiddlewareClient.WithNameService(apiConnection, userConfig));
            return (handler, messages);
        }

        [Test]
        public async Task Save_CreatesATimeObjectWithAGeneratedName()
        {
            TimeObjectApiConnection apiConnection = new();
            (ModellingTimeObjectHandler handler, _) = Handler(apiConnection);
            handler.Create();
            handler.StartImmediately = false;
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
                Assert.That(TimeObjectApiConnection.Variable(apiConnection.VariablesByQuery[ModellingQueries.newTimeObject], "endDate"), Is.EqualTo("2030-12-31"));
                Assert.That(TimeObjectApiConnection.Variable(apiConnection.VariablesByQuery[ModellingQueries.newTimeObject], "appId"), Is.EqualTo(kAppId));
                Assert.That(TimeObjectApiConnection.Variable(apiConnection.VariablesByQuery[ModellingQueries.addSelectedTimeObject], "timeObjectId"), Is.EqualTo(42),
                    "a new time object is put into the list of the app");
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
                Assert.That(apiConnection.Queries, Does.Contain(ModellingQueries.addSelectedTimeObject), "a time object of another app stays in the library");
                Assert.That(TimeObjectApiConnection.Variable(apiConnection.LastVariables, "timeObjectId"), Is.EqualTo(7));
                Assert.That(handler.TimeObjects, Has.Member(existing));
                Assert.That(handler.LastSaveTookOver, Is.True);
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
                Assert.That(TimeObjectApiConnection.Variable(apiConnection.VariablesByQuery[ModellingQueries.newTimeObject], "name"), Is.EqualTo("20301231_3"));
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
            (ModellingTimeObjectHandler handler, List<string> messages) = Handler(apiConnection, "{\"timeObjectPrefix\":\"ima\",\"timeObjectDateFormat\":\"yyMMdd\"}");
            handler.Create();
            ModellingTimeObject? withoutEnd = await handler.Save();
            handler.StartImmediately = false;
            handler.StartDate = new DateOnly(2031, 1, 1);
            handler.EndDate = kEnd;
            ModellingTimeObject? startAfterEnd = await handler.Save();
            handler.StartImmediately = true;
            apiConnection.FirewallNames = [.. Enumerable.Range(2, 98).Select(counter => new TimeObject { Name = $"ima301231_{counter}" })
                .Append(new TimeObject { Name = "ima301231" })];
            ModellingTimeObject? withCounter = await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(withoutEnd, Is.Null);
                Assert.That(startAfterEnd, Is.Null);
                Assert.That(messages, Is.EqualTo(new List<string> { "E5102", "E9051" }));
                Assert.That(withCounter?.Name, Is.EqualTo("i10301231"), "from counter 10 on the counter replaces the end of the prefix");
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
            handler.StartImmediately = false;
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
            handler.StartImmediately = true;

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
                Assert.That(TimeObjectApiConnection.Variable(apiConnection.VariablesByQuery[ModellingQueries.updateTimeObjectRemoved], "removed"), Is.EqualTo(true),
                    "deleting only marks the time object removed");
                Assert.That(TimeObjectApiConnection.Variable(apiConnection.VariablesByQuery[ModellingQueries.updateTimeObjectRemoved], "removalDate"), Is.Not.Null);
            });
        }

        [Test]
        public async Task DeleteAndChange_RefusedByTheApiAreReportedAndChangeNothing()
        {
            TimeObjectApiConnection apiConnection = new() { RefusesChanges = true };
            (ModellingTimeObjectHandler handler, List<string> messages) = Handler(apiConnection);
            await handler.Load();
            await handler.RequestDelete(handler.TimeObjects[0]);
            await handler.Delete();
            bool keptAfterDelete = handler.TimeObjects.Count == 1;
            await handler.Edit(new ModellingTimeObject { Id = 1, Name = "20301231", EndDate = kEnd });
            handler.StartImmediately = false;
            handler.StartDate = new DateOnly(2030, 7, 1);
            ModellingTimeObject? changed = await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(keptAfterDelete, Is.True, "a refused deletion keeps the time object in the list");
                Assert.That(handler.DeleteMode, Is.True);
                Assert.That(changed, Is.Null);
                Assert.That(handler.TimeObjects.Single().StartDate, Is.Null, "a refused change keeps the listed values");
                Assert.That(messages, Is.EqualTo(new List<string> { "E9050", "not_editable" }));
            });
        }

        [Test]
        public async Task Save_ReactivatesARemovedTimeObjectWithTheSamePeriod()
        {
            ModellingTimeObject removed = new() { Id = 7, Name = "20301231", EndDate = kEnd, Removed = true, RemovalDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
            TimeObjectApiConnection apiConnection = new() { SameEnd = [removed] };
            (ModellingTimeObjectHandler handler, _) = Handler(apiConnection);
            handler.Create();
            handler.EndDate = kEnd;
            await handler.RefreshSuggestions();
            List<ModellingTimeObject> offered = handler.SameEndDate;
            ModellingTimeObject? candidate = handler.TakeOverCandidate;

            ModellingTimeObject? saved = await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(offered, Is.Empty, "removed time objects are not offered");
                Assert.That(candidate, Is.SameAs(removed));
                Assert.That(saved, Is.SameAs(removed));
                Assert.That(saved?.Removed, Is.False);
                Assert.That(saved?.RemovalDate, Is.Null);
                Assert.That(apiConnection.Queries, Does.Not.Contain(ModellingQueries.newTimeObject), "the name and the firewall object stay the same");
                Assert.That(apiConnection.Queries.IndexOf(ModellingQueries.addSelectedTimeObject),
                    Is.LessThan(apiConnection.Queries.IndexOf(ModellingQueries.updateTimeObjectRemoved)), "selected first, so that the API allows the change");
                Assert.That(TimeObjectApiConnection.Variable(apiConnection.VariablesByQuery[ModellingQueries.updateTimeObjectRemoved], "removed"), Is.EqualTo(false));
                Assert.That(handler.TimeObjects, Has.Member(removed));
            });
        }

        [Test]
        public async Task Save_RecreatingADeletedTimeObjectReactivatesItWithoutADuplicateEntry()
        {
            TimeObjectApiConnection apiConnection = new();
            (ModellingTimeObjectHandler handler, List<string> messages) = Handler(apiConnection);
            handler.Create();
            handler.EndDate = kEnd;
            ModellingTimeObject created = (await handler.Save())!;
            await handler.RequestDelete(created);
            await handler.Delete();
            bool entryAfterDelete = apiConnection.Selections.Contains((kAppId, created.Id));
            apiConnection.SameEnd = [new() { Id = created.Id, Name = created.Name, EndDate = kEnd, Removed = true }];

            handler.Create();
            handler.EndDate = kEnd;
            ModellingTimeObject? recreated = await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(entryAfterDelete, Is.False, "deleting also leaves the library of the app");
                Assert.That(recreated?.Id, Is.EqualTo(created.Id));
                Assert.That(recreated?.Removed, Is.False);
                Assert.That(messages, Is.Empty);
                Assert.That(apiConnection.Selections, Does.Contain((kAppId, created.Id)));
            });
        }

        [Test]
        public async Task Save_ReactivatingKeepsTheEntryTheAppStillHolds()
        {
            TimeObjectApiConnection apiConnection = new() { SameEnd = [new() { Id = 7, Name = "20301231", EndDate = kEnd, Removed = true }] };
            apiConnection.Selections.Add((kAppId, 7));
            (ModellingTimeObjectHandler handler, List<string> messages) = Handler(apiConnection);
            handler.Create();
            handler.EndDate = kEnd;

            ModellingTimeObject? saved = await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(saved?.Id, Is.EqualTo(7));
                Assert.That(saved?.Removed, Is.False);
                Assert.That(messages, Is.Empty);
                Assert.That(apiConnection.Queries, Does.Not.Contain(ModellingQueries.addSelectedTimeObject), "an entry from before the deletion is kept");
                Assert.That(handler.TimeObjects.Single().Id, Is.EqualTo(7));
            });
        }

        [Test]
        public async Task Edit_ToThePeriodOfARemovedTimeObjectIsAllowed()
        {
            ModellingTimeObject removed = new() { Id = 9, Name = "20301231_2", StartDate = new DateOnly(2030, 7, 1), EndDate = kEnd, Removed = true };
            TimeObjectApiConnection apiConnection = new() { SameEnd = [removed] };
            (ModellingTimeObjectHandler handler, List<string> messages) = Handler(apiConnection);
            await handler.Edit(new ModellingTimeObject { Id = 3, Name = "20301231", EndDate = kEnd });
            handler.StartImmediately = false;
            handler.StartDate = new DateOnly(2030, 7, 1);

            ModellingTimeObject? saved = await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(saved?.Id, Is.EqualTo(3));
                Assert.That(messages, Is.Empty);
                Assert.That(apiConnection.Queries, Does.Not.Contain(ModellingQueries.updateTimeObjectRemoved));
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
        public async Task Save_RefusesAnEndInThePastUnlessAnExpiredTimeObjectKeepsIt()
        {
            DateOnly pastEnd = new(2000, 1, 31);
            TimeObjectApiConnection apiConnection = new();
            (ModellingTimeObjectHandler handler, List<string> messages) = Handler(apiConnection);
            handler.Create();
            handler.EndDate = pastEnd;
            bool newInPast = handler.EndDateInPast;
            ModellingTimeObject? newSaved = await handler.Save();

            await handler.Edit(new ModellingTimeObject { Id = 3, Name = "20000131", EndDate = pastEnd });
            bool keptInPast = handler.EndDateInPast;
            ModellingTimeObject? keptSaved = await handler.Save();

            await handler.Edit(new ModellingTimeObject { Id = 3, Name = "20000131", EndDate = pastEnd });
            handler.EndDate = new DateOnly(2000, 2, 29);
            bool changedInPast = handler.EndDateInPast;
            ModellingTimeObject? changedSaved = await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(newInPast, Is.True);
                Assert.That(newSaved, Is.Null, "a new time object ending in the past would never apply");
                Assert.That(keptInPast, Is.False);
                Assert.That(keptSaved?.Id, Is.EqualTo(3), "an expired time object stays editable while its end is kept");
                Assert.That(changedInPast, Is.True);
                Assert.That(changedSaved, Is.Null, "a changed end in the past is refused");
                Assert.That(messages, Is.EqualTo(new List<string> { "E9053", "E9053" }));
                Assert.That(apiConnection.Queries, Does.Not.Contain(ModellingQueries.newTimeObject));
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
        public async Task StartImmediately_ClearsTheStartAndOtherwiseNeedsAStartDate()
        {
            TimeObjectApiConnection apiConnection = new();
            (ModellingTimeObjectHandler handler, List<string> messages) = Handler(apiConnection);
            handler.Create();
            bool newStartsImmediately = handler.StartImmediately;
            handler.StartImmediately = false;
            handler.EndDate = kEnd;
            ModellingTimeObject? withoutStart = await handler.Save();
            handler.StartDate = new DateOnly(2030, 7, 1);
            handler.StartImmediately = true;
            DateOnly? startAfterChecking = handler.StartDate;
            ModellingTimeObject? immediately = await handler.Save();
            await handler.Edit(new ModellingTimeObject { Id = 3, Name = "20301231", StartDate = new DateOnly(2030, 7, 1), EndDate = kEnd });

            Assert.Multiple(() =>
            {
                Assert.That(newStartsImmediately, Is.True);
                Assert.That(withoutStart, Is.Null);
                Assert.That(messages, Is.EqualTo(new List<string> { "E5102" }), "without the box a start date is mandatory");
                Assert.That(startAfterChecking, Is.Null);
                Assert.That(immediately?.StartDate, Is.Null);
                Assert.That(handler.StartImmediately, Is.False, "a time object with start date is opened without the box");
            });
        }

        [Test]
        public async Task TakeOver_PutsOnlyTimeObjectsNotInTheListIntoIt()
        {
            ModellingTimeObject removedOwn = new() { Id = 8, Name = "20301231", EndDate = kEnd, AppId = kAppId };
            TimeObjectApiConnection apiConnection = new() { SameEnd = [removedOwn] };
            (ModellingTimeObjectHandler handler, _) = Handler(apiConnection);
            handler.Create();
            handler.EndDate = kEnd;
            ModellingTimeObject? takenOverAgain = await handler.Save();
            int selectionsAfterFirst = apiConnection.Queries.Count(query => query == ModellingQueries.addSelectedTimeObject);
            handler.Create();
            handler.EndDate = kEnd;
            await handler.Save();

            Assert.Multiple(() =>
            {
                Assert.That(takenOverAgain, Is.SameAs(removedOwn));
                Assert.That(handler.IsOwn(removedOwn), Is.True);
                Assert.That(selectionsAfterFirst, Is.EqualTo(1), "an own time object removed from the list gets back into it");
                Assert.That(apiConnection.Queries.Count(query => query == ModellingQueries.addSelectedTimeObject), Is.EqualTo(1),
                    "a time object in the list is not put into it again");
            });
        }

        [Test]
        public async Task RequestDelete_OwnTimeObjectUsedOnlyByOtherAppsOnlyLeavesTheList()
        {
            TimeObjectApiConnection apiConnection = new() { Usage = [new() { Id = 2, Name = "foreign", AppId = kOtherAppId }] };
            (ModellingTimeObjectHandler handler, List<string> messages) = Handler(apiConnection);
            await handler.Load();
            await handler.RequestDelete(handler.TimeObjects[0]);
            bool removeAsked = handler.RemoveMode;
            bool deleteAsked = handler.DeleteMode;
            await handler.Remove();

            Assert.Multiple(() =>
            {
                Assert.That(removeAsked, Is.True);
                Assert.That(deleteAsked, Is.False);
                Assert.That(messages, Is.Empty);
                Assert.That(apiConnection.Queries, Does.Contain(ModellingQueries.removeSelectedTimeObject));
                Assert.That(apiConnection.Queries, Does.Not.Contain(ModellingQueries.updateTimeObjectRemoved), "the other apps keep it");
                Assert.That(handler.TimeObjects, Is.Empty);
            });
        }

        [Test]
        public async Task TakeOverCandidate_FollowsTheEnteredPeriod()
        {
            ModellingTimeObject immediately = new() { Id = 7, Name = "20301231", EndDate = kEnd };
            ModellingTimeObject fromJuly = new() { Id = 9, Name = "20301231_2", StartDate = new DateOnly(2030, 7, 1), EndDate = kEnd };
            TimeObjectApiConnection apiConnection = new() { SameEnd = [immediately, fromJuly] };
            (ModellingTimeObjectHandler handler, _) = Handler(apiConnection);
            handler.Create();
            handler.EndDate = kEnd;
            await handler.RefreshSuggestions();
            ModellingTimeObject? withImmediateStart = handler.TakeOverCandidate;
            handler.StartImmediately = false;
            handler.StartDate = new DateOnly(2030, 7, 1);
            handler.RefreshTakeOver();
            ModellingTimeObject? withStartInJuly = handler.TakeOverCandidate;
            handler.StartDate = new DateOnly(2030, 8, 1);
            handler.RefreshTakeOver();

            Assert.Multiple(() =>
            {
                Assert.That(withImmediateStart, Is.SameAs(immediately));
                Assert.That(withStartInJuly, Is.SameAs(fromJuly));
                Assert.That(handler.TakeOverCandidate, Is.Null, "another period creates a new time object");
            });
        }

        [Test]
        public async Task RemoveFromList_OnlyWhileNoConnectionOfTheAppUsesIt()
        {
            ModellingTimeObject foreign = new() { Id = 7, Name = "20301231", EndDate = kEnd, AppId = kOtherAppId };
            TimeObjectApiConnection apiConnection = new() { Usage = [new() { Id = 1, Name = "own", AppId = kAppId }] };
            (ModellingTimeObjectHandler handler, List<string> messages) = Handler(apiConnection);
            await handler.Load();
            handler.TimeObjects.Add(foreign);
            await handler.RequestRemove(foreign);
            bool removeAskedWhileUsed = handler.RemoveMode;
            apiConnection.Usage = [new() { Id = 2, Name = "foreign", AppId = kOtherAppId }];
            await handler.RequestRemove(foreign);
            bool removeAskedWhenUnused = handler.RemoveMode;
            await handler.Remove();

            Assert.Multiple(() =>
            {
                Assert.That(handler.IsOwn(foreign), Is.False);
                Assert.That(removeAskedWhileUsed, Is.False);
                Assert.That(messages, Is.EqualTo(new List<string> { "E9052" }));
                Assert.That(removeAskedWhenUnused, Is.True, "usage by other apps does not keep it in this list");
                Assert.That(apiConnection.Queries, Does.Contain(ModellingQueries.removeSelectedTimeObject));
                Assert.That(apiConnection.Queries, Does.Not.Contain(ModellingQueries.updateTimeObjectRemoved), "the time object itself is kept");
                Assert.That(handler.TimeObjects, Does.Not.Contain(foreign));
                Assert.That(handler.RemoveMode, Is.False);
            });
        }

        [Test]
        public async Task Admin_MayChangeTimeObjectsOfOtherApps()
        {
            TimeObjectApiConnection apiConnection = new() { Usage = [new() { Id = 2, Name = "foreign", AppId = kOtherAppId }] };
            UserConfig userConfig = Config();
            userConfig.User.Roles = [Roles.Admin];
            ModellingTimeObjectHandler handler = new(apiConnection, userConfig, new FwoOwner { Id = kAppId }, (_, _, _, _) => { },
                TimeObjectNameMiddlewareClient.WithNameService(apiConnection, userConfig));
            await handler.Edit(new ModellingTimeObject { Id = 3, Name = "20301231", EndDate = kEnd });

            Assert.That(handler.UsedByOtherApps, Is.False);
        }
    }
}
