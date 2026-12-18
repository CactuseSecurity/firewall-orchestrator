using AngleSharp.Dom;
using Bunit;
using FWO.Ai.Client;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Config.File;
using FWO.Data;
using FWO.Data.Ai;
using FWO.Data.Middleware;
using FWO.Encryption;
using FWO.Middleware.Client;
using FWO.Middleware.Server;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.IdentityModel.Tokens;
using NSubstitute;
using NUnit.Framework;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Security.Authentication;
using System.Security.Cryptography;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    internal class UiSettingsCredentialsTest
    {
        private const string kSettingsLevel = "Global";
        private const int kAiCredentialId = 3;
        private const string kHarnessReason = "The secret of the credential 3 of the AI provider could not be decrypted.";
        private static readonly List<int> kRemainingCredentialIds = [1, 3];
        [Test]
        public async Task OnInitializedAsync_LoadsCredentialsAndShowsCleanupButtonForAdmin()
        {
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin);
            RecordingCredentialsApiConnection apiConnection = setup.ApiConnection;
            SettingsCredentials component = setup.Component;

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Has.Count.EqualTo(1));
                Assert.That(apiConnection.Queries[0], Is.EqualTo(DeviceQueries.getCredentialsWithoutSecrets));
                Assert.That(GetMember<List<Credential>>(component, "credentials").Select(credential => credential.Secret), Is.All.Empty);
                Assert.That(GetMember<List<Credential>>(component, "credentials"), Has.Count.EqualTo(3));
                Assert.That(GetMember<List<Credential>>(component, "sampleCredentials"), Has.Count.EqualTo(2));
                Assert.That(GetMember<bool>(component, "showCleanupButton"), Is.True);
            });
        }

        [Test]
        public async Task Refresh_LoadsCredentialsWithoutSecretsForAuditor()
        {
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Auditor);
            RecordingCredentialsApiConnection apiConnection = setup.ApiConnection;
            SettingsCredentials component = setup.Component;

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Has.Count.EqualTo(1));
                Assert.That(apiConnection.Queries[0], Is.EqualTo(DeviceQueries.getCredentialsWithoutSecrets));
                Assert.That(GetMember<List<Credential>>(component, "credentials")[0].Secret, Is.Empty);
            });
        }

        [Test]
        public async Task Refresh_LoadsCredentialsWhenTokenStoreIsEmpty()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            TokenService revokedTokenStore = new(new MockMiddlewareClient(), new MockProtectedSessionStorage());
            await revokedTokenStore.RevokeTokens();

            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin, messages, revokedTokenStore);

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(setup.ApiConnection.Queries, Is.EqualTo(new List<string> { DeviceQueries.getCredentialsWithoutSecrets }));
                Assert.That(GetMember<List<Credential>>(setup.Component, "credentials"), Has.Count.EqualTo(3));
            });
        }

        [Test]
        public async Task Refresh_LoadsCredentialsWithoutSecretsWhenStoredAccessTokenIsExpired()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            TokenService staleTokenStore = new(new MockMiddlewareClient(), new MockProtectedSessionStorage());
            await staleTokenStore.SetTokenPair(new TokenPair
            {
                AccessToken = "expired-access-token",
                RefreshToken = "",
                AccessTokenExpires = DateTime.UtcNow.AddHours(-1),
                RefreshTokenExpires = DateTime.UtcNow.AddHours(-1)
            });

            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Auditor, messages, staleTokenStore);

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.Empty);
                Assert.That(setup.ApiConnection.Queries, Is.EqualTo(new List<string> { DeviceQueries.getCredentialsWithoutSecrets }));
            });
        }

        [Test]
        public async Task RequestDelete_ShowsGuardWhenCredentialIsUsed()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin, messages);
            RecordingCredentialsApiConnection apiConnection = setup.ApiConnection;
            SettingsCredentials component = setup.Component;
            Credential credential = GetMember<List<Credential>>(component, "credentials")[0];
            apiConnection.ManagementsUsingCred[credential.Id] = [new Management { Id = 5, Name = "mgmt-a" }, new Management { Id = 6, Name = "mgmt-b" }];

            await setup.Rendered.InvokeAsync(() => InvokePrivateTask(component, "RequestDelete", credential));

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Delete credential"));
                Assert.That(messages[0].Message, Is.EqualTo($"Credential is used by managements ({credential.Name}: mgmt-a, mgmt-b)"));
                Assert.That(GetMember<bool>(component, "DeleteMode"), Is.False);
                Assert.That(apiConnection.Queries, Does.Not.Contain(DeviceQueries.deleteCredential));
            });
        }

        [Test]
        public async Task RequestDelete_ShowsGuardWhenCredentialIsUsedByTicketSystem()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin, messages);
            RecordingCredentialsApiConnection apiConnection = setup.ApiConnection;
            SettingsCredentials component = setup.Component;
            Credential credential = GetMember<List<Credential>>(component, "credentials")[0];
            apiConnection.ManagementsUsingCred[credential.Id] = [new Management { Id = 5, Name = "mgmt-a" }];
            apiConnection.LevelsUsingCred[credential.Id] = [kSettingsLevel];

            await setup.Rendered.InvokeAsync(() => InvokePrivateTask(component, "RequestDelete", credential));

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Message, Is.EqualTo($"Credential is used by managements ({credential.Name}: mgmt-a) " +
                    $"Credential is used by external ticket systems ({credential.Name}: {kSettingsLevel})"));
                Assert.That(GetMember<bool>(component, "DeleteMode"), Is.False);
                Assert.That(apiConnection.Queries, Does.Not.Contain(DeviceQueries.deleteCredential));
            });
        }

        [Test]
        public async Task RemoveSampleData_KeepsDemoCredentialsStillUsedByTicketSystems()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin, messages);
            RecordingCredentialsApiConnection apiConnection = setup.ApiConnection;
            SettingsCredentials component = setup.Component;
            apiConnection.LevelsUsingCred[1] = [kSettingsLevel];

            InvokePrivateVoid(component, "RequestRemoveSampleData");
            await setup.Rendered.InvokeAsync(() => InvokePrivateTask(component, "RemoveSampleData"));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.deleteCredential), Is.EqualTo(1));
                Assert.That(GetMember<List<Credential>>(component, "credentials").Select(credential => credential.Id),
                    Is.EquivalentTo(kRemainingCredentialIds));
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Message, Is.EqualTo($"Credential is used by external ticket systems (cred-one_demo: {kSettingsLevel})"));
            });
        }

        [Test]
        public async Task RequestDelete_AllowsDeleteWhenCredentialIsUnused()
        {
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin);
            RecordingCredentialsApiConnection apiConnection = setup.ApiConnection;
            SettingsCredentials component = setup.Component;
            Credential credential = GetMember<List<Credential>>(component, "credentials")[0];

            await setup.Rendered.InvokeAsync(() => InvokePrivateTask(component, "RequestDelete", credential));

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<bool>(component, "DeleteMode"), Is.True);
                Assert.That(GetMember<string>(component, "deleteMessage"), Does.Contain(credential.Name));
            });
        }

        [Test]
        public async Task Delete_RemovesCredentialWhenConfirmed()
        {
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin);
            RecordingCredentialsApiConnection apiConnection = setup.ApiConnection;
            apiConnection.DeleteCredentialResult = new ReturnId { DeletedId = 1 };
            SettingsCredentials component = setup.Component;
            Credential credential = GetMember<List<Credential>>(component, "credentials")[0];
            SetMember(component, "actCredential", credential);
            SetMember(component, "DeleteMode", true);

            await setup.Rendered.InvokeAsync(() => InvokePrivateTask(component, "Delete"));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.deleteCredential), Is.EqualTo(1));
                Assert.That(GetMember<List<Credential>>(component, "credentials"), Has.Count.EqualTo(2));
                Assert.That(GetMember<bool>(component, "DeleteMode"), Is.False);
                Assert.That(GetMember<bool>(component, "workInProgress"), Is.False);
            });
        }

        [Test]
        public async Task RemoveSampleData_RemovesDemoCredentials()
        {
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin);
            RecordingCredentialsApiConnection apiConnection = setup.ApiConnection;
            SettingsCredentials component = setup.Component;

            InvokePrivateVoid(component, "RequestRemoveSampleData");
            await setup.Rendered.InvokeAsync(() => InvokePrivateTask(component, "RemoveSampleData"));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.deleteCredential), Is.EqualTo(2));
                Assert.That(GetMember<List<Credential>>(component, "credentials"), Has.Count.EqualTo(1));
                Assert.That(GetMember<bool>(component, "CleanupMode"), Is.False);
                Assert.That(GetMember<bool>(component, "showCleanupButton"), Is.False);
            });
        }

        [Test]
        public async Task RemoveSampleData_KeepsDemoCredentialsStillUsedByManagements()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin, messages);
            RecordingCredentialsApiConnection apiConnection = setup.ApiConnection;
            SettingsCredentials component = setup.Component;
            apiConnection.ManagementsUsingCred[1] = [new Management { Id = 5, Name = "mgmt-a_demo" }];

            InvokePrivateVoid(component, "RequestRemoveSampleData");
            await setup.Rendered.InvokeAsync(() => InvokePrivateTask(component, "RemoveSampleData"));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries.Count(query => query == DeviceQueries.deleteCredential), Is.EqualTo(1));
                Assert.That(GetMember<List<Credential>>(component, "credentials").Select(credential => credential.Id),
                    Is.EquivalentTo(kRemainingCredentialIds));
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Remove sample data"));
                Assert.That(messages[0].Message, Does.Contain("mgmt-a_demo"));
                Assert.That(GetMember<bool>(component, "showCleanupButton"), Is.True);
            });
        }

        /// <summary>
        /// An empty name, also one that is empty after sanitizing, is reported specifically and nothing is saved.
        /// </summary>
        [TestCase("")]
        [TestCase("   ")]
        public async Task Save_ShowsEmptyNameMessageWhenNameMissing(string name)
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin, messages);
            RecordingCredentialsApiConnection apiConnection = setup.ApiConnection;
            SettingsCredentials component = setup.Component;
            InvokePrivateVoid(component, "Add");
            SetMember(component, "actCredential", new Credential
            {
                Name = name,
                ImportUser = "import-user",
                Secret = "",
                IsKeyPair = false
            });

            await component.Save();

            UserConfig userConfig = GetMember<UserConfig>(component, "userConfig");
            Assert.Multiple(() =>
            {
                Assert.That(messages.Any(message => message.Message == userConfig.GetText("U0001")), Is.False);
                Assert.That(messages.Any(message =>
                    message.Title == "Save credential" &&
                    message.Message == userConfig.GetText("E5131") &&
                    message.IsError), Is.True);
                Assert.That(apiConnection.Queries.Any(query => query == DeviceQueries.newCredential || query == DeviceQueries.updateCredential), Is.False);
            });
        }

        /// <summary>
        /// A missing username is reported as missing mandatory field and nothing is saved.
        /// </summary>
        [Test]
        public async Task Save_ShowsValidationWhenRequiredFieldsMissing()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin, messages);
            RecordingCredentialsApiConnection apiConnection = setup.ApiConnection;
            SettingsCredentials component = setup.Component;
            InvokePrivateVoid(component, "Add");
            SetMember(component, "actCredential", new Credential
            {
                Name = "cred-name",
                ImportUser = "",
                Secret = "",
                IsKeyPair = false
            });

            await component.Save();

            Assert.Multiple(() =>
            {
                Assert.That(messages.Any(message =>
                    message.Title == "Save credential" &&
                    message.Message == GetMember<UserConfig>(component, "userConfig").GetText("E5102") &&
                    message.IsError), Is.True);
                Assert.That(apiConnection.Queries.Any(query => query == DeviceQueries.newCredential || query == DeviceQueries.updateCredential), Is.False);
            });
        }

        /// <summary>
        /// Additional credentials may be cleared and cannot reference the edited credential or an SSH key pair.
        /// </summary>
        [Test]
        public async Task Edit_ShowsAdditionalCredentialChoices()
        {
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin);

            setup.Rendered.FindAll("button").First(button => button.TextContent.Trim() == "Edit").Click();

            Dropdown<int?> additionalCredentialDropdown = setup.Rendered.FindComponent<Dropdown<int?>>().Instance;
            List<int?> expectedCredentialIds = [3];
            Assert.Multiple(() =>
            {
                Assert.That(additionalCredentialDropdown.NoneSelectedText, Is.EqualTo("None"));
                Assert.That(additionalCredentialDropdown.Elements, Is.EquivalentTo(expectedCredentialIds));
                Assert.That(setup.Rendered.Find("label[for='dropdown-input-additionalCredential']"), Is.Not.Null);
                Assert.That(setup.Rendered.Find("#dropdown-input-additionalCredential"), Is.Not.Null);
            });
            setup.Rendered.FindComponent<Dropdown<int?>>().Find("input").Focus();
            Assert.That(setup.Rendered.FindAll("button.dropdown-item").Select(item => item.TextContent.Trim()),
                Does.Contain("cred-three"));
            Assert.That(additionalCredentialDropdown.ElementToString(99), Is.Empty);
        }

        /// <summary>
        /// Saving persists only the additional credential reference and encrypts the normal secret.
        /// </summary>
        [TestCase(true, 3)]
        [TestCase(false, 3)]
        [TestCase(false, null)]
        public async Task Save_PersistsAdditionalCredentialReference(bool addMode, int? additionalCredentialId)
        {
            string keyFile = Path.GetTempFileName();
            string? originalKeyFile = Environment.GetEnvironmentVariable("FWO_MAIN_KEY_FILE");
            const string kMainKey = "0123456789abcdef0123456789abcdef";
            try
            {
                File.WriteAllText(keyFile, kMainKey);
                Environment.SetEnvironmentVariable("FWO_MAIN_KEY_FILE", keyFile);
                await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin);
                SetMember(setup.Component, "AddMode", addMode);
                SetMember(setup.Component, "actCredential", new Credential
                {
                    Id = 1,
                    Name = "parent",
                    ImportUser = "user",
                    Secret = "password",
                    AdditionalCredentialId = additionalCredentialId
                });

                await setup.Rendered.InvokeAsync(setup.Component.Save);

                Dictionary<string, object?> variables = addMode ? setup.ApiConnection.LastNewCredentialVariables : setup.ApiConnection.LastUpdateCredentialVariables;
                Assert.Multiple(() =>
                {
                    Assert.That(variables["additionalCredentialId"], Is.EqualTo(additionalCredentialId));
                    Assert.That(variables.ContainsKey("cloudClientSecret"), Is.False);
                    Assert.That(FWO.Encryption.AesEnc.Decrypt((string)variables["secret"]!, kMainKey), Is.EqualTo("password"));
                });
            }
            finally
            {
                Environment.SetEnvironmentVariable("FWO_MAIN_KEY_FILE", originalKeyFile);
                File.Delete(keyFile);
            }
        }

        /// <summary>
        /// The deletion guard names credentials that still reference the selected credential.
        /// </summary>
        [Test]
        public async Task RequestDelete_ShowsAdditionalCredentialUsage()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingCredentialsApiConnection apiConnection = CreateApiConnection();
            apiConnection.Credentials[2].AdditionalCredentialId = 1;
            await using RenderSetup setup = await CreateRenderedSetup(apiConnection, Roles.Admin, messages);
            Credential credential = GetMember<List<Credential>>(setup.Component, "credentials")[0];

            await setup.Rendered.InvokeAsync(() => InvokePrivateTask(setup.Component, "RequestDelete", credential));

            Assert.Multiple(() =>
            {
                Assert.That(messages.Single().Message, Does.Contain("Credential is used by other credentials").And.Contain("cred-three"));
                Assert.That(GetMember<bool>(setup.Component, "DeleteMode"), Is.False);
            });
        }

        [Test]
        public async Task Clone_KeyPairCredential_ShowsKeysAndSavesSanitizedCopy()
        {
            // saving encrypts the private key, which needs a main key the build host does not have
            using TestMainKeyScope mainKeyScope = new("0123456789abcdef0123456789abcdef");
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin, messages);
            UserConfig userConfig = setup.Context.Services.GetRequiredService<UserConfig>();

            await setup.Rendered.InvokeAsync(() => FindRowButton(setup, "cred-two_demo", userConfig.GetText("clone")).Click());
            List<string> keyTextareas = [.. setup.Rendered.FindAll(".modal-body textarea").Select(textarea => textarea.GetAttribute("value") ?? textarea.TextContent)];
            await setup.Rendered.InvokeAsync(() => setup.Rendered.Find("#credentialName").Change("  cred-two copy  "));
            await setup.Rendered.InvokeAsync(() => FindFooterButton(setup, userConfig.GetText("save")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(keyTextareas, Is.EqualTo(new List<string> { "", "public-two" }));
                Assert.That(setup.ApiConnection.Queries, Does.Contain(DeviceQueries.getCredentialById));
                Assert.That(AesEnc.TryDecrypt((string)setup.ApiConnection.LastNewCredentialVariables["secret"]!), Is.EqualTo("secret-two"));
                Assert.That(setup.ApiConnection.LastNewCredentialVariables["credential_name"], Is.EqualTo("cred-two copy"));
                Assert.That(setup.ApiConnection.LastNewCredentialVariables["isKeyPair"], Is.EqualTo(true));
                Assert.That(setup.ApiConnection.LastNewCredentialVariables["sshPublicKey"], Is.EqualTo("public-two"));
                Assert.That(messages.Select(message => message.Message), Is.EqualTo(new List<string> { userConfig.GetText("U0001") }));
                Assert.That(setup.Rendered.FindAll(".modal-body"), Is.Empty);
                Assert.That(GetMember<List<Credential>>(setup.Component, "credentials").Select(credential => credential.Id), Does.Contain(10));
            });
        }

        [Test]
        public async Task Edit_WithoutNewSecretKeepsStoredSecret()
        {
            using TestMainKeyScope mainKeyScope = new("0123456789abcdef0123456789abcdef");
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin);
            UserConfig userConfig = setup.Context.Services.GetRequiredService<UserConfig>();
            await setup.Rendered.InvokeAsync(() => FindRowButton(setup, "cred-three", userConfig.GetText("edit")).Click());
            string passwordValue = setup.Rendered.Find(".modal-body input[type='password']").GetAttribute("value") ?? "";
            string placeholder = setup.Rendered.Find(".modal-body input[type='password']").GetAttribute("placeholder") ?? "";

            await setup.Rendered.InvokeAsync(() => FindFooterButton(setup, userConfig.GetText("save")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(passwordValue, Is.Empty);
                Assert.That(placeholder, Is.EqualTo(userConfig.GetText("pwd_unchanged")));
                Assert.That(setup.ApiConnection.Queries, Does.Contain(DeviceQueries.getCredentialById));
                Assert.That(AesEnc.TryDecrypt((string)setup.ApiConnection.LastUpdateCredentialVariables["secret"]!), Is.EqualTo("secret-three"));
            });
        }

        [Test]
        public async Task Edit_SwitchingTypeWithoutNewSecretIsRefused()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin, messages);
            UserConfig userConfig = setup.Context.Services.GetRequiredService<UserConfig>();
            await setup.Rendered.InvokeAsync(() => FindRowButton(setup, "cred-three", userConfig.GetText("edit")).Click());
            Credential editedCredential = GetMember<Credential>(setup.Component, "actCredential");
            editedCredential.IsKeyPair = true;
            editedCredential.PublicKey = "public-three";

            await setup.Component.Save();

            Assert.Multiple(() =>
            {
                Assert.That(messages.Any(message => message.Message == userConfig.GetText("E5102") && message.IsError), Is.True);
                Assert.That(setup.ApiConnection.Queries, Has.None.EqualTo(DeviceQueries.updateCredential));
            });
        }

        [Test]
        public async Task Edit_SwitchingToKeyPairClearsSecretAndCancelClosesPopup()
        {
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin);
            UserConfig userConfig = setup.Context.Services.GetRequiredService<UserConfig>();
            await setup.Rendered.InvokeAsync(() => FindRowButton(setup, "cred-three", userConfig.GetText("edit")).Click());
            int passwordInputs = setup.Rendered.FindAll(".modal-body input[type='password']").Count;

            await setup.Rendered.InvokeAsync(() => setup.Rendered.Find("#credentialIsKeyPair").Input(true));
            await setup.Rendered.InvokeAsync(() => setup.Rendered.Find("#credentialIsKeyPair").Change(true));
            Credential editedCredential = GetMember<Credential>(setup.Component, "actCredential");
            int keyTextareas = setup.Rendered.FindAll(".modal-body textarea").Count;
            await setup.Rendered.InvokeAsync(() => FindFooterButton(setup, userConfig.GetText("cancel")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(passwordInputs, Is.EqualTo(1));
                Assert.That(editedCredential.Secret, Is.Empty);
                Assert.That(keyTextareas, Is.EqualTo(2));
                Assert.That(setup.Rendered.FindAll(".modal-body"), Is.Empty);
                Assert.That(GetMember<bool>(setup.Component, "AddMode"), Is.False);
                Assert.That(setup.ApiConnection.Queries, Has.None.EqualTo(DeviceQueries.updateCredential));
            });
        }

        [Test]
        public async Task Edit_CloseIconClosesPopup()
        {
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin);
            UserConfig userConfig = setup.Context.Services.GetRequiredService<UserConfig>();
            await setup.Rendered.InvokeAsync(() => FindRowButton(setup, "cred-three", userConfig.GetText("edit")).Click());

            await setup.Rendered.InvokeAsync(() => setup.Rendered.Find(".popup-close").Click());

            Assert.That(setup.Rendered.FindAll(".modal-body"), Is.Empty);
        }

        [Test]
        public async Task Auditor_SeesDisabledSaveInEditPopup()
        {
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Auditor);
            UserConfig userConfig = setup.Context.Services.GetRequiredService<UserConfig>();

            await setup.Rendered.InvokeAsync(() => FindRowButton(setup, "cred-three", userConfig.GetText("edit")).Click());

            Assert.That(FindFooterButton(setup, userConfig.GetText("save")).HasAttribute("disabled"), Is.True);
        }

        [Test]
        public async Task DeleteButton_RemovesCredentialAfterConfirmation()
        {
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin);
            UserConfig userConfig = setup.Context.Services.GetRequiredService<UserConfig>();

            await setup.Rendered.InvokeAsync(() => FindRowButton(setup, "cred-three", userConfig.GetText("delete")).ClickAsync(new MouseEventArgs()));
            string confirmationText = setup.Rendered.Find(".modal-body").TextContent;
            await setup.Rendered.InvokeAsync(() => setup.Rendered.Find(".custom-modal-footer .btn-danger").ClickAsync(new MouseEventArgs()));

            Assert.Multiple(() =>
            {
                Assert.That(confirmationText, Does.Contain($"{userConfig.GetText("U5117")}cred-three?"));
                Assert.That(GetMember<List<Credential>>(setup.Component, "credentials").Select(credential => credential.Id), Is.EqualTo(new List<int> { 1, 2 }));
                Assert.That(setup.Rendered.FindAll("tbody tr").Select(row => row.QuerySelectorAll("td")[2].TextContent.Trim()), Has.None.EqualTo("cred-three"));
                Assert.That(setup.Rendered.FindAll(".modal-body"), Is.Empty);
            });
        }

        [Test]
        public async Task Delete_ReportsErrorAndKeepsCredential_WhenDeleteFails()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingCredentialsApiConnection apiConnection = CreateApiConnection();
            apiConnection.ThrowOnDelete = true;
            await using RenderSetup setup = await CreateRenderedSetup(apiConnection, Roles.Admin, messages);
            UserConfig userConfig = setup.Context.Services.GetRequiredService<UserConfig>();
            SetMember(setup.Component, "actCredential", GetMember<List<Credential>>(setup.Component, "credentials")[2]);

            await setup.Rendered.InvokeAsync(() => InvokePrivateTask(setup.Component, "Delete"));

            Assert.Multiple(() =>
            {
                Assert.That(messages.Select(message => (message.Title, message.IsError)), Is.EqualTo(new List<(string, bool)> { (userConfig.GetText("delete_credential"), true) }));
                Assert.That(messages[0].Exception, Is.TypeOf<InvalidOperationException>());
                Assert.That(GetMember<List<Credential>>(setup.Component, "credentials"), Has.Count.EqualTo(3));
                Assert.That(GetMember<bool>(setup.Component, "workInProgress"), Is.False);
            });
        }

        [Test]
        public async Task RequestDelete_ShowsAiSettingsUsage()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            await using RenderSetup setup = await CreateRenderedSetup(CreateApiConnection(), Roles.Admin, messages);
            Credential credential = GetMember<List<Credential>>(setup.Component, "credentials")[2];
            GetMember<UserConfig>(setup.Component, "userConfig").AiCredentialId = credential.Id;

            await setup.Rendered.InvokeAsync(() => InvokePrivateTask(setup.Component, "RequestDelete", credential));

            Assert.Multiple(() =>
            {
                Assert.That(messages.Single().Message, Is.EqualTo($"Credential is used by the AI settings ({credential.Name})"));
                Assert.That(messages.Single().IsError, Is.True);
                Assert.That(GetMember<bool>(setup.Component, "DeleteMode"), Is.False);
                Assert.That(setup.ApiConnection.Queries, Does.Not.Contain(DeviceQueries.deleteCredential));
            });
        }

        /// <summary>
        /// Saving the credential the AI settings reference has the AI harness read them at once, and its reason why it
        /// cannot use them is shown as warning.
        /// </summary>
        [Test]
        public async Task Save_OfCredentialOfAiSettings_HasHarnessApplyThemAndShowsResult()
        {
            using IDisposable mainKey = LdapTestSupport.UseTestMainKey();
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingCredentialsApiConnection apiConnection = CreateApiConnection();
            apiConnection.UpdateCredentialResult = new ReturnId { UpdatedId = kAiCredentialId };
            IAiSettingsRefreshClient refreshClient = CreateRefreshClient(AiSettingsApplyResult.Invalid(kHarnessReason));
            await using RenderSetup setup = await CreateRenderedSetup(apiConnection, Roles.Admin, messages, refreshClient: refreshClient);
            GetMember<UserConfig>(setup.Component, "userConfig").AiCredentialId = kAiCredentialId;
            SetMember(setup.Component, "actCredential", CreateEditedCredential(kAiCredentialId));

            await setup.Rendered.InvokeAsync(() => setup.Component.Save());

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(DeviceQueries.updateCredential));
                Assert.That(refreshClient.ReceivedCalls().Count(), Is.EqualTo(1));
                Assert.That(messages.Single().Exception, Is.Null);
                Assert.That(messages.Single().IsError, Is.True);
                Assert.That(messages.Single().Message, Does.StartWith(AiSettingsApplyService.kInvalidTextKey).And.EndWith(kHarnessReason));
                Assert.That(GetMember<bool>(setup.Component, "workInProgress"), Is.False);
            });
        }

        [Test]
        public async Task OnInitializedAsync_ReportsError_WhenCredentialsCannotBeLoaded()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingCredentialsApiConnection apiConnection = new() { ThrowOnLoad = true };

            await using RenderSetup setup = await CreateRenderedSetup(apiConnection, Roles.Admin, messages);

            UserConfig userConfig = setup.Context.Services.GetRequiredService<UserConfig>();
            Assert.Multiple(() =>
            {
                Assert.That(messages.Select(message => (message.Title, message.IsError)), Is.EqualTo(new List<(string, bool)> { (userConfig.GetText("fetch_credentials"), true) }));
                Assert.That(setup.Rendered.FindAll("tbody tr"), Is.Empty);
                Assert.That(GetMember<bool>(setup.Component, "showCleanupButton"), Is.False);
            });
        }

        private static IElement FindRowButton(RenderSetup setup, string credentialName, string buttonText)
        {
            return setup.Rendered.FindAll("tbody tr")
                .Single(row => row.QuerySelectorAll("td")[2].TextContent.Trim() == credentialName)
                .QuerySelectorAll("button")
                .Single(button => button.TextContent.Trim() == buttonText);
        }

        private static IElement FindFooterButton(RenderSetup setup, string buttonText)
        {
            return setup.Rendered.FindAll(".custom-modal-footer button").Single(button => button.TextContent.Trim() == buttonText);
        }

        /// <summary>
        /// Saving a credential the AI settings do not reference does not involve the AI harness.
        /// </summary>
        [Test]
        public async Task Save_OfOtherCredential_DoesNotAskHarness()
        {
            using IDisposable mainKey = LdapTestSupport.UseTestMainKey();
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingCredentialsApiConnection apiConnection = CreateApiConnection();
            apiConnection.UpdateCredentialResult = new ReturnId { UpdatedId = kAiCredentialId };
            IAiSettingsRefreshClient refreshClient = CreateRefreshClient(AiSettingsApplyResult.Applied);
            await using RenderSetup setup = await CreateRenderedSetup(apiConnection, Roles.Admin, messages, refreshClient: refreshClient);
            GetMember<UserConfig>(setup.Component, "userConfig").AiCredentialId = 1;
            SetMember(setup.Component, "actCredential", CreateEditedCredential(kAiCredentialId));

            await setup.Rendered.InvokeAsync(() => setup.Component.Save());

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(DeviceQueries.updateCredential));
                Assert.That(refreshClient.ReceivedCalls(), Is.Empty);
                Assert.That(messages, Is.Empty);
            });
        }

        /// <summary>
        /// Returns the credential with the given id of <see cref="CreateApiConnection"/> with a changed secret, as edited.
        /// </summary>
        private static Credential CreateEditedCredential(int credentialId)
        {
            return new Credential
            {
                Id = credentialId,
                Name = "cred-three",
                ImportUser = "import-three",
                Secret = "new-secret",
                IsKeyPair = false
            };
        }

        private static RecordingCredentialsApiConnection CreateApiConnection()
        {
            return new RecordingCredentialsApiConnection
            {
                Credentials =
                [
                    new Credential
                    {
                        Id = 1,
                        Name = "cred-one_demo",
                        ImportUser = "import-one",
                        Secret = "secret-one",
                        IsKeyPair = false
                    },
                    new Credential
                    {
                        Id = 2,
                        Name = "cred-two_demo",
                        ImportUser = "import-two",
                        Secret = "secret-two",
                        IsKeyPair = true,
                        PublicKey = "public-two"
                    },
                    new Credential
                    {
                        Id = 3,
                        Name = "cred-three",
                        ImportUser = "import-three",
                        Secret = "secret-three",
                        IsKeyPair = false
                    }
                ]
            };
        }

        private static async Task<RenderSetup> CreateRenderedSetup(
            RecordingCredentialsApiConnection apiConnection,
            string role,
            List<(Exception? Exception, string Title, string Message, bool IsError)>? messages = null,
            TokenService? tokenStore = null,
            IAiSettingsRefreshClient? refreshClient = null)
        {
            BunitContext context = new();
            try
            {
                context.JSInterop.Mode = JSRuntimeMode.Loose;
                context.Services.AddAuthorizationCore();
                context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
                context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(role));
                context.Services.AddSingleton<DomEventService>();
                context.Services.AddSingleton(typeof(IStringLocalizer<>), typeof(EmptyStringLocalizer<>));
                context.Services.AddSingleton<ApiConnection>(apiConnection);
                context.Services.AddSingleton<UserConfig>(CreateUserConfig(role));
                context.Services.AddSingleton<MiddlewareClient>(new MockMiddlewareClient());
                context.Services.AddSingleton(new AiSettingsApplyService(refreshClient ?? CreateRefreshClient(AiSettingsApplyResult.Applied),
                    Substitute.For<IAccessTokenSource>()));

                if (tokenStore != null)
                {
                    context.Services.AddSingleton(tokenStore);
                }

                IRenderedComponent<CascadingAuthenticationState> rendered = context.Render<CascadingAuthenticationState>(parameters => parameters
                    .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                        .Add(p => p.Value, (exception, title, message, isError) =>
                        {
                            messages?.Add((exception, title, message, isError));
                        })
                        .AddChildContent<SettingsCredentials>()));

                await rendered.InvokeAsync(() => Task.CompletedTask);
                rendered.WaitForAssertion(() =>
                {
                    SettingsCredentials component = rendered.FindComponent<SettingsCredentials>().Instance;
                    Assert.That(GetMember<List<Credential>>(component, "credentials"), Has.Count.EqualTo(apiConnection.Credentials.Count));
                });

                return new RenderSetup(context, rendered, rendered.FindComponent<SettingsCredentials>().Instance, apiConnection);
            }
            catch
            {
                await context.DisposeAsync();
                throw;
            }
        }

        private static SimulatedUserConfig CreateUserConfig(string role)
        {
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [role];
            return userConfig;
        }

        /// <summary>
        /// Creates a refresh client of the AI harness returning the given result.
        /// </summary>
        private static IAiSettingsRefreshClient CreateRefreshClient(AiSettingsApplyResult result)
        {
            IAiSettingsRefreshClient refreshClient = Substitute.For<IAiSettingsRefreshClient>();
            refreshClient.RefreshSettingsAsync(Arg.Any<Func<CancellationToken, Task<string?>>>(), Arg.Any<CancellationToken>()).Returns(result);
            return refreshClient;
        }

        private static void SetMember<T>(object instance, string memberName, T value)
        {
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null)
            {
                property.SetValue(instance, value);
                return;
            }

            FieldInfo? field = type.GetField(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null)
            {
                field.SetValue(instance, value);
                return;
            }

            throw new MissingMemberException(type.FullName, memberName);
        }

        private static T GetMember<T>(object instance, string memberName)
        {
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null)
            {
                return (T)property.GetValue(instance)!;
            }

            FieldInfo? field = type.GetField(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null)
            {
                return (T)field.GetValue(instance)!;
            }

            throw new MissingMemberException(type.FullName, memberName);
        }

        private static void InvokePrivateVoid(object instance, string methodName, params object?[] args)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(instance.GetType().FullName, methodName);
            _ = method.Invoke(instance, args);
        }

        private static async Task InvokePrivateTask(object instance, string methodName, params object?[] args)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(instance.GetType().FullName, methodName);
            Task task = (Task)(method.Invoke(instance, args) ?? throw new InvalidOperationException($"{methodName} returned null task."));
            await task;
        }

        private sealed class RecordingCredentialsApiConnection : SimulatedApiConnection
        {
            public List<string> Queries { get; } = [];
            public List<Credential> Credentials { get; set; } = [];
            public Dictionary<int, List<Management>> ManagementsUsingCred { get; } = [];
            public Dictionary<int, List<string>> LevelsUsingCred { get; } = [];
            public ReturnIdWrapper NewCredentialResult { get; set; } = new() { ReturnIds = [new ReturnId { NewId = 10 }] };
            public ReturnId UpdateCredentialResult { get; set; } = new() { UpdatedId = 1 };
            public ReturnId DeleteCredentialResult { get; set; } = new() { DeletedId = 1 };
            public Dictionary<string, object?> LastNewCredentialVariables { get; private set; } = [];
            public Dictionary<string, object?> LastUpdateCredentialVariables { get; private set; } = [];
            public bool ThrowOnLoad { get; init; }
            public bool ThrowOnDelete { get; set; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);

                if (ThrowOnLoad && (query == DeviceQueries.getCredentials || query == DeviceQueries.getCredentialsWithoutSecrets))
                {
                    throw new InvalidOperationException("credentials not available");
                }

                if (ThrowOnDelete && query == DeviceQueries.deleteCredential)
                {
                    throw new InvalidOperationException("credential not deleted");
                }

                if (query == DeviceQueries.getCredentials && typeof(QueryResponseType) == typeof(List<Credential>))
                {
                    return Task.FromResult((QueryResponseType)(object)Credentials.Select(item => new Credential(item)).ToList());
                }

                if (query == DeviceQueries.getCredentialsWithoutSecrets && typeof(QueryResponseType) == typeof(List<Credential>))
                {
                    List<Credential> sanitized = Credentials.Select(item => new Credential(item) { Secret = "" }).ToList();
                    return Task.FromResult((QueryResponseType)(object)sanitized);
                }

                if (query == DeviceQueries.getCredentialById && typeof(QueryResponseType) == typeof(Credential))
                {
                    PropertyInfo? idProperty = variables?.GetType().GetProperty("id");
                    int id = idProperty == null ? 0 : Convert.ToInt32(idProperty.GetValue(variables));
                    Credential? stored = Credentials.FirstOrDefault(item => item.Id == id);
                    return Task.FromResult((QueryResponseType)(object)(stored == null ? null! : new Credential(stored)));
                }

                if (query == DeviceSpecificSettingsQueries.getNodesUsingCredential && typeof(QueryResponseType) == typeof(List<DeviceSpecificConfigNodeData>))
                {
                    PropertyInfo? credentialIdProperty = variables?.GetType().GetProperty("credentialId");
                    int credentialId = credentialIdProperty == null ? 0 : Convert.ToInt32(credentialIdProperty.GetValue(variables));
                    List<DeviceSpecificConfigNodeData> nodes = [.. (LevelsUsingCred.TryGetValue(credentialId, out List<string>? levels) ? levels : [])
                        .Select(level => new DeviceSpecificConfigNodeData { DisplayName = level })];
                    return Task.FromResult((QueryResponseType)(object)nodes);
                }

                if (query == DeviceQueries.getManagementsUsingCredential && typeof(QueryResponseType) == typeof(List<Management>))
                {
                    PropertyInfo? credentialIdProperty = variables?.GetType().GetProperty("importCredentialId");
                    int credentialId = credentialIdProperty == null ? 0 : Convert.ToInt32(credentialIdProperty.GetValue(variables));
                    List<Management> managements = ManagementsUsingCred.TryGetValue(credentialId, out List<Management>? found) ? found : [];
                    return Task.FromResult((QueryResponseType)(object)managements);
                }

                if (query == DeviceQueries.deleteCredential && typeof(QueryResponseType) == typeof(ReturnId))
                {
                    PropertyInfo? idProperty = variables?.GetType().GetProperty("id");
                    int id = idProperty == null ? 0 : Convert.ToInt32(idProperty.GetValue(variables));
                    return Task.FromResult((QueryResponseType)(object)new ReturnId { DeletedId = id == 0 ? DeleteCredentialResult.DeletedId : id });
                }

                if (query == DeviceQueries.newCredential && typeof(QueryResponseType) == typeof(ReturnIdWrapper))
                {
                    LastNewCredentialVariables = ExtractVariables(variables);
                    return Task.FromResult((QueryResponseType)(object)NewCredentialResult);
                }

                if (query == DeviceQueries.updateCredential && typeof(QueryResponseType) == typeof(ReturnId))
                {
                    LastUpdateCredentialVariables = ExtractVariables(variables);
                    return Task.FromResult((QueryResponseType)(object)UpdateCredentialResult);
                }

                throw new InvalidOperationException($"Unexpected query: {query}");
            }

            private static Dictionary<string, object?> ExtractVariables(object? variables)
            {
                if (variables == null)
                {
                    return [];
                }

                return variables.GetType()
                    .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .ToDictionary(property => property.Name, property => property.GetValue(variables));
            }
        }

        private sealed class RenderSetup : IAsyncDisposable
        {
            public RenderSetup(BunitContext context, IRenderedComponent<CascadingAuthenticationState> rendered, SettingsCredentials component, RecordingCredentialsApiConnection apiConnection)
            {
                Context = context;
                Rendered = rendered;
                Component = component;
                ApiConnection = apiConnection;
            }

            public BunitContext Context { get; }
            public IRenderedComponent<CascadingAuthenticationState> Rendered { get; }
            public SettingsCredentials Component { get; }
            public RecordingCredentialsApiConnection ApiConnection { get; }

            public ValueTask DisposeAsync()
            {
                return Context.DisposeAsync();
            }
        }

        private sealed class EmptyStringLocalizer<T> : IStringLocalizer<T>
        {
            public LocalizedString this[string name] => new(name, name, resourceNotFound: true);
            public LocalizedString this[string name, params object[] arguments] => new(name, string.Format(name, arguments), resourceNotFound: true);
            public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => [];
        }
    }
}
