using Bunit;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Ui.Services.Theme;
using FWO.Ui.Shared;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>
    /// Checks the component writing the active theme into the page: it renders the saved theme, follows a saved
    /// change in every open session and renders a given preview selection instead.
    /// </summary>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class ThemeStyleTest : BunitContext
    {
        private readonly ThemeTestGlobalConfig globalConfig = new() { UiTheme = "nacht" };

        /// <summary>
        /// Global configuration that lets a test announce a saved change like the subscription does.
        /// </summary>
        private sealed class ThemeTestGlobalConfig : SimulatedGlobalConfig
        {
            private static readonly ConfigItem[] kNoItems = [];

            public void AnnounceChange()
            {
                InvokeOnChange(this, kNoItems);
            }
        }

        [SetUp]
        public void RegisterConfig()
        {
            Services.AddSingleton<GlobalConfig>(globalConfig);
        }

        [Test]
        public void RendersTheSavedTheme()
        {
            IRenderedComponent<ThemeStyle> cut = Render<ThemeStyle>();

            Assert.That(cut.Markup, Does.Contain("<style>"));
            Assert.That(cut.Markup, Does.Contain("color-scheme:dark;"));
        }

        [Test]
        public void FollowsASavedChange()
        {
            IRenderedComponent<ThemeStyle> cut = Render<ThemeStyle>();

            globalConfig.UiThemeBrand = "#0369a1";
            globalConfig.AnnounceChange();

            cut.WaitForAssertion(() => Assert.That(cut.Markup, Does.Contain("--fwo-brand:#0369a1;")));
        }

        [Test]
        public void RendersAGivenSelectionInsteadOfTheSavedOne()
        {
            IRenderedComponent<ThemeStyle> cut = Render<ThemeStyle>(parameters => parameters
                .Add(component => component.Selection, UiThemeSelection.FromPreset("petrol")));

            Assert.That(cut.Markup, Does.Contain("--fwo-brand:#0f766e;"));
            Assert.That(cut.Markup, Does.Not.Contain("color-scheme:dark;"));
        }

        [Test]
        public void UnsubscribesOnDispose()
        {
            IRenderedComponent<ThemeStyle> cut = Render<ThemeStyle>();
            Assert.That(ThemeStyleSubscribers(), Is.EqualTo(1));

            cut.Instance.Dispose();

            Assert.That(ThemeStyleSubscribers(), Is.Zero);
            Assert.DoesNotThrow(globalConfig.AnnounceChange);
        }

        private int ThemeStyleSubscribers()
        {
            FieldInfo? handlerField = typeof(Config.Api.Config).GetField(nameof(Config.Api.Config.OnChange), BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(handlerField, Is.Not.Null);
            Delegate? handlers = (Delegate?)handlerField!.GetValue(globalConfig);
            return handlers?.GetInvocationList().Count(handler => handler.Target is ThemeStyle) ?? 0;
        }
    }
}
