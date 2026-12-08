using System.Security.Claims;
using System.Net;
using System.Text.Json;
using Bunit;
using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Middleware.Client;
using FWO.Services.EventMediator.Interfaces;
using FWO.Test.Mocks;
using FWO.Ui.Data;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiImportFileUploadTest
    {
        [TestCase(null, ".csv", typeof(UnauthorizedAccessException))]
        [TestCase(Roles.Admin, "", typeof(InvalidOperationException))]
        public async Task RequiredParametersAreValidated(string? roles, string formats, Type exceptionType)
        {
            await using BunitContext context = CreateContext(Roles.Admin, out _, out _);

            Assert.That(() => Render(context, roles, formats, FileUploadCase.Undefined), Throws.TypeOf(exceptionType));
        }

        [Test]
        public async Task AuthorizedUserCanSelectFileAndUnauthorizedUserCannot()
        {
            await using BunitContext allowedContext = CreateContext(Roles.Admin, out _, out _);
            IRenderedComponent<CascadingAuthenticationState> allowed = Render(allowedContext, Roles.Admin, ".csv", FileUploadCase.Undefined);
            Assert.Multiple(() =>
            {
                Assert.That(allowed.Find("#fileUpload").GetAttribute("accept"), Is.EqualTo(".csv"));
                Assert.That(allowed.Find("button.mt-2").HasAttribute("disabled"), Is.True);
            });

            allowed.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("data", "input.csv"));
            Assert.Multiple(() =>
            {
                Assert.That(allowed.Markup, Does.Contain("input.csv"));
                Assert.That(allowed.Find("button.mt-2").HasAttribute("disabled"), Is.False);
            });

            await using BunitContext deniedContext = CreateContext(Roles.Auditor, out _, out _);
            IRenderedComponent<CascadingAuthenticationState> denied = Render(deniedContext, Roles.Admin, ".csv", FileUploadCase.Undefined);
            Assert.Multiple(() =>
            {
                Assert.That(denied.FindAll("#fileUpload"), Is.Empty);
                Assert.That(denied.FindAll("button[disabled]"), Has.Count.EqualTo(2));
            });
        }

        [Test]
        public async Task ImportIgnoresMissingSelectionAndReadsFileOutsideAcceptFilter()
        {
            await using BunitContext context = CreateContext(Roles.Admin, out RecordingEventMediator mediator, out _);
            IRenderedComponent<CascadingAuthenticationState> component = Render(context, Roles.Admin, ".csv", FileUploadCase.Undefined);
            IRenderedComponent<ImportFileUpload> upload = component.FindComponent<ImportFileUpload>();

            await InvokeImport(upload);
            Assert.That(mediator.PublishedEvents, Is.Empty);

            component.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("data", "input.txt"));
            component.Find("button.mt-2").Click();
            component.WaitForAssertion(() => Assert.That(mediator.PublishedEvents, Has.Count.EqualTo(1)));
            Assert.Multiple(() =>
            {
                Assert.That(mediator.PublishedEvents[0].Name, Is.EqualTo(nameof(FileUploadService.ReadFileToBytes)));
                Assert.That(component.Find("button.mt-2").HasAttribute("disabled"), Is.False);
            });
        }

        [Test]
        public async Task LoadingStateDisablesImportAndShowsProgress()
        {
            await using BunitContext context = CreateContext(Roles.Admin, out _, out _);
            IRenderedComponent<CascadingAuthenticationState> wrapper = Render(context, Roles.Admin, ".csv", FileUploadCase.Undefined);
            IRenderedComponent<ImportFileUpload> component = wrapper.FindComponent<ImportFileUpload>();
            System.Reflection.PropertyInfo loadingProperty = typeof(ImportFileUpload).GetProperty("Loading",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?? throw new MissingMemberException(nameof(ImportFileUpload), "Loading");

            loadingProperty.SetValue(component.Instance, true);
            component.Render();

            Assert.Multiple(() =>
            {
                Assert.That(component.FindComponents<Loading>(), Has.Count.EqualTo(1));
                Assert.That(component.Find("button.mt-2").HasAttribute("disabled"), Is.True);
            });
        }

        [TestCase(FileUploadCase.Undefined, 1)]
        [TestCase(FileUploadCase.ImportAppServerFromCSV, 2)]
        [TestCase(FileUploadCase.ImportMatrix, 2)]
        public async Task ImportDispatchesSelectedUploadCase(FileUploadCase uploadCase, int expectedEvents)
        {
            await using BunitContext context = CreateContext(Roles.Admin, out RecordingEventMediator mediator, out TestMiddlewareClient middleware);
            middleware.UseHandler(new SingleResponseHandler(HttpStatusCode.OK, JsonSerializer.Serialize("Ok: imported")));
            IRenderedComponent<CascadingAuthenticationState> component = Render(context, Roles.Admin, ".csv", uploadCase);
            string content = uploadCase == FileUploadCase.ImportAppServerFromCSV ? "broken" : "matrix-data";

            component.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText(content, "input.csv"));
            component.Find("button.mt-2").Click();
            component.WaitForAssertion(() => Assert.That(mediator.PublishedEvents, Has.Count.EqualTo(expectedEvents)));

            Assert.That(mediator.PublishedEvents[0].Name, Is.EqualTo(nameof(FileUploadService.ReadFileToBytes)));
            if (uploadCase == FileUploadCase.ImportAppServerFromCSV)
                Assert.That(mediator.PublishedEvents[1].Name, Is.EqualTo(nameof(FileUploadService.ImportAppServersFromCSV)));
            if (uploadCase == FileUploadCase.ImportMatrix)
                Assert.That(mediator.PublishedEvents[1].Name, Is.EqualTo(nameof(FileUploadService.ImportMatrix)));
        }

        private static BunitContext CreateContext(string role, out RecordingEventMediator mediator, out TestMiddlewareClient middleware)
        {
            BunitContext context = new();
            mediator = new RecordingEventMediator();
            middleware = new TestMiddlewareClient();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new UploadAuthStateProvider(role));
            SimulatedUserConfig userConfig = new() { ModNamingConvention = "{}", ModAppServerTypes = "[]" };
            userConfig.User.Roles = [role];
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<ApiConnection>(new SimulatedApiConnection());
            context.Services.AddSingleton<MiddlewareClient>(middleware);
            context.Services.AddSingleton<IEventMediator>(mediator);
            return context;
        }

        private static IRenderedComponent<CascadingAuthenticationState> Render(
            BunitContext context, string? roles, string formats, FileUploadCase uploadCase)
        {
            return context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<ImportFileUpload>(child => child
                    .Add(p => p.AuthorizedRoles, roles)
                    .Add(p => p.SupportedFileFormats, formats)
                    .Add(p => p.UploadCase, uploadCase)));
        }

        private static async Task InvokeImport(IRenderedComponent<ImportFileUpload> component)
        {
            System.Reflection.MethodInfo method = typeof(ImportFileUpload).GetMethod("Import", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(ImportFileUpload), "Import");
            await component.InvokeAsync(async () => await (Task)method.Invoke(component.Instance, null)!);
        }

        private sealed class UploadAuthStateProvider(string role) : AuthenticationStateProvider
        {
            public override Task<AuthenticationState> GetAuthenticationStateAsync()
            {
                ClaimsIdentity identity = new([new Claim(ClaimTypes.Role, role)], "Test");
                return Task.FromResult(new AuthenticationState(new ClaimsPrincipal(identity)));
            }
        }
    }
}
