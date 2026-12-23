using Bunit;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class ZoneMatrixHintTest
    {
        private static SimulatedUserConfig UserConfig(int designatedZoneMatrixId, params string[] roles)
        {
            SimulatedUserConfig userConfig = new() { DesignatedZoneMatrixId = designatedZoneMatrixId };
            userConfig.User.Roles = [.. roles];
            return userConfig;
        }

        private static List<List<WfReqTask>> Groups(params WfTaskType[] taskTypes)
        {
            return [.. taskTypes.Select(taskType => new List<WfReqTask> { new() { TaskType = taskType.ToString() } })];
        }

        [Test]
        public void IsShown_WithoutDesignatedMatrixForZoneColumnsOfAZoneResolvingRole()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ZoneMatrixHint.IsShown(UserConfig(0, Roles.Planner), Groups(WfTaskType.access)), Is.True);
                Assert.That(ZoneMatrixHint.IsShown(UserConfig(0, Roles.Approver), Groups(WfTaskType.generic, WfTaskType.access)), Is.True);
            });
        }

        [Test]
        public void IsNotShown_WithDesignatedMatrixWithoutZoneColumnsOrForRequesters()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ZoneMatrixHint.IsShown(UserConfig(3, Roles.Planner), Groups(WfTaskType.access)), Is.False, "a matrix is configured");
                Assert.That(ZoneMatrixHint.IsShown(UserConfig(0, Roles.Planner), Groups(WfTaskType.generic)), Is.False, "no zone columns");
                Assert.That(ZoneMatrixHint.IsShown(UserConfig(0, Roles.Planner), []), Is.False, "no tasks");
                Assert.That(ZoneMatrixHint.IsShown(UserConfig(0, Roles.Requester), Groups(WfTaskType.access)), Is.False,
                    "requesters do not see zones anyway");
            });
        }

        [Test]
        public async Task Alert_RendersTheHintOnlyWhenShown()
        {
            await using BunitContext context = new();
            SimulatedUserConfig userConfig = UserConfig(0, Roles.Planner);
            context.Services.AddSingleton<UserConfig>(userConfig);

            IRenderedComponent<ZoneMatrixHintAlert> shown = context.Render<ZoneMatrixHintAlert>(parameters => parameters
                .Add(parameter => parameter.TaskGroups, Groups(WfTaskType.access)));
            IRenderedComponent<ZoneMatrixHintAlert> hidden = context.Render<ZoneMatrixHintAlert>(parameters => parameters
                .Add(parameter => parameter.TaskGroups, Groups(WfTaskType.generic)));

            Assert.Multiple(() =>
            {
                Assert.That(shown.FindAll(".zone-matrix-hint"), Has.Count.EqualTo(1));
                Assert.That(shown.Find(".zone-matrix-hint").TextContent, Is.EqualTo(userConfig.GetText(ZoneMatrixHint.kTextKey)));
                Assert.That(hidden.FindAll(".zone-matrix-hint"), Is.Empty);
            });
        }
    }
}
