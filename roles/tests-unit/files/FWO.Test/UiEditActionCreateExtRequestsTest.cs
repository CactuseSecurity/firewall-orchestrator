using Bunit;
using FWO.Config.Api;
using FWO.Data.Workflow;
using FWO.Ui.Pages.Settings;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests the editor of the action "Create external requests": the setting to write manual targets as well is only
    /// offered for a button on a ticket or request task, is off by default, and is stored with the action.
    /// </summary>
    [TestFixture]
    internal class UiEditActionCreateExtRequestsTest
    {
        private const string kCheckbox = "#writeManualTargets";

        private static BunitContext CreateContext()
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            return context;
        }

        private static WfStateAction Action(StateActionEvents actionEvent, WfObjectScopes scope, string externalParams = "")
        {
            return new WfStateAction
            {
                ActionType = nameof(StateActionTypes.CreateExtRequests),
                Event = actionEvent.ToString(),
                Scope = scope.ToString(),
                ExternalParams = externalParams
            };
        }

        private static void SetParameter(object component, string name, object value)
        {
            System.Reflection.PropertyInfo property = component.GetType().GetProperty(name)
                ?? throw new MissingMemberException(component.GetType().Name, name);
            property.SetValue(component, value);
        }

        private static IRenderedComponent<EditActionCreateExtRequests> Render(BunitContext context, WfStateAction action)
        {
            return context.Render<EditActionCreateExtRequests>(parameters => parameters.Add(component => component.ActAction, action));
        }

        [TestCase(WfObjectScopes.Ticket)]
        [TestCase(WfObjectScopes.RequestTask)]
        public async Task ButtonOnTicketOrRequestTask_OffersTheSettingOffByDefault(WfObjectScopes scope)
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<EditActionCreateExtRequests> rendered = Render(context, Action(StateActionEvents.OfferButton, scope));

            Assert.That(rendered.Find(kCheckbox).HasAttribute("checked"), Is.False);
        }

        [TestCase(StateActionEvents.OfferButton, WfObjectScopes.ImplementationTask)]
        [TestCase(StateActionEvents.OnSet, WfObjectScopes.Ticket)]
        [TestCase(StateActionEvents.OnLeave, WfObjectScopes.RequestTask)]
        public async Task StateOrImplementationTask_DoesNotOfferTheSetting(StateActionEvents actionEvent, WfObjectScopes scope)
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<EditActionCreateExtRequests> rendered = Render(context, Action(actionEvent, scope));

            Assert.That(rendered.FindAll(kCheckbox), Is.Empty);
        }

        [Test]
        public async Task CheckingTheSetting_StoresItWithTheAction()
        {
            await using BunitContext context = CreateContext();
            WfStateAction action = Action(StateActionEvents.OfferButton, WfObjectScopes.Ticket);
            IRenderedComponent<EditActionCreateExtRequests> rendered = Render(context, action);

            await rendered.Find(kCheckbox).ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = true });

            Assert.That(CreateExtRequestsActionParams.FromExternalParams(action.ExternalParams).WriteManualTargets, Is.True);
        }

        [Test]
        public async Task StoredSetting_IsShownChecked()
        {
            await using BunitContext context = CreateContext();
            WfStateAction action = Action(StateActionEvents.OfferButton, WfObjectScopes.RequestTask,
                new CreateExtRequestsActionParams { WriteManualTargets = true }.ToExternalParams());

            IRenderedComponent<EditActionCreateExtRequests> rendered = Render(context, action);

            Assert.That(rendered.Find(kCheckbox).HasAttribute("checked"), Is.True);
        }

        [TestCase("")]
        [TestCase("not json")]
        public void InvalidOrMissingParameters_GiveTheDefault(string externalParams)
        {
            Assert.That(CreateExtRequestsActionParams.FromExternalParams(externalParams).WriteManualTargets, Is.False);
        }

        /// <summary>The general editor tells the popup about a changed event, so that the action specific settings follow it.</summary>
        [Test]
        public async Task EditActionGeneral_EventChange_SetsTheEventAndNotifies()
        {
            EditActionGeneral component = new();
            WfStateAction action = Action(StateActionEvents.OnSet, WfObjectScopes.Ticket);
            string? notifiedEvent = null;
            SetParameter(component, nameof(EditActionGeneral.ActAction), action);
            SetParameter(component, nameof(EditActionGeneral.EventChanged),
                Microsoft.AspNetCore.Components.EventCallback.Factory.Create<string?>(new object(), actionEvent => notifiedEvent = actionEvent));
            System.Reflection.MethodInfo method = typeof(EditActionGeneral).GetMethod("OnEventChanged", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(EditActionGeneral), "OnEventChanged");

            await (Task)method.Invoke(component, [StateActionEvents.OfferButton.ToString()])!;

            Assert.Multiple(() =>
            {
                Assert.That(action.Event, Is.EqualTo(StateActionEvents.OfferButton.ToString()));
                Assert.That(notifiedEvent, Is.EqualTo(StateActionEvents.OfferButton.ToString()));
            });
        }
    }
}
