using Bunit;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiContentSwapTest
    {
        [Test]
        public async Task ButtonsAndDoubleClickSwapTitlesAndContent()
        {
            await using BunitContext context = new();
            IRenderedComponent<ContentSwap> component = context.Render<ContentSwap>(parameters => parameters
                .Add(p => p.Title1, "First")
                .Add(p => p.Title2, "Second")
                .Add(p => p.Content1, (RenderFragment)(builder => builder.AddContent(0, "first content")))
                .Add(p => p.Content2, (RenderFragment)(builder => builder.AddContent(0, "second content"))));

            Assert.That(component.Markup, Does.Contain("first content"));
            Assert.That(component.Markup, Does.Not.Contain("second content"));

            component.FindAll("button")[1].Click();
            Assert.Multiple(() =>
            {
                Assert.That(component.FindAll("button")[0].TextContent, Is.EqualTo("Second"));
                Assert.That(component.Markup, Does.Contain("second content"));
                Assert.That(component.Markup, Does.Not.Contain("first content"));
            });

            component.FindAll("button")[0].DoubleClick();
            Assert.Multiple(() =>
            {
                Assert.That(component.FindAll("button")[0].TextContent, Is.EqualTo("First"));
                Assert.That(component.Markup, Does.Contain("first content"));
            });
        }

        [Test]
        public async Task MissingOptionalContentRendersWithoutError()
        {
            await using BunitContext context = new();
            IRenderedComponent<ContentSwap> component = context.Render<ContentSwap>();

            component.FindAll("button")[1].Click();

            Assert.That(component.FindAll("button"), Has.Count.EqualTo(2));
        }
    }
}
