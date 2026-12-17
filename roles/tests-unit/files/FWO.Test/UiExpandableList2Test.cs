using Bunit;
using FWO.Config.Api;
using FWO.Ui.Shared;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiExpandableList2Test
    {
        [Test]
        public async Task ShortListsRenderEveryElementWithoutExpansion()
        {
            await using BunitContext context = CreateContext();
            IRenderedComponent<ExpandableList2<string>> list = context.Render<ExpandableList2<string>>(parameters => parameters
                .Add(p => p.Elements, ["first", "second"])
                .Add(p => p.AlwaysShowElements, 2));

            Assert.That(list.FindAll("details"), Is.Empty);
            Assert.That(list.Markup, Does.Contain("first").And.Contain("second"));
        }

        [Test]
        public async Task LongListsPutOverflowAfterTheSummary()
        {
            await using BunitContext context = CreateContext();
            IRenderedComponent<ExpandableList2<string>> list = context.Render<ExpandableList2<string>>(parameters => parameters
                .Add(p => p.Elements, ["first", "second", "third", "fourth"])
                .Add(p => p.AlwaysShowElements, 2));

            Assert.That(list.Find("summary").TextContent, Is.EqualTo("second"));
            Assert.That(list.Find("details").TextContent, Does.Contain("third").And.Contain("fourth"));
            Assert.That(list.Markup, Does.Contain("first"));
        }

        private static BunitContext CreateContext()
        {
            BunitContext context = new();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            return context;
        }
    }
}
