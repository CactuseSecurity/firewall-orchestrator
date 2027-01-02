using Bunit;
using FWO.Api.Client;
using FWO.Data.RulePositioning;
using FWO.Data.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using static FWO.Test.UiMonitorSystemUsageTest;

namespace FWO.Test
{
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    internal class UiRulePositionPollingTest
    {
        private const int kStopWaitMilliseconds = 2000;
        private const int kStopPollMilliseconds = 10;

        private readonly StoredRulePositioningReaderTest.RulePositioningReadApiConn apiConn = new();
        private readonly FakePeriodicTaskRunnerFactory runnerFactory = new();
        private int changedCount;

        private BunitContext CreateContext(bool withRunnerFactory = true)
        {
            BunitContext context = new();
            context.Services.AddSingleton<ApiConnection>(apiConn);
            if (withRunnerFactory)
            {
                context.Services.AddSingleton<IPeriodicTaskRunnerFactory>(runnerFactory);
            }
            return context;
        }

        private IRenderedComponent<RulePositionPolling> Render(BunitContext context, bool active, List<WfImplTask> tasks) =>
            context.Render<RulePositionPolling>(parameters => parameters
                .Add(polling => polling.Active, active)
                .Add(polling => polling.ImplementationTasks, tasks)
                .Add(polling => polling.Changed, () =>
                {
                    changedCount++;
                    return Task.CompletedTask;
                }));

        private static WfImplTask PendingTask() => new() { Id = 7, RulePositioningStatus = RulePositioningTaskStatus.kPending };

        [Test]
        public async Task Polling_RunsOnlyWhileThePageIsOpenAndATaskAwaitsItsPosition()
        {
            BunitContext context = CreateContext();
            List<WfImplTask> tasks = [new WfImplTask { Id = 7, RulePositioningStatus = RulePositioningTaskStatus.kFailed }];

            IRenderedComponent<RulePositionPolling> polling = Render(context, true, tasks);
            Assert.That(runnerFactory.CreateCount, Is.Zero, "no task awaits its position");

            tasks.Add(PendingTask());
            polling.Render(parameters => parameters.Add(component => component.Active, false));
            Assert.That(runnerFactory.CreateCount, Is.Zero, "the page is closed");

            polling.Render(parameters => parameters.Add(component => component.Active, true));
            polling.Render(parameters => parameters.Add(component => component.Active, true));
            Assert.Multiple(() =>
            {
                Assert.That(runnerFactory.CreateCount, Is.EqualTo(1), "started once");
                Assert.That(runnerFactory.LastRunner!.Started, Is.True);
                Assert.That(polling.Instance.IsPolling, Is.True);
            });

            await context.DisposeAsync();
            Assert.That(runnerFactory.LastRunner!.Disposed, Is.True);
        }

        [Test]
        public async Task Poll_ShowsTheCalculatedPositionAndStopsWhenNoTaskAwaitsOne()
        {
            BunitContext context = CreateContext();
            WfImplTask pending = PendingTask();
            apiConn.StoredTasks = [new WfImplTask
            {
                Id = 7,
                RulePosition = StoredRulePositioningReaderTest.NewPosition("layer"),
                RulePositioningStatus = RulePositioningTaskStatus.kStored
            }];
            IRenderedComponent<RulePositionPolling> polling = Render(context, true, [pending]);

            await runnerFactory.LastRunner!.Callback();
            polling.Render(parameters => parameters.Add(component => component.Active, true));

            Assert.Multiple(() =>
            {
                Assert.That(changedCount, Is.EqualTo(1));
                Assert.That(pending.RulePosition, Is.Not.Null);
                Assert.That(polling.Instance.IsPolling, Is.False);
                Assert.That(() => runnerFactory.LastRunner.Disposed, Is.True.After(kStopWaitMilliseconds, kStopPollMilliseconds));
            });
            await context.DisposeAsync();
        }

        [Test]
        public async Task Poll_AnUnchangedPositionIsNotShownAgain()
        {
            BunitContext context = CreateContext();
            apiConn.StoredTasks = [PendingTask()];
            IRenderedComponent<RulePositionPolling> polling = Render(context, true, [PendingTask()]);

            await runnerFactory.LastRunner!.Callback();

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.ReadVariables, Has.Count.EqualTo(1));
                Assert.That(changedCount, Is.Zero);
                Assert.That(polling.Instance.IsPolling, Is.True);
            });
            await context.DisposeAsync();
        }

        [Test]
        public async Task Poll_AFailedReadIsRetriedWithTheNextPoll()
        {
            BunitContext context = CreateContext();
            apiConn.ThrowOnRead = true;
            IRenderedComponent<RulePositionPolling> polling = Render(context, true, [PendingTask()]);

            await runnerFactory.LastRunner!.Callback();
            await runnerFactory.LastRunner.Callback();

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.ReadVariables, Has.Count.EqualTo(2));
                Assert.That(changedCount, Is.Zero);
                Assert.That(polling.Instance.IsPolling, Is.True);
            });
            await context.DisposeAsync();
        }

        [Test]
        public async Task Poll_ReadsNothingForAClosedOrRemovedPage()
        {
            BunitContext context = CreateContext();
            List<WfImplTask> tasks = [PendingTask()];
            IRenderedComponent<RulePositionPolling> closed = Render(context, false, tasks);
            await closed.InvokeAsync(closed.Instance.Poll);

            IRenderedComponent<RulePositionPolling> removed = Render(context, true, tasks);
            await removed.Instance.DisposeAsync();
            await removed.InvokeAsync(removed.Instance.Poll);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.ReadVariables, Is.Empty);
                Assert.That(runnerFactory.LastRunner!.Disposed, Is.True);
            });
            await context.DisposeAsync();
        }

        [Test]
        public async Task Polling_UsesTheDefaultRunnerWithoutARegisteredFactory()
        {
            BunitContext context = CreateContext(false);

            IRenderedComponent<RulePositionPolling> polling = Render(context, true, [PendingTask()]);

            Assert.Multiple(() =>
            {
                Assert.That(polling.Instance.IsPolling, Is.True);
                Assert.That(RulePositionPolling.kPollInterval, Is.EqualTo(TimeSpan.FromSeconds(10)));
            });
            await context.DisposeAsync();
        }
    }
}
