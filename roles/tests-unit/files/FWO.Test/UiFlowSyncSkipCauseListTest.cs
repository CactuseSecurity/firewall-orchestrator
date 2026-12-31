using BlazorTable;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Test.Helpers;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    internal class UiFlowSyncSkipCauseListTest
    {
        private static readonly TimeSpan kShortPollInterval = TimeSpan.FromMilliseconds(20);
        private static readonly TimeSpan kWaitTimeout = TimeSpan.FromSeconds(10);

        private static Task<bool> WaitUntil(Func<bool> condition)
        {
            return PollingWait.UntilAsync(condition, kWaitTimeout);
        }

        private static int Count(List<(Exception? Exception, string Message, bool IsError)> messages)
        {
            lock (messages)
            {
                return messages.Count;
            }
        }

        private static BunitContext CreateContext(FlowSyncProgressApiConn apiConnection, int flowSyncSleepTime = 0)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddBlazorTable();
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig { FlowSyncSleepTime = flowSyncSleepTime });
            return context;
        }

        private static IRenderedComponent<FlowSyncSkipCauseList> Render(BunitContext context,
            List<(Exception? Exception, string Message, bool IsError)> messages)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, _, message, isError) =>
            {
                lock (messages)
                {
                    messages.Add((exception, message, isError));
                }
            };
            return context.Render<FlowSyncSkipCauseList>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .Add(parameter => parameter.Kind, FlowSyncSkipCauseKind.Service)
                .Add(parameter => parameter.PollInterval, kShortPollInterval));
        }

        private static object? GetPollCancellation(FlowSyncSkipCauseList component)
        {
            FieldInfo field = typeof(FlowSyncSkipCauseList).GetField("pollCancellation", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(nameof(FlowSyncSkipCauseList), "pollCancellation");
            return field.GetValue(component);
        }

        [TestCase(0, true)]
        [TestCase(60, false)]
        public async Task RegularSyncOffNote_IsShownOnlyWhileTheFlowSyncSleepTimeIsZero(int flowSyncSleepTime, bool noteShown)
        {
            FlowSyncProgressApiConn apiConnection = new();
            await using BunitContext context = CreateContext(apiConnection, flowSyncSleepTime);

            IRenderedComponent<FlowSyncSkipCauseList> component = Render(context, []);

            string note = new SimulatedUserConfig().GetText("U5037");
            component.WaitForAssertion(() => Assert.That(component.Markup.Contains(note), Is.EqualTo(noteShown)));
        }

        [Test]
        public async Task Polling_FailedPollIsRetriedWithoutError_AndFinishedUpdateIsReported()
        {
            FlowSyncProgressApiConn apiConnection = new() { FailingPolls = 2 };
            List<(Exception? Exception, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreateContext(apiConnection);

            IRenderedComponent<FlowSyncSkipCauseList> component = Render(context, messages);

            SimulatedUserConfig userConfig = new();
            Assert.That(await WaitUntil(() => apiConnection.RequestQueries >= 5 && GetPollCancellation(component.Instance) == null), Is.True);
            Assert.That(messages, Has.Count.EqualTo(1));
            Assert.Multiple(() =>
            {
                Assert.That(messages[0].IsError, Is.False);
                Assert.That(messages[0].Exception, Is.Null);
                Assert.That(messages[0].Message, Is.EqualTo(userConfig.GetText("U5029")));
            });
            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain(userConfig.GetText("flow_sync_last_update"))));
            Assert.That(apiConnection.RequestQueries, Is.EqualTo(5), "initial load, 2 failed polls, finished poll, reload");
        }

        [Test]
        public async Task Polling_StopsWithErrorAfterRepeatedFailures_AndCanBeStartedAgain()
        {
            FlowSyncProgressApiConn apiConnection = new() { FailingPolls = 3 };
            List<(Exception? Exception, string Message, bool IsError)> messages = [];
            await using BunitContext context = CreateContext(apiConnection);

            IRenderedComponent<FlowSyncSkipCauseList> component = Render(context, messages);

            Assert.That(await WaitUntil(() => Count(messages) > 0), Is.True);
            Assert.That(messages, Has.Count.EqualTo(1));
            Assert.Multiple(() =>
            {
                Assert.That(messages[0].IsError, Is.True);
                Assert.That(messages[0].Exception, Is.InstanceOf<HttpRequestException>());
            });
            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.RequestQueries, Is.EqualTo(4), "initial load and 3 failed polls");
                Assert.That(GetPollCancellation(component.Instance), Is.Null);
            });

            apiConnection.AlwaysPending = true;
            await component.InvokeAsync(component.Instance.Refresh);

            Assert.That(GetPollCancellation(component.Instance), Is.Not.Null);
        }

        private static FlowSyncSkipCauseEntry CreateEntry(long id, string name, FlowSyncSkipReason reason)
        {
            return new FlowSyncSkipCauseEntry
            {
                Id = id,
                ManagementId = 10,
                ReasonName = reason.ToString(),
                Management = new Management { Id = 10, Name = "Management" },
                Service = new NetworkService { Id = id, Name = name, Uid = $"uid-{id}" }
            };
        }

        [Test]
        public async Task HideNotMappable_ShowsOnlyObjectsThatCanBeMapped()
        {
            FlowSyncProgressApiConn apiConnection = new()
            {
                SkipCauses =
                [
                    CreateEntry(1, "icmp-a", FlowSyncSkipReason.ServiceWithoutPorts),
                    CreateEntry(2, "empty-group", FlowSyncSkipReason.GroupWithoutMembers)
                ]
            };
            await using BunitContext context = CreateContext(apiConnection);
            SimulatedUserConfig userConfig = new();

            IRenderedComponent<FlowSyncSkipCauseList> component = context.Render<FlowSyncSkipCauseList>(parameters => parameters
                .Add(parameter => parameter.Kind, FlowSyncSkipCauseKind.Service));
            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("empty-group")));
            Assert.That(component.Markup, Does.Contain($"{userConfig.GetText("hide_not_mappable")} (1)"));

            component.Find("input[type='checkbox']").Change(true);

            component.WaitForAssertion(() =>
            {
                Assert.That(component.Markup, Does.Not.Contain("empty-group"));
                Assert.That(component.Markup, Does.Contain("icmp-a"));
            });
        }

        [Test]
        public async Task OnlyBlocking_HidesObjectsNoRuleUsesAndTheyHaveNoRulesButton()
        {
            FlowSyncSkipCauseEntry blocking = CreateEntry(1, "icmp-a", FlowSyncSkipReason.ServiceWithoutPorts);
            blocking.BlockedRuleCount = 3;
            FlowSyncProgressApiConn apiConnection = new() { SkipCauses = [blocking, CreateEntry(2, "icmp-unused", FlowSyncSkipReason.ServiceWithoutPorts)] };
            await using BunitContext context = CreateContext(apiConnection);
            SimulatedUserConfig userConfig = new();
            string rulesText = userConfig.GetText("rules");

            IRenderedComponent<FlowSyncSkipCauseList> component = context.Render<FlowSyncSkipCauseList>(parameters => parameters
                .Add(parameter => parameter.Kind, FlowSyncSkipCauseKind.Service));
            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("icmp-unused")));
            Assert.Multiple(() =>
            {
                Assert.That(component.Markup, Does.Contain($"{userConfig.GetText("only_blocking_objects")} (1)"));
                Assert.That(component.FindAll("button").Count(button => button.InnerHtml.Contains(rulesText, StringComparison.Ordinal)), Is.EqualTo(1));
            });

            component.Find("#flowSyncOnlyBlockingService").Change(true);

            component.WaitForAssertion(() =>
            {
                Assert.That(component.Markup, Does.Not.Contain("icmp-unused"));
                Assert.That(component.Markup, Does.Contain("icmp-a"));
            });
        }

        [TestCase(FlowSyncSkipCauseKind.Service, "service_objects_without_flow", "protocol")]
        [TestCase(FlowSyncSkipCauseKind.TimeObject, "time_objects_without_flow", null)]
        public async Task TitleAndTechnicalColumn_FollowTheKindOfObject(FlowSyncSkipCauseKind kind, string titleKey, string? columnKey)
        {
            FlowSyncSkipCauseEntry entry = CreateEntry(1, "icmp-a", FlowSyncSkipReason.ServiceWithoutPorts);
            if (kind == FlowSyncSkipCauseKind.TimeObject)
            {
                entry = new FlowSyncSkipCauseEntry
                {
                    Id = 1,
                    ManagementId = 10,
                    ReasonName = nameof(FlowSyncSkipReason.TimeObjectWithoutTimes),
                    Management = new Management { Id = 10, Name = "Management" },
                    TimeObject = new TimeObject { Id = 1, Name = "weekdays", Uid = "uid-1" }
                };
            }
            FlowSyncProgressApiConn apiConnection = new() { SkipCauses = [entry] };
            await using BunitContext context = CreateContext(apiConnection);
            SimulatedUserConfig userConfig = new();

            IRenderedComponent<FlowSyncSkipCauseList> component = context.Render<FlowSyncSkipCauseList>(parameters => parameters
                .Add(parameter => parameter.Kind, kind));
            component.WaitForAssertion(() => Assert.That(component.FindAll("tbody tr"), Is.Not.Empty));

            List<string> headers = [.. component.FindAll("th").Select(header => header.TextContent.Trim())];
            Assert.Multiple(() =>
            {
                Assert.That(component.Find("h4").TextContent, Is.EqualTo(userConfig.GetText(titleKey)));
                Assert.That(headers, Does.Not.Contain(userConfig.GetText("details")));
                if (columnKey != null)
                {
                    Assert.That(headers, Does.Contain(userConfig.GetText(columnKey)));
                }
                else
                {
                    Assert.That(headers, Does.Not.Contain(userConfig.GetText("protocol")));
                    Assert.That(headers, Does.Not.Contain(userConfig.GetText("type")));
                }
            });
        }

        [Test]
        public async Task HideNotMappable_IsNotOfferedWhenAllObjectsCanBeMapped()
        {
            FlowSyncProgressApiConn apiConnection = new() { SkipCauses = [CreateEntry(1, "icmp-a", FlowSyncSkipReason.ServiceWithoutPorts)] };
            await using BunitContext context = CreateContext(apiConnection);

            IRenderedComponent<FlowSyncSkipCauseList> component = context.Render<FlowSyncSkipCauseList>(parameters => parameters
                .Add(parameter => parameter.Kind, FlowSyncSkipCauseKind.Service));
            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("icmp-a")));

            Assert.That(component.FindAll("input[type='checkbox']"), Is.Empty);
        }
    }

    /// <summary>
    /// Returns an open request for management 10 at the first load, then fails the given number of polls, then reports
    /// the update of management 10 as finished.
    /// </summary>
    internal sealed class FlowSyncProgressApiConn : SimulatedApiConnection
    {
        public List<FlowSyncSkipCauseEntry> SkipCauses { get; set; } = [];
        public int FailingPolls { get; set; }
        public bool AlwaysPending { get; set; }
        public int RequestQueries { get; private set; }

        private readonly DateTime requestedAt = DateTime.UtcNow;
        private bool finished;

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            if (query == FlowQueries.getFlowSyncSkipCauses)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSyncSkipCauseEntry>(SkipCauses));
            }
            if (query == FlowQueries.getFlowSelectableManagements)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { new() { Id = 10, Name = "Management" } });
            }
            if (query == FlowQueries.getFlowSyncRequests)
            {
                return Task.FromResult((QueryResponseType)(object)GetRequests());
            }
            if (query == FlowQueries.getFlowSyncStatus)
            {
                List<FlowSyncStatus> statuses = finished
                    ? [new FlowSyncStatus { ManagementId = 10, LastStartedAt = requestedAt, LastFinishedAt = DateTime.UtcNow, LastSucceeded = true }]
                    : [];
                return Task.FromResult((QueryResponseType)(object)statuses);
            }
            throw new AssertionException($"Unexpected query: {query}");
        }

        private List<FlowSyncRequest> GetRequests()
        {
            RequestQueries++;
            if (RequestQueries > 1 && RequestQueries <= 1 + FailingPolls)
            {
                throw new HttpRequestException("An error occurred while sending the request.");
            }
            finished = RequestQueries > 1 && !AlwaysPending;
            return finished ? [] : [new FlowSyncRequest { ManagementId = 10, FirstRequestedAt = requestedAt, LastRequestedAt = requestedAt, RunNow = true }];
        }
    }
}
