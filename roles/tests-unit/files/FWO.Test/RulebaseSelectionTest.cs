using Bunit;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data.Report;
using FWO.Ui.Shared;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests the start rulebase selection of the management rulebases view.
    /// </summary>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class RulebaseSelectionTest : BunitContext
    {
        private readonly SimulatedUserConfig userConfig = new();

        [SetUp]
        public void SetUpServices()
        {
            Services.AddSingleton<UserConfig>(userConfig);
        }

        /// <summary>
        /// The select all / clear all button is rendered via DisplayService.DisplayButton and therefore follows the iconify setting.
        /// </summary>
        [TestCase(true, false)]
        [TestCase(true, true)]
        [TestCase(false, false)]
        [TestCase(false, true)]
        public void Render_SelectAllButtonFollowsIconifySetting(bool iconify, bool allSelected)
        {
            userConfig.ModIconify = iconify;
            RulebaseManagementSelect management = new()
            {
                Id = 1,
                Name = "Mgmt",
                Rulebases = [new RulebaseSelect { Id = 11, Name = "Policy" }]
            };
            List<RulebaseManagementSelect> managements = [management];
            List<SelectedRulebase> selection = allSelected ? RulebaseSelectionHelper.SelectAll(managements) : [];

            IRenderedComponent<RulebaseSelection> rendered = Render<RulebaseSelection>(parameters => parameters
                .Add(p => p.Managements, managements)
                .Add(p => p.SelectedRulebases, selection));

            AngleSharp.Dom.IElement button = rendered.Find("div.btn-group button");
            string expectedIcon = allSelected ? Icons.ClearAll : Icons.SelectAll;
            string expectedText = allSelected ? "Clear All" : "Select All";
            if (iconify)
            {
                Assert.That(button.QuerySelector("span")?.ClassName, Is.EqualTo(expectedIcon));
                Assert.That(button.QuerySelector("span")?.GetAttribute("title"), Is.EqualTo(expectedText));
            }
            else
            {
                Assert.That(button.QuerySelector("span"), Is.Null);
                Assert.That(button.TextContent.Trim(), Is.EqualTo(expectedText));
            }
        }

        [Test]
        public void ClickingRulebaseAndSelectAllNotifiesTheCurrentSelection()
        {
            List<SelectedRulebase> lastSelection = [];
            List<RulebaseManagementSelect> managements =
            [
                new() { Id = 1, Name = "visible", Visible = true,
                    Rulebases = [new RulebaseSelect { Id = 11, Name = "first" }, new RulebaseSelect { Id = 12, Name = "second" }] },
                new() { Id = 2, Name = "hidden", Visible = false,
                    Rulebases = [new RulebaseSelect { Id = 21, Name = "not shown" }] }
            ];
            IRenderedComponent<RulebaseSelection> component = Render<RulebaseSelection>(parameters => parameters
                .Add(p => p.Managements, managements)
                .Add(p => p.SelectedRulebases, [])
                .Add(p => p.SelectedRulebasesChanged, value => lastSelection = value)
                .Add(p => p.ShowTitle, false));

            Assert.That(component.FindAll("input[type='checkbox']"), Has.Count.EqualTo(2));
            Assert.That(component.FindAll("h5"), Is.Empty);
            component.Find("#rulebase_11").Change(true);
            Assert.That(lastSelection, Has.Count.EqualTo(1));

            component.Find("div.btn-group button").Click();
            Assert.That(lastSelection, Has.Count.EqualTo(2));
            component.Find("div.btn-group button").Click();
            Assert.That(lastSelection, Is.Empty);
        }
    }
}
