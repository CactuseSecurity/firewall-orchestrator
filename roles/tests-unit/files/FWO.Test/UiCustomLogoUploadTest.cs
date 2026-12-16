using System.Reflection;
using System.Security.Claims;
using System.Text;
using Bunit;
using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Middleware.Client;
using FWO.Services.EventMediator.Interfaces;
using FWO.Test.Mocks;
using FWO.Ui.Shared;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiCustomLogoUploadTest
    {
        [TestCase(null, false)]
        [TestCase("existing-logo", true)]
        public async Task InitialLogoIsDisplayedWhenConfigured(string? logo, bool expectedImage)
        {
            await using BunitContext context = CreateContext(logo, Roles.Admin, out _);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, Roles.Admin, ".png");

            Assert.Multiple(() =>
            {
                Assert.That(wrapper.FindAll("img"), Has.Count.EqualTo(expectedImage ? 1 : 0));
                Assert.That(wrapper.Find("#fileUpload").GetAttribute("accept"), Is.EqualTo(".png"));
            });
            if (expectedImage)
            {
                Assert.That(wrapper.Find("img").GetAttribute("src"), Does.Contain("existing-logo"));
            }
        }

        [Test]
        public async Task UnauthorizedUserSeesDisabledUploadButton()
        {
            await using BunitContext context = CreateContext(null, Roles.Auditor, out _);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, Roles.Admin, ".png");

            Assert.Multiple(() =>
            {
                Assert.That(wrapper.FindAll("#fileUpload"), Is.Empty);
                Assert.That(wrapper.FindAll("button[disabled]"), Has.Count.EqualTo(1));
            });
        }

        [TestCase(null, ".png", typeof(UnauthorizedAccessException))]
        [TestCase(Roles.Admin, "", typeof(InvalidOperationException))]
        public async Task EmptyRequiredParameterIsRejected(string? roles, string formats, Type exceptionType)
        {
            await using BunitContext context = CreateContext(null, Roles.Admin, out _);

            Assert.That(() => RenderComponent(context, roles, formats), Throws.TypeOf(exceptionType));
        }

        [Test]
        public async Task UnsupportedFileKeepsExistingLogoAndDoesNotShowSuccess()
        {
            await using BunitContext context = CreateContext("old-logo", Roles.Admin, out RecordingLogoMediator mediator);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, Roles.Admin, ".png");
            wrapper.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>()
                .UploadFiles(InputFileContent.CreateFromText("new-logo", "logo.txt"));
            wrapper.WaitForAssertion(() => Assert.That(mediator.PublishedNames, Has.Count.EqualTo(1)));

            Assert.Multiple(() =>
            {
                Assert.That(wrapper.Find("img").GetAttribute("src"), Does.Contain("old-logo"));
                Assert.That(wrapper.FindAll("label.btn-success"), Is.Empty);
                Assert.That(mediator.PublishedNames, Is.EqualTo((List<string>)[nameof(FileUploadService.ReadFileToBytes)]));
            });
        }

        [Test]
        public async Task SuccessfulUploadDisplaysBase64LogoAndSuccessButton()
        {
            await using BunitContext context = CreateContext(null, Roles.Admin, out RecordingLogoMediator mediator);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, Roles.Admin, ".png");
            wrapper.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>()
                .UploadFiles(InputFileContent.CreateFromText("new-logo", "logo.png"));
            wrapper.WaitForAssertion(() => Assert.That(wrapper.FindAll("img"), Has.Count.EqualTo(1)));
            string expectedBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("new-logo"));

            Assert.Multiple(() =>
            {
                Assert.That(wrapper.Find("img").GetAttribute("src"), Does.Contain(expectedBase64));
                Assert.That(wrapper.FindAll("label.btn-success"), Has.Count.EqualTo(1));
                Assert.That(mediator.PublishedNames, Is.EqualTo((List<string>)[
                    nameof(FileUploadService.ReadFileToBytes), nameof(FileUploadService.ImportCustomLogo)
                ]));
            });
        }

        [Test]
        public async Task NullUploadEventDoesNotPublishOrChangeLogo()
        {
            await using BunitContext context = CreateContext("old-logo", Roles.Admin, out RecordingLogoMediator mediator);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, Roles.Admin, ".png");
            CustomLogoUpload component = wrapper.FindComponent<CustomLogoUpload>().Instance;
            MethodInfo method = typeof(CustomLogoUpload).GetMethod("UploadCustomLogo", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(CustomLogoUpload), "UploadCustomLogo");

            await (Task)method.Invoke(component, [null])!;

            Assert.Multiple(() =>
            {
                Assert.That(mediator.PublishedNames, Is.Empty);
                Assert.That(wrapper.Find("img").GetAttribute("src"), Does.Contain("old-logo"));
            });
        }

        [Test]
        public async Task DisposeUnsubscribesBothUploadEvents()
        {
            await using BunitContext context = CreateContext(null, Roles.Admin, out RecordingLogoMediator mediator);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, Roles.Admin, ".png");

            wrapper.FindComponent<CustomLogoUpload>().Instance.Dispose();

            Assert.That(mediator.UnsubscribedNames, Is.EqualTo((List<string>)[
                nameof(FileUploadService.ReadFileToBytes), nameof(FileUploadService.ImportCustomLogo)
            ]));
        }

        private static BunitContext CreateContext(string? logo, string role, out RecordingLogoMediator mediator)
        {
            BunitContext context = new();
            mediator = new RecordingLogoMediator();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new LogoAuthStateProvider(role));
            SimulatedUserConfig userConfig = new()
            {
                ModNamingConvention = "{}",
                ModAppServerTypes = "[]"
            };
            userConfig.User.Roles = [role];
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig { CustomLogoData = logo ?? "" });
            context.Services.AddSingleton<IEventMediator>(mediator);
            context.Services.AddSingleton<ApiConnection>(new SimulatedApiConnection());
            context.Services.AddSingleton<MiddlewareClient>(new MiddlewareClient("http://localhost/"));
            return context;
        }

        private static IRenderedComponent<CascadingAuthenticationState> RenderComponent(BunitContext context, string? roles, string formats)
        {
            return context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<CustomLogoUpload>(child => child
                    .Add(p => p.AuthorizedRoles, roles)
                    .Add(p => p.SupportedFileFormats, formats)));
        }

        private sealed class LogoAuthStateProvider(string role) : AuthenticationStateProvider
        {
            public override Task<AuthenticationState> GetAuthenticationStateAsync()
            {
                ClaimsIdentity identity = new([new Claim(ClaimTypes.Role, role)], "Test");
                return Task.FromResult(new AuthenticationState(new ClaimsPrincipal(identity)));
            }
        }

        private sealed class RecordingLogoMediator : IEventMediator
        {
            public List<string> PublishedNames { get; } = [];
            public List<string> UnsubscribedNames { get; } = [];

            public void Subscribe<TEvent>(string name, Action<TEvent> handler) where TEvent : class, IEvent { }
            public void Publish<TEvent>(string name, TEvent @event) where TEvent : class, IEvent => PublishedNames.Add(name);
            public bool Unsubscribe<TEvent>(string name) where TEvent : class, IEvent
            {
                UnsubscribedNames.Add(name);
                return true;
            }
        }
    }
}
