using Bunit;
using FWO.Data.Modelling;
using FWO.Services.Modelling;
using FWO.Ui.Pages.NetworkModelling;
using FWO.Ui.Shared;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal partial class UiEditNetworkModellingComponentsTest
    {
        [Test]
        public async Task EditConnPopup_Close_ClosesPopupWithoutReplace()
        {
            await using BunitContext context = CreateContext(out _, out _);
            bool displayChanged = true;

            IRenderedComponent<EditConnPopup> component = RenderEditConnPopup(
                context,
                display: true,
                replaceMode: false,
                displayChanged: value => displayChanged = value);

            GetPrivateMethod(typeof(EditConnPopup), "Close").Invoke(component.Instance, null);

            Assert.Multiple(() =>
            {
                Assert.That(displayChanged, Is.False);
                Assert.That(component.Instance.Display, Is.False);
            });
            await Task.CompletedTask;
        }

        [Test]
        public async Task EditConnPopup_Save_InvokesReplaceAndCloses()
        {
            await using BunitContext context = CreateContext(out _, out _);
            int replaceCalls = 0;
            bool displayChanged = true;

            IRenderedComponent<EditConnPopup> component = RenderEditConnPopup(
                context,
                display: false,
                replaceMode: true,
                replace: () =>
                {
                    replaceCalls++;
                    return Task.CompletedTask;
                },
                displayChanged: value => displayChanged = value);

            Task saveTask = (Task)GetPrivateMethod(typeof(EditConnPopup), "Save").Invoke(component.Instance, null)!;
            saveTask.GetAwaiter().GetResult();

            Assert.Multiple(() =>
            {
                Assert.That(replaceCalls, Is.EqualTo(1));
                Assert.That(displayChanged, Is.False);
                Assert.That(component.Instance.Display, Is.False);
            });
            await Task.CompletedTask;
        }

        /// <summary>
        /// The popup displays the connection of the interface provider, whose owner is not the one
        /// the user works on, so it must never show log data even when the setting is enabled.
        /// </summary>
        [Test]
        public async Task EditConnPopup_NeverShowsLogData()
        {
            await using BunitContext context = CreateContext(out _, out SimulatedUserConfig userConfig);
            userConfig.ModNamingConvention = "{}";
            userConfig.ModAppServerTypes = "[]";
            userConfig.ShowLogDataInConnections = true;
            ModellingConnectionHandler handler = CreateConnectionHandler(
                new SimulatedApiConnection(),
                userConfig,
                new ModellingConnection { Name = "conn", Reason = "reason" });

            IRenderedComponent<EditConnPopup> component = RenderEditConnPopup(
                context,
                display: true,
                replaceMode: false,
                connHandler: handler);

            Assert.That(component.FindComponents<LogDataTable>(), Is.Empty);
            await Task.CompletedTask;
        }
    }
}
