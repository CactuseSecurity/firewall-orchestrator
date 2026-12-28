using System.Reflection;
using System.Security.Claims;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Middleware.Client;
using FWO.Ui.Pages.Monitoring;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using FWO.Test.Helpers;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Focused tests for the "allow full rollback" setting and the guard that protects the
    /// destructive full-management rollback. They cover the default-safe behaviour, that the
    /// setting is read from the global config, and that the guard blocks the destructive API
    /// calls while the setting is disabled.
    /// </summary>
    [TestFixture]
    internal sealed class ImportRollbackGuardTest
    {
        [Test]
        public void ConfigData_DisablesFullRollbackByDefault()
        {
            FWO.Config.Api.Data.ConfigData configData = new();

            Assert.That(configData.AllowFullRollback, Is.False);
        }

        [Test]
        public void UserConfig_FullRollbackAllowed_DefaultsToFalseWithoutGlobalConfig()
        {
            using UserConfig userConfig = new();

            Assert.That(userConfig.FullRollbackAllowed, Is.False);
        }

        [Test]
        public void UserConfig_FullRollbackAllowed_ReflectsDisabledGlobalConfig()
        {
            SimulatedGlobalConfig globalConfig = new() { AllowFullRollback = false };
            using UserConfig userConfig = UserConfig.ForTextOnly(globalConfig);

            Assert.That(userConfig.FullRollbackAllowed, Is.False);
        }

        [Test]
        public void UserConfig_FullRollbackAllowed_ReflectsEnabledGlobalConfig()
        {
            SimulatedGlobalConfig globalConfig = new() { AllowFullRollback = true };
            using UserConfig userConfig = UserConfig.ForTextOnly(globalConfig);

            Assert.That(userConfig.FullRollbackAllowed, Is.True);
        }

        [Test]
        public async Task FullMgmRollback_DoesNothing_WhenSettingIsDisabled()
        {
            RecordingRollbackApiConn apiConnection = new();
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: false);
            ImportRollback component = RenderRollbackComponent(context);

            await InvokePrivateAsync(component, "FullMgmRollback");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.GetLastImportCallCount, Is.Zero);
                Assert.That(apiConnection.RollbackImportCallCount, Is.Zero);
                Assert.That(apiConnection.DeleteLatestConfigCallCount, Is.Zero);
            });
        }

        [Test]
        public async Task DeleteLatestConfigOfManagement_DoesNothing_WhenSettingIsDisabled()
        {
            RecordingRollbackApiConn apiConnection = new();
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: false);
            ImportRollback component = RenderRollbackComponent(context);

            await InvokePrivateAsync(component, "deleteLatestConfigOfManagement");

            Assert.That(apiConnection.DeleteLatestConfigCallCount, Is.Zero);
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task FullMgmRollback_DeletesEveryImportAndLatestConfig_WhenSettingIsEnabled()
        {
            // FullMgmRollback queries getLastImport once for the initial count check, then reads the newest
            // import ids of the management via getImportIdsByManagement and rolls them back batch by batch
            // until none is left (here one batch); afterwards the latest config row is removed.
            RecordingRollbackApiConn apiConnection = new()
            {
                RemainingImportIds = new Queue<long?>([99]),
                ManagementImportIds = [99, 10]
            };
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: true);
            ImportRollback component = RenderRollbackComponent(context, managementId: 42);

            string log = await ConsoleOutput.CaptureAsync(() => InvokePrivateAsync(component, "FullMgmRollback"));

            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain("Rolled back import id=99 of management id=42 by User: admin1 (DN: uid=admin1,dc=fworch)"));
                Assert.That(log, Does.Contain("Rolled back import id=10 of management id=42 by User: admin1"));
                Assert.That(log, Does.Contain("Deleted the latest config of management id=42 after a full rollback by User: admin1"));
                Assert.That(apiConnection.RollbackImportCallCount, Is.EqualTo(1));
                Assert.That(apiConnection.DeleteLatestConfigCallCount, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task IncompleteImportCanBeRolledBackFromDialog()
        {
            RecordingRollbackApiConn apiConnection = new() { IncompleteImportId = 88 };
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: false);
            List<bool> closingStates = [];
            IRenderedComponent<CascadingAuthenticationState> dialog = RenderRollbackDialog(context,
                [new ImportControl { ControlId = 88, StartTime = DateTime.Now.AddMinutes(-3) }], closingStates);

            Assert.That(dialog.FindAll("#fullRollbackConfirm"), Is.Empty);
            dialog.Find("button.btn-danger").Click();

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.RollbackImportCallCount, Is.EqualTo(1));
                Assert.That(apiConnection.DeleteLatestConfigCallCount, Is.Zero);
                Assert.That(closingStates, Is.EqualTo((List<bool>)[false]));
            });
        }

        [Test]
        public async Task FullRollbackRequiresConfirmationAndCanBeCancelled()
        {
            RecordingRollbackApiConn apiConnection = new();
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: true);
            List<bool> closingStates = [];
            IRenderedComponent<CascadingAuthenticationState> dialog = RenderRollbackDialog(context, null, closingStates);

            Assert.That(dialog.Find("button.btn-danger").HasAttribute("disabled"), Is.True);
            dialog.Find("#fullRollbackConfirm").Change(true);
            Assert.That(dialog.Find("button.btn-danger").HasAttribute("disabled"), Is.False);
            dialog.Find("button.btn-secondary").Click();

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.GetLastImportCallCount, Is.Zero);
                Assert.That(closingStates, Is.EqualTo((List<bool>)[false]));
                Assert.That(dialog.FindAll(".modal-open"), Is.Empty);
            });
        }

        [Test]
        public async Task ConfirmedFullRollbackRemovesLatestConfiguration()
        {
            RecordingRollbackApiConn apiConnection = new()
            {
                RemainingImportIds = new Queue<long?>([88]),
                ManagementImportIds = [88]
            };
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: true);
            List<bool> closingStates = [];
            IRenderedComponent<CascadingAuthenticationState> dialog = RenderRollbackDialog(context, [], closingStates);

            dialog.Find("#fullRollbackConfirm").Change(true);
            dialog.Find("button.btn-danger").Click();

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.GetLastImportCallCount, Is.EqualTo(1));
                Assert.That(apiConnection.DeleteLatestConfigCallCount, Is.EqualTo(1));
                Assert.That(closingStates, Is.EqualTo((List<bool>)[false]));
            });
        }

        [Test]
        public async Task UnauthorizedUserSeesDisabledRollbackAction()
        {
            RecordingRollbackApiConn apiConnection = new();
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: true, role: Roles.Auditor);
            IRenderedComponent<CascadingAuthenticationState> dialog = RenderRollbackDialog(context,
                [new ImportControl { ControlId = 4 }], []);

            Assert.That(dialog.Find("button.btn-danger").HasAttribute("disabled"), Is.True);
        }

        [Test]
        public async Task RollbackQueryFailuresAreReported()
        {
            RecordingRollbackApiConn apiConnection = new() { ThrowOnGetIncompleteImport = true };
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: true);
            List<Exception?> errors = [];
            ImportRollback component = RenderRollbackComponent(context, onMessage: (error, _, _, _) => errors.Add(error));

            await InvokePrivateAsync(component, "Rollback");

            Assert.That(errors.Count(error => error is InvalidOperationException), Is.EqualTo(1));
        }

        [Test]
        public async Task FailedSingleRollbackAndLatestConfigurationDeleteAreReported()
        {
            RecordingRollbackApiConn apiConnection = new()
            {
                IncompleteImportId = 88,
                ThrowOnRollback = true,
                ThrowOnDelete = true
            };
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: true);
            List<Exception?> errors = [];
            ImportRollback component = RenderRollbackComponent(context, onMessage: (error, _, _, _) => errors.Add(error),
                incompleteImports: [new ImportControl { ControlId = 88 }]);

            await InvokePrivateAsync(component, "Rollback");
            await InvokePrivateAsync(component, "deleteLatestConfigOfManagement");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.RollbackImportCallCount, Is.EqualTo(1));
                Assert.That(apiConnection.DeleteLatestConfigCallCount, Is.EqualTo(1));
                Assert.That(errors.Count(error => error is InvalidOperationException), Is.EqualTo(1));
            });
        }

        [Test]
        public async Task FullRollbackHandlesFailureDuringImportEnumeration()
        {
            RecordingRollbackApiConn apiConnection = new()
            {
                RemainingImportIds = new Queue<long?>([88]),
                ThrowOnGetImportIds = true
            };
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: true);
            List<Exception?> errors = [];
            ImportRollback component = RenderRollbackComponent(context, onMessage: (error, _, _, _) => errors.Add(error));

            await InvokePrivateAsync(component, "FullMgmRollback");

            // a failed enumeration must not roll back data or remove the latest config
            Assert.Multiple(() =>
            {
                Assert.That(errors.Count(error => error is InvalidOperationException), Is.EqualTo(1));
                Assert.That(apiConnection.RollbackImportCallCount, Is.Zero);
                Assert.That(apiConnection.DeleteLatestConfigCallCount, Is.Zero);
            });
        }

        [Test]
        public async Task RollbackWithoutIncompleteImportReportsFinishedImport()
        {
            RecordingRollbackApiConn apiConnection = new();
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: false);
            List<(Exception? Error, string Message, bool IsError)> messages = [];
            ImportRollback component = RenderRollbackComponent(context,
                onMessage: (error, _, message, isError) => messages.Add((error, message, isError)),
                incompleteImports: [new ImportControl { ControlId = 77 }]);

            await InvokePrivateAsync(component, "Rollback");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Error, Is.Null);
                Assert.That(messages[0].Message, Is.EqualTo(TextOf("U5106")));
                Assert.That(messages[0].IsError, Is.False);
                Assert.That(apiConnection.RollbackImportCallCount, Is.Zero);
            });
        }

        [Test]
        public async Task Rollback_RollsBackTheImportHoldingTheLock_AlsoForARuleHitImport()
        {
            // the newest rule import (50) finished; the rule hit import 77 holds the lock and is shown as incomplete
            RecordingRollbackApiConn apiConnection = new()
            {
                RemainingImportIds = new Queue<long?>([50]),
                IncompleteImportId = 77
            };
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: false);
            ImportRollback component = RenderRollbackComponent(context, managementId: 42,
                incompleteImports: [new ImportControl { ControlId = 77, ImportTypeId = 5 }]);

            await InvokePrivateAsync(component, "Rollback");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.RolledBackBatches, Is.EqualTo((List<List<long>>)[[77]]));
                Assert.That(apiConnection.GetLastImportCallCount, Is.Zero);
            });
        }

        [Test]
        public async Task Rollback_LeavesANewerImport_WhenTheShownImportFinishedInBetween()
        {
            RecordingRollbackApiConn apiConnection = new() { IncompleteImportId = 78 };
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: false);
            List<string> messages = [];
            ImportRollback component = RenderRollbackComponent(context,
                onMessage: (_, _, message, _) => messages.Add(message),
                incompleteImports: [new ImportControl { ControlId = 77 }]);

            await InvokePrivateAsync(component, "Rollback");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.RollbackImportCallCount, Is.Zero);
                Assert.That(messages, Is.EqualTo((List<string>)[TextOf("U5106")]));
            });
        }

        [Test]
        public async Task FullMgmRollback_RollsBackInBatches_NewestFirst()
        {
            int importCount = 2 * ImportRollback.kFullRollbackBatchSize + 50;
            List<long> importIds = Enumerable.Range(1, importCount).Select(id => (long)id).Reverse().ToList();
            RecordingRollbackApiConn apiConnection = new()
            {
                RemainingImportIds = new Queue<long?>([importIds[0]]),
                ManagementImportIds = importIds
            };
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: true);
            ImportRollback component = RenderRollbackComponent(context, managementId: 42);

            await InvokePrivateAsync(component, "FullMgmRollback");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.RolledBackBatches.Select(batch => batch.Count),
                    Is.EqualTo((List<int>)[ImportRollback.kFullRollbackBatchSize, ImportRollback.kFullRollbackBatchSize, 50]));
                Assert.That(apiConnection.RolledBackBatches.SelectMany(batch => batch), Is.EqualTo(importIds));
                Assert.That(apiConnection.DeleteLatestConfigCallCount, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task FullRollbackShowsTheProgressOverlayUntilTheLastBatchIsDone()
        {
            TaskCompletionSource secondBatchReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);
            List<long> importIds = Enumerable.Range(1, ImportRollback.kFullRollbackBatchSize + 1).Select(id => (long)id).Reverse().ToList();
            RecordingRollbackApiConn apiConnection = new()
            {
                RemainingImportIds = new Queue<long?>([importIds[0]]),
                ManagementImportIds = importIds,
                HeldRollbackCall = 2,
                HeldRollbackRelease = secondBatchReleased.Task,
                AnswerAsynchronously = true
            };
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: true);
            List<bool> closingStates = [];
            IRenderedComponent<CascadingAuthenticationState> dialog = RenderRollbackDialog(context, [], closingStates);

            dialog.Find("#fullRollbackConfirm").Change(true);
            Task rollback = dialog.Find("button.btn-danger").ClickAsync(new());
            // nothing renders between the batches, so the call counter is polled instead of waiting for a render
            await WaitUntil(() => apiConnection.RollbackImportCallCount == 2);

            // between and during the batches the dialog is closed and the overlay stays on
            Assert.Multiple(() =>
            {
                Assert.That(dialog.FindAll(".spinner-border"), Has.Count.EqualTo(1));
                Assert.That(dialog.FindAll("#fullRollbackConfirm"), Is.Empty);
            });

            secondBatchReleased.SetResult();
            await rollback;

            Assert.Multiple(() =>
            {
                Assert.That(dialog.FindAll(".spinner-border"), Is.Empty);
                Assert.That(apiConnection.DeleteLatestConfigCallCount, Is.EqualTo(1));
                Assert.That(closingStates, Is.EqualTo((List<bool>)[false]));
            });
        }

        [Test]
        public async Task SingleRollbackHidesTheProgressOverlayAfterAFailure()
        {
            RecordingRollbackApiConn apiConnection = new() { IncompleteImportId = 88, ThrowOnRollback = true };
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: false);
            IRenderedComponent<CascadingAuthenticationState> dialog = RenderRollbackDialog(context,
                [new ImportControl { ControlId = 88, StartTime = DateTime.Now.AddMinutes(-3) }], []);

            await dialog.Find("button.btn-danger").ClickAsync(new());

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.RollbackImportCallCount, Is.EqualTo(1));
                Assert.That(dialog.FindAll(".spinner-border"), Is.Empty);
            });
        }

        [Test]
        public async Task FullMgmRollback_AlsoRollsBackAnImportStartedDuringTheRollback()
        {
            List<long> importIds = Enumerable.Range(1, ImportRollback.kFullRollbackBatchSize + 10).Select(id => (long)id).Reverse().ToList();
            long startedImportId = importIds[0] + 1;
            RecordingRollbackApiConn apiConnection = new()
            {
                RemainingImportIds = new Queue<long?>([importIds[0]]),
                ManagementImportIds = importIds,
                ImportStartedDuringRollback = startedImportId
            };
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: true);
            ImportRollback component = RenderRollbackComponent(context, managementId: 42);

            await InvokePrivateAsync(component, "FullMgmRollback");

            // the import started during the first batch is the newest one when the ids are read again
            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.RolledBackBatches[1][0], Is.EqualTo(startedImportId));
                Assert.That(apiConnection.RolledBackBatches.SelectMany(batch => batch), Is.EquivalentTo(importIds.Append(startedImportId)));
                Assert.That(apiConnection.ManagementImportIds, Is.Empty);
                Assert.That(apiConnection.DeleteLatestConfigCallCount, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task FullMgmRollback_StopsWhenARolledBackImportIsStillThere()
        {
            RecordingRollbackApiConn apiConnection = new()
            {
                RemainingImportIds = new Queue<long?>([12]),
                ManagementImportIds = [12, 11],
                KeepRolledBackImports = true
            };
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: true);
            List<(string Message, bool IsError)> messages = [];
            ImportRollback component = RenderRollbackComponent(context, managementId: 42,
                onMessage: (_, _, message, isError) => messages.Add((message, isError)));

            await InvokePrivateAsync(component, "FullMgmRollback");

            // the same batch is not rolled back again, and the rollback reports its stop instead of success
            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.RollbackImportCallCount, Is.EqualTo(1));
                Assert.That(apiConnection.DeleteLatestConfigCallCount, Is.Zero);
                Assert.That(messages, Is.EqualTo((List<(string, bool)>)[(TextOf("U5125") + "12", true)]));
            });
        }

        [Test]
        public async Task FullMgmRollback_StopsAtTheFirstFailedBatch()
        {
            List<long> importIds = Enumerable.Range(1, 3 * ImportRollback.kFullRollbackBatchSize).Select(id => (long)id).Reverse().ToList();
            RecordingRollbackApiConn apiConnection = new()
            {
                RemainingImportIds = new Queue<long?>([importIds[0]]),
                ManagementImportIds = importIds,
                ThrowOnRollbackCall = 2
            };
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: true);
            List<Exception?> errors = [];
            ImportRollback component = RenderRollbackComponent(context, managementId: 42, onMessage: (error, _, _, _) => errors.Add(error));

            await InvokePrivateAsync(component, "FullMgmRollback");

            // the older imports stay intact, and the latest config is only removed after a complete rollback
            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.RollbackImportCallCount, Is.EqualTo(2));
                Assert.That(apiConnection.DeleteLatestConfigCallCount, Is.Zero);
                Assert.That(errors.Count(error => error is InvalidOperationException), Is.EqualTo(1));
            });
        }

        private static string TextOf(string key)
        {
            using UserConfig userConfig = UserConfig.ForTextOnly(new SimulatedGlobalConfig());
            return userConfig.GetText(key);
        }

        [Test]
        public async Task InitialFullRollbackQueryFailureIsReported()
        {
            RecordingRollbackApiConn apiConnection = new() { ThrowOnGetLastImportCall = 1 };
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: true);
            List<Exception?> errors = [];
            ImportRollback component = RenderRollbackComponent(context, onMessage: (error, _, _, _) => errors.Add(error));

            await InvokePrivateAsync(component, "FullMgmRollback");

            Assert.Multiple(() =>
            {
                Assert.That(errors.Count(error => error is InvalidOperationException), Is.EqualTo(1));
                Assert.That(apiConnection.DeleteLatestConfigCallCount, Is.Zero);
            });
        }

        [Test]
        public async Task PopupCloseResetsRollbackMode()
        {
            RecordingRollbackApiConn apiConnection = new();
            await using BunitContext context = CreateContext(apiConnection, fullRollbackAllowed: true);
            IRenderedComponent<CascadingAuthenticationState> dialog = RenderRollbackDialog(context, null, []);
            ImportRollback rollback = dialog.FindComponent<ImportRollback>().Instance;

            dialog.Find("button.popup-close").Click();

            Assert.That(rollback.RollbackMode, Is.False);
        }

        [Test]
        public async Task IsRollbackDisabled_BlocksFullRollback_WhenNoIncompleteImportAndSettingDisabled()
        {
            bool disabled = await EvaluateRollbackDisabled(fullRollbackAllowed: false, hasIncompleteImport: false);

            Assert.That(disabled, Is.True);
        }

        [Test]
        public async Task IsRollbackDisabled_AllowsFullRollback_WhenNoIncompleteImportButSettingEnabled()
        {
            bool disabled = await EvaluateRollbackDisabled(fullRollbackAllowed: true, hasIncompleteImport: false);

            Assert.That(disabled, Is.False);
        }

        [Test]
        public async Task IsRollbackDisabled_AllowsSingleRollback_WhenIncompleteImportExistsRegardlessOfSetting()
        {
            // an incomplete import can always be rolled back (single-import rollback), independent of
            // the full-rollback setting.
            bool disabledWhenSettingOff = await EvaluateRollbackDisabled(fullRollbackAllowed: false, hasIncompleteImport: true);
            bool disabledWhenSettingOn = await EvaluateRollbackDisabled(fullRollbackAllowed: true, hasIncompleteImport: true);

            Assert.Multiple(() =>
            {
                Assert.That(disabledWhenSettingOff, Is.False);
                Assert.That(disabledWhenSettingOn, Is.False);
            });
        }

        private static Task<bool> EvaluateRollbackDisabled(bool fullRollbackAllowed, bool hasIncompleteImport)
        {
            // the full page render pulls in BlazorTable, which needs localization services that are
            // irrelevant to this guard. The guard reads only userConfig, so the component is created
            // directly and the injected userConfig is set via reflection.
            SimulatedGlobalConfig globalConfig = new() { AllowFullRollback = fullRollbackAllowed };
            using UserConfig userConfig = UserConfig.ForTextOnly(globalConfig);

            MonitorImportStatus component = new();
            SetInjectedMember(component, "userConfig", userConfig);

            ImportStatus status = new()
            {
                MgmId = 1,
                LastIncompleteImport = hasIncompleteImport ? [new ImportControl { ControlId = 5 }] : []
            };

            MethodInfo method = typeof(MonitorImportStatus).GetMethod("IsRollbackDisabled", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(typeof(MonitorImportStatus).FullName, "IsRollbackDisabled");
            return Task.FromResult((bool)method.Invoke(component, [status])!);
        }

        private static void SetInjectedMember(object component, string memberName, object value)
        {
            Type type = component.GetType();
            PropertyInfo? property = type.GetProperty(memberName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null)
            {
                property.SetValue(component, value);
                return;
            }

            FieldInfo field = type.GetField(memberName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMemberException(type.FullName, memberName);
            field.SetValue(component, value);
        }

        private static BunitContext CreateContext(ApiConnection apiConnection, bool fullRollbackAllowed, string role = Roles.Admin)
        {
            SimulatedGlobalConfig globalConfig = new() { AllowFullRollback = fullRollbackAllowed };

            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new RollbackAuthStateProvider(role));
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton(apiConnection);
            context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            UserConfig userConfig = UserConfig.ForTextOnly(globalConfig);
            userConfig.User.Roles = [role];
            userConfig.User.Name = "admin1";
            userConfig.User.Dn = "uid=admin1,dc=fworch";
            context.Services.AddSingleton<UserConfig>(userConfig);
            return context;
        }

        private static ImportRollback RenderRollbackComponent(BunitContext context, int managementId = 1,
            Action<Exception?, string, string, bool>? onMessage = null, ImportControl[]? incompleteImports = null)
        {
            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                    .Add(p => p.Value, onMessage ?? ((_, _, _, _) => { }))
                    .AddChildContent<ImportRollback>(rollback => rollback
                        .Add(p => p.ManagementId, managementId)
                        .Add(p => p.LastIncompleteImport, incompleteImports))));
            return wrapper.FindComponent<ImportRollback>().Instance;
        }

        private static IRenderedComponent<CascadingAuthenticationState> RenderRollbackDialog(BunitContext context,
            ImportControl[]? incompleteImports, List<bool> closingStates)
        {
            return context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                    .Add(p => p.Value, (_, _, _, _) => { })
                    .AddChildContent<ImportRollback>(rollback => rollback
                        .Add(p => p.ManagementId, 42)
                        .Add(p => p.LastIncompleteImport, incompleteImports)
                        .Add(p => p.RollbackMode, true)
                        .Add(p => p.RollbackModeChanged, EventCallback.Factory.Create<bool>(new object(), _ => { }))
                        .Add(p => p.Closing, EventCallback.Factory.Create<bool>(new object(), closingStates.Add)))));
        }

        private static async Task WaitUntil(Func<bool> condition)
        {
            const int kPollIntervalMs = 10;
            const int kMaxPolls = 500;
            for (int poll = 0; poll < kMaxPolls && !condition(); poll++)
            {
                await Task.Delay(kPollIntervalMs);
            }
            Assert.That(condition(), Is.True, "The condition was not reached in time.");
        }

        private static async Task InvokePrivateAsync(object component, string methodName, params object?[]? args)
        {
            MethodInfo method = component.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(component.GetType().FullName, methodName);
            Task task = (Task)(method.Invoke(component, args) ?? throw new InvalidOperationException($"{methodName} returned null task."));
            await task;
        }

        private sealed class RollbackAuthStateProvider : AuthenticationStateProvider
        {
            private readonly AuthenticationState authenticationState;

            public RollbackAuthStateProvider(params string[] roles)
            {
                ClaimsIdentity identity = new(
                    roles.Select(role => new Claim(ClaimTypes.Role, role)),
                    authenticationType: "Test",
                    nameType: ClaimTypes.Name,
                    roleType: ClaimTypes.Role);
                authenticationState = new AuthenticationState(new ClaimsPrincipal(identity));
            }

            public override Task<AuthenticationState> GetAuthenticationStateAsync()
            {
                return Task.FromResult(authenticationState);
            }
        }

        private sealed class RecordingRollbackApiConn : SimulatedApiConnection
        {
            public int GetLastImportCallCount { get; private set; }
            public int RollbackImportCallCount { get; private set; }
            public int DeleteLatestConfigCallCount { get; private set; }
            public int ThrowOnGetLastImportCall { get; init; }
            public bool ThrowOnRollback { get; init; }
            public bool ThrowOnDelete { get; init; }
            public bool ThrowOnGetImportIds { get; init; }
            public bool ThrowOnGetIncompleteImport { get; init; }
            public int ThrowOnRollbackCall { get; init; }

            // the import holding the import lock, as getIncompleteImport returns it; null: no incomplete import
            public long? IncompleteImportId { get; init; }

            // the import ids of each rollbackImport call
            public List<List<long>> RolledBackBatches { get; } = [];

            // sequence of "latest import id" answers returned by getLastImport; a null id signals
            // that no import exists for the management.
            public Queue<long?> RemainingImportIds { get; init; } = new([null]);

            // import ids of the management, of which getImportIdsByManagement returns the newest up to its limit;
            // a rolled back batch is removed from them, as the database does.
            public IReadOnlyList<long> ManagementImportIds { get => remainingImportIds; init => remainingImportIds = [.. value]; }
            private List<long> remainingImportIds = [];

            // an import that starts while the first batch is rolled back; null: none starts
            public long? ImportStartedDuringRollback { get; init; }

            // rolled back imports stay in place, e.g. because the delete affected no rows
            public bool KeepRolledBackImports { get; init; }

            // the rollbackImport call with this number waits for HeldRollbackRelease before it answers; 0: none waits
            public int HeldRollbackCall { get; init; }
            public Task HeldRollbackRelease { get; init; } = Task.CompletedTask;

            // every answer first yields, as a real request does, so that the click handler is rendered at its first await
            public bool AnswerAsynchronously { get; init; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Task<QueryResponseType> answer = Answer<QueryResponseType>(query, variables);
                return AnswerAsynchronously ? AnswerLater(answer) : answer;
            }

            private static async Task<QueryResponseType> AnswerLater<QueryResponseType>(Task<QueryResponseType> answer)
            {
                await Task.Yield();
                return await answer;
            }

            private Task<QueryResponseType> Answer<QueryResponseType>(string query, object? variables)
            {
                if (query == MonitorQueries.getImportStatus && typeof(QueryResponseType) == typeof(List<ImportStatus>))
                {
                    return Task.FromResult((QueryResponseType)(object)new List<ImportStatus>());
                }
                if (query == ImportQueries.getLastImport && typeof(QueryResponseType) == typeof(List<ImportControl>))
                {
                    GetLastImportCallCount++;
                    if (GetLastImportCallCount == ThrowOnGetLastImportCall)
                        throw new InvalidOperationException("Import lookup failed");
                    long? nextId = RemainingImportIds.Count > 0 ? RemainingImportIds.Dequeue() : null;
                    List<ImportControl> result = nextId == null ? [] : [new ImportControl { ControlId = nextId.Value }];
                    return Task.FromResult((QueryResponseType)(object)result);
                }
                if (query == ImportQueries.getIncompleteImport && typeof(QueryResponseType) == typeof(List<ImportControl>))
                {
                    if (ThrowOnGetIncompleteImport)
                        throw new InvalidOperationException("Incomplete import lookup failed");
                    List<ImportControl> result = IncompleteImportId == null ? [] : [new ImportControl { ControlId = IncompleteImportId.Value }];
                    return Task.FromResult((QueryResponseType)(object)result);
                }
                if (query == ImportQueries.getImportIdsByManagement && typeof(QueryResponseType) == typeof(List<ImportControl>))
                {
                    if (ThrowOnGetImportIds)
                        throw new InvalidOperationException("Import enumeration failed");
                    int limit = ReadLimit(variables);
                    List<ImportControl> result = [.. remainingImportIds.OrderByDescending(id => id).Take(limit)
                        .Select(id => new ImportControl { ControlId = id })];
                    return Task.FromResult((QueryResponseType)(object)result);
                }
                if (query == ImportQueries.rollbackImport && typeof(QueryResponseType) == typeof(ReturnId))
                {
                    RollbackImportCallCount++;
                    if (ThrowOnRollback || RollbackImportCallCount == ThrowOnRollbackCall)
                        throw new InvalidOperationException("Rollback failed");
                    List<long> batch = ReadImportIds(variables);
                    RolledBackBatches.Add(batch);
                    if (!KeepRolledBackImports)
                    {
                        remainingImportIds.RemoveAll(batch.Contains);
                    }
                    if (RollbackImportCallCount == 1 && ImportStartedDuringRollback != null)
                    {
                        remainingImportIds.Add(ImportStartedDuringRollback.Value);
                    }
                    if (RollbackImportCallCount == HeldRollbackCall)
                    {
                        return HeldRollbackRelease.ContinueWith(_ => (QueryResponseType)(object)new ReturnId(), TaskScheduler.Default);
                    }
                    return Task.FromResult((QueryResponseType)(object)new ReturnId());
                }
                if (query == ImportQueries.deleteLatestConfigOfManagement && typeof(QueryResponseType) == typeof(ReturnId))
                {
                    DeleteLatestConfigCallCount++;
                    if (ThrowOnDelete)
                        throw new InvalidOperationException("Delete failed");
                    return Task.FromResult((QueryResponseType)(object)new ReturnId());
                }
                throw new NotImplementedException($"Unexpected query: {query}");
            }

            private static int ReadLimit(object? variables)
            {
                object? limit = variables?.GetType().GetProperty("limit")?.GetValue(variables);
                return limit is int value ? value : throw new InvalidOperationException("getImportIdsByManagement needs a limit");
            }

            private static List<long> ReadImportIds(object? variables)
            {
                object? importIds = variables?.GetType().GetProperty("importIds")?.GetValue(variables);
                return importIds is List<long> ids ? [.. ids] : [];
            }
        }
    }
}
