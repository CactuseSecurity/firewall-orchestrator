using Bunit;
using FWO.Basics;
using FWO.Ui.Shared;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiReportLayoutTest
    {
        [Test]
        public async Task BodyIsRenderedBetweenTheReservedSidebarMargins()
        {
            await using BunitContext context = new();
            IRenderedComponent<ReportLayout> layout = context.Render<ReportLayout>(parameters => parameters
                .Add(p => p.Body, builder => builder.AddContent(0, "report body")));

            Assert.Multiple(() =>
            {
                Assert.That(layout.Markup, Does.Contain("report body"));
                Assert.That(layout.Find("div.w-100").GetAttribute("style"),
                    Does.Contain($"margin-left: {GlobalConst.kSidebarLeftWidth + 10}px"));
                Assert.That(layout.Find("div.w-100").GetAttribute("style"),
                    Does.Contain($"margin-right: {GlobalConst.kSidebarRightWidth + 10}px"));
            });
        }
    }
}
