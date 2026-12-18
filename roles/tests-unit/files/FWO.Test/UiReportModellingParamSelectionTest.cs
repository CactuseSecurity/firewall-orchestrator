using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Report;
using FWO.Ui.Pages.Reporting;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace FWO.Test
{
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class UiReportModellingParamSelectionTest
    {
        [Test]
        public async Task VarianceAnalysisCollapsesMultiOwnerSelectionToDisplayedOwner()
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(new ReportModellingParamSelectionTestApiConn());
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig { User = { Roles = [Roles.Admin] } });

            FwoOwner firstOwner = new() { Id = 11, Name = "App One" };
            FwoOwner secondOwner = new() { Id = 12, Name = "App Two" };
            ModellingFilter modellingFilter = new()
            {
                SelectedOwners = [firstOwner, secondOwner]
            };

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<ReportModellingParamSelection>(childParameters => childParameters
                    .Add(p => p.ModellingFilter, modellingFilter)
                    .Add(p => p.ReportType, ReportType.VarianceAnalysis)));

            wrapper.WaitForAssertion(() =>
            {
                Assert.That(modellingFilter.SelectedOwners, Has.Count.EqualTo(1));
                Assert.That(modellingFilter.SelectedOwner.Id, Is.EqualTo(firstOwner.Id));
            });
        }

        [Test]
        public async Task OwnerRecertificationRendersNestedOwnerRecertSelectionAndCopiesLoadedOwners()
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(new ReportModellingParamSelectionTestApiConn(
            [
                new() { Id = 11, Name = "App One" },
                new() { Id = 12, Name = "App Two" }
            ]));
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig { User = { Roles = [Roles.Admin] } });

            ModellingFilter modellingFilter = new();

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<ReportModellingParamSelection>(childParameters => childParameters
                    .Add(p => p.ModellingFilter, modellingFilter)
                    .Add(p => p.ReportType, ReportType.OwnerRecertification)));

            wrapper.WaitForAssertion(() =>
            {
                Assert.Multiple(() =>
                {
                    Assert.That(modellingFilter.SelectedOwners, Has.Count.EqualTo(2));
                    Assert.That(modellingFilter.SelectedOwners[0].Name, Is.EqualTo("App One"));
                    Assert.That(wrapper.Markup, Does.Contain("ownerAddInfo-summary"));
                });
            });
        }

        [Test]
        public async Task AppRulesBranchRendersRuleFiltersAndKeepsTheLoadedOwnerSelected()
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(new ReportModellingParamSelectionTestApiConn(
            [
                new() { Id = 11, Name = "Solo Owner" }
            ]));
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig { User = { Roles = [Roles.Admin] } });

            ModellingFilter modellingFilter = new();

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<ReportModellingParamSelection>(childParameters => childParameters
                    .Add(p => p.ModellingFilter, modellingFilter)
                    .Add(p => p.ReportType, ReportType.AppRules)));

            wrapper.WaitForAssertion(() =>
            {
                Assert.Multiple(() =>
                {
                    Assert.That(modellingFilter.SelectedOwners, Has.Count.EqualTo(1));
                    Assert.That(modellingFilter.SelectedOwner.Id, Is.EqualTo(11));
                    Assert.That(wrapper.Markup, Does.Contain("appRuleSrcMatch"));
                    Assert.That(wrapper.Markup, Does.Contain("appRuleShowFull"));
                });
            });
        }

        [Test]
        public async Task RecertEventReportBranchShowsDisabledNoRecertsInput()
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(new ReportModellingParamSelectionTestApiConn(
            [
                new() { Id = 11, Name = "Solo Owner" }
            ], []));
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig { User = { Roles = [Roles.Admin] } });

            ModellingFilter modellingFilter = new();

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<ReportModellingParamSelection>(childParameters => childParameters
                    .Add(p => p.ModellingFilter, modellingFilter)
                    .Add(p => p.ReportType, ReportType.RecertEventReport)));

            wrapper.WaitForAssertion(() =>
            {
                wrapper.Find("input[placeholder=\"no_recerts\"]");
            });
        }

        [Test]
        public async Task RecertEventReportOwnerRecertSelectionUpdatesRecertAndTimeFilters()
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(new ReportModellingParamSelectionTestApiConn(
            [
                new() { Id = 11, Name = "Solo Owner" }
            ],
            [
                new() { Id = 77, ReportId = 88, RecertDate = new DateTime(2026, 1, 2) }
            ]));
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig { User = { Roles = [Roles.Admin] } });

            ModellingFilter modellingFilter = new()
            {
                SelectedOwner = new FwoOwner { Id = 11, Name = "Solo Owner" }
            };
            TimeFilter timeFilter = new();

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<ReportModellingParamSelection>(childParameters => childParameters
                    .Add(p => p.ModellingFilter, modellingFilter)
                    .Add(p => p.TimeFilter, timeFilter)
                    .Add(p => p.ReportType, ReportType.RecertEventReport)));

            wrapper.WaitForAssertion(() =>
            {
                Assert.That(wrapper.Markup.ToLowerInvariant(), Does.Contain("recertification"));
            });

            ReportModellingParamSelection component = wrapper.FindComponent<ReportModellingParamSelection>().Instance;
            InvokePrivateMethod(component, "OwnerRecertChanged", new OwnerRecertification
            {
                Id = 77,
                ReportId = 88,
                RecertDate = new DateTime(2026, 1, 2)
            });

            Assert.Multiple(() =>
            {
                Assert.That(modellingFilter.OwnerRecertId, Is.EqualTo(77));
                Assert.That(modellingFilter.ReportId, Is.EqualTo(88));
                Assert.That(timeFilter.ReportTime, Is.EqualTo(new DateTime(2026, 1, 2)));
            });
        }

        [Test]
        public async Task AUserWithoutOwnAppsKeepsNoPreselectedForeignOwner()
        {
            await using BunitContext context = CreateModellerContext([]);
            ModellingFilter modellingFilter = new() { SelectedOwner = new FwoOwner { Id = 2, Name = "foreign app" } };

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderSelection(context, modellingFilter, 2);

            // the owner dropdown may put back its empty placeholder, but never the foreign owner
            ReportModellingParamSelection selection = wrapper.FindComponent<ReportModellingParamSelection>().Instance;
            wrapper.WaitForState(() => (bool)typeof(ReportModellingParamSelection)
                .GetField("Initialized", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(selection)!, TimeSpan.FromSeconds(5));
            Assert.That(modellingFilter.SelectedOwners.Select(owner => owner.Id), Is.Empty.Or.All.EqualTo(0));
        }

        [Test]
        public async Task APreselectedForeignOwnerIsReplacedByAnOwnApp()
        {
            await using BunitContext context = CreateModellerContext([new() { Id = 1, Name = "own app" }]);
            ModellingFilter modellingFilter = new() { SelectedOwner = new FwoOwner { Id = 2, Name = "foreign app" } };

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderSelection(context, modellingFilter, 2);

            wrapper.WaitForAssertion(() => Assert.That(modellingFilter.SelectedOwners.Select(owner => owner.Id), Is.EqualTo((List<int>)[1])));
        }

        private static BunitContext CreateModellerContext(List<FwoOwner> ownApps)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(Roles.Modeller));
            context.Services.AddSingleton<ApiConnection>(new ReportModellingParamSelectionTestApiConn(ownApps));
            context.Services.AddScoped<DomEventService>();
            SimulatedUserConfig userConfig = new() { User = { Roles = [Roles.Modeller] } };
            userConfig.User.Ownerships = [.. ownApps.Select(owner => owner.Id)];
            context.Services.AddSingleton<UserConfig>(userConfig);
            return context;
        }

        private static IRenderedComponent<CascadingAuthenticationState> RenderSelection(BunitContext context, ModellingFilter modellingFilter, int? injectedAppId)
        {
            return context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<ReportModellingParamSelection>(childParameters => childParameters
                    .Add(p => p.ModellingFilter, modellingFilter)
                    .Add(p => p.InjectedAppId, injectedAppId)
                    .Add(p => p.ReportType, ReportType.Connections)));
        }

        private static object? InvokePrivateMethod(object instance, string methodName, params object?[] args)
        {
            MethodInfo? method = instance.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (method == null)
            {
                throw new MissingMethodException(instance.GetType().FullName, methodName);
            }

            return method.Invoke(instance, args);
        }
    }

    internal sealed class ReportModellingParamSelectionTestApiConn : SimulatedApiConnection
    {
        private readonly List<FwoOwner> owners;
        private readonly List<OwnerRecertification> ownerRecerts;

        public ReportModellingParamSelectionTestApiConn(List<FwoOwner>? owners = null, List<OwnerRecertification>? ownerRecerts = null)
        {
            this.owners = owners ??
            [
                new() { Id = 11, Name = "App One" },
                new() { Id = 12, Name = "App Two" }
            ];
            this.ownerRecerts = ownerRecerts ?? [];
        }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
        {
            if (typeof(QueryResponseType) == typeof(List<FwoOwner>))
            {
                return Task.FromResult((QueryResponseType)(object)owners.ToList());
            }

            if (typeof(QueryResponseType) == typeof(List<OwnerRecertification>))
            {
                return Task.FromResult((QueryResponseType)(object)ownerRecerts.ToList());
            }

            throw new NotImplementedException();
        }
    }
}
