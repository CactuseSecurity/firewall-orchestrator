using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Config.File;
using FWO.Data;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using FWO.Test.Helpers;
using NUnit.Framework;
using System.Linq;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    internal class UiSettingsCustomTextsTest
    {
        private static readonly Language[] kUiLanguages = new Language[2]
        {
            new() { Name = "English", CultureInfo = "en-US" },
            new() { Name = "German", CultureInfo = "de-DE" }
        };

        private static readonly FieldInfo DictsLoadedField = typeof(SettingsCustomTexts).GetField("dictsLoaded", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new MissingFieldException(typeof(SettingsCustomTexts).FullName, "dictsLoaded");

        [Test]
        public void OnInitialized_UsesFirstLanguage()
        {
            SettingsCustomTexts component = CreateComponent(CreateApiConnection(), out _, out _);

            InvokePrivateVoid(component, "OnInitialized");

            Assert.That(GetMember<Language>(component, "selectedLanguage").Name, Is.EqualTo("English"));
        }

        [Test]
        public async Task LoadDicts_LoadsTextsAndCustomTexts()
        {
            RecordingCustomTextsApiConnection apiConnection = CreateApiConnection();
            SettingsCustomTexts component = CreateComponent(apiConnection, out GlobalConfig globalConfig, out UserConfig userConfig);
            SetMember(component, "selectedLanguage", globalConfig.UiLanguages[1]);

            await InvokePrivateTask(component, "LoadDicts", globalConfig.UiLanguages[1]);

            Assert.Multiple(() =>
            {
                Assert.That(DictsLoadedField.GetValue(component), Is.EqualTo(true));
                Assert.That(GetMember<Dictionary<string, string>>(component, "actDict"), Has.Count.EqualTo(3));
                Assert.That(GetMember<Dictionary<string, string>>(component, "actCustomDict"), Has.Count.EqualTo(2));
                Assert.That(apiConnection.Queries.Count(query => query == ConfigQueries.getTextsPerLanguage), Is.EqualTo(1));
                Assert.That(apiConnection.Queries.Count(query => query == ConfigQueries.getCustomTextsPerLanguage), Is.EqualTo(2));
            });
        }

        [Test]
        public void Search_FiltersHelpTextsAndMatchesCustomTexts()
        {
            SettingsCustomTexts component = CreateComponent(CreateApiConnection(), out _, out _);
            SetMember(component, "actDict", new Dictionary<string, string>
            {
                { "A1000", "Alpha one" },
                { "H2000", "Hidden help" },
                { "B1000", "Beta value" }
            });
            SetMember(component, "actCustomDict", new Dictionary<string, string>
            {
                { "B1000", "Beta custom" },
                { "C1000", "Alpha custom" }
            });
            SetMember(component, "searchString", "Alpha");
            SetMember(component, "ignoreHelpTexts", true);
            SetMember(component, "caseSensitive", false);

            InvokePrivateVoid(component, "Search");

            List<SettingsCustomTexts.TextEntry> results = GetMember<List<SettingsCustomTexts.TextEntry>>(component, "results");
            Assert.Multiple(() =>
            {
                Assert.That(GetMember<bool>(component, "displayResults"), Is.True);
                Assert.That(results, Has.Count.EqualTo(2));
                Assert.That(results.Any(entry => entry.Key == "A1000"), Is.True);
                Assert.That(results.Any(entry => entry.Key == "C1000"), Is.True);
                Assert.That(results.Any(entry => entry.Key == "H2000"), Is.False);
            });
        }

        [Test]
        public void Search_IsCaseSensitiveWhenRequested()
        {
            SettingsCustomTexts component = CreateComponent(CreateApiConnection(), out _, out _);
            SetMember(component, "actDict", new Dictionary<string, string>
            {
                { "A1000", "Alpha one" }
            });
            SetMember(component, "actCustomDict", new Dictionary<string, string>());
            SetMember(component, "searchString", "alpha");
            SetMember(component, "ignoreHelpTexts", false);
            SetMember(component, "caseSensitive", true);

            InvokePrivateVoid(component, "Search");

            Assert.That(GetMember<List<SettingsCustomTexts.TextEntry>>(component, "results"), Is.Empty);
        }

        [Test]
        public void Search_DoesNotDuplicateMatchingKeysFromCustomDict()
        {
            SettingsCustomTexts component = CreateComponent(CreateApiConnection(), out _, out _);
            SetMember(component, "actDict", new Dictionary<string, string>
            {
                { "B1000", "Beta value" }
            });
            SetMember(component, "actCustomDict", new Dictionary<string, string>
            {
                { "B1000", "Beta custom" }
            });
            SetMember(component, "searchString", "Beta");
            SetMember(component, "ignoreHelpTexts", false);
            SetMember(component, "caseSensitive", false);

            InvokePrivateVoid(component, "Search");

            List<SettingsCustomTexts.TextEntry> results = GetMember<List<SettingsCustomTexts.TextEntry>>(component, "results");
            Assert.Multiple(() =>
            {
                Assert.That(results, Has.Count.EqualTo(1));
                Assert.That(results[0].Key, Is.EqualTo("B1000"));
                Assert.That(results[0].CustomText, Is.EqualTo("Beta custom"));
            });
        }

        [Test]
        public void Search_IncludesHelpTextsWhenNotIgnored()
        {
            SettingsCustomTexts component = CreateComponent(CreateApiConnection(), out _, out _);
            SetMember(component, "actDict", new Dictionary<string, string>
            {
                { "H2000", "Hidden help" }
            });
            SetMember(component, "actCustomDict", new Dictionary<string, string>());
            SetMember(component, "searchString", "Hidden");
            SetMember(component, "ignoreHelpTexts", false);
            SetMember(component, "caseSensitive", false);

            InvokePrivateVoid(component, "Search");

            List<SettingsCustomTexts.TextEntry> results = GetMember<List<SettingsCustomTexts.TextEntry>>(component, "results");
            Assert.Multiple(() =>
            {
                Assert.That(results, Has.Count.EqualTo(1));
                Assert.That(results[0].Key, Is.EqualTo("H2000"));
            });
        }

        [Test]
        public async Task Save_DeletesAndUpsertsCustomTexts()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingCustomTextsApiConnection apiConnection = CreateApiConnection();
            SettingsCustomTexts component = CreateComponent(apiConnection, out GlobalConfig globalConfig, out UserConfig userConfig, messages);
            SetMember(component, "selectedLanguage", globalConfig.UiLanguages[0]);
            SetMember(component, "results", new List<SettingsCustomTexts.TextEntry>
            {
                new() { Key = "A1000", CustomText = "", Delete = true },
                new() { Key = "B1000", CustomText = "Beta custom updated", Delete = false },
                new() { Key = "C1000", CustomText = "", Delete = false }
            });

            int initialQueryCount = apiConnection.Queries.Count;
            await InvokePrivateTask(component, "Save");

            List<string> queries = apiConnection.Queries.Skip(initialQueryCount).ToList();
            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Change default"));
                Assert.That(messages[0].Message, Is.EqualTo("Custom texts saved"));
                Assert.That(queries.Count(query => query == ConfigQueries.deleteCustomText), Is.EqualTo(1));
                Assert.That(queries.Count(query => query == ConfigQueries.upsertCustomText), Is.EqualTo(1));
                Assert.That(queries.Count(query => query == ConfigQueries.getCustomTextsPerLanguage), Is.EqualTo(1));
                Assert.That(queries.Count(query => query == ConfigQueries.getTextsPerLanguage), Is.EqualTo(1));
                Assert.That(GetMember<List<SettingsCustomTexts.TextEntry>>(component, "results")[0].Delete, Is.False);
            });
        }

        [Test]
        public async Task Save_ShowsErrorWhenUpsertFails()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingCustomTextsApiConnection apiConnection = CreateApiConnection();
            apiConnection.ThrowOnUpsert = true;
            SettingsCustomTexts component = CreateComponent(apiConnection, out GlobalConfig globalConfig, out _, messages);
            SetMember(component, "selectedLanguage", globalConfig.UiLanguages[0]);
            SetMember(component, "results", new List<SettingsCustomTexts.TextEntry>
            {
                new() { Key = "A1000", CustomText = "", Delete = true },
                new() { Key = "B1000", CustomText = "Beta custom updated", Delete = false }
            });

            string log = await ConsoleOutput.CaptureAsync(() => InvokePrivateTask(component, "Save"));

            Assert.That(log, Does.Contain("Deleted custom texts in language English: A1000"), "the deletion is stored although the save failed");
            Assert.That(log, Does.Not.Contain("Saved custom texts"));

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Save"));
                Assert.That(messages[0].IsError, Is.True);
            });
        }

        [Test]
        public async Task LoadDicts_ShowsNoDataWhenTextLoadFails()
        {
            RecordingCustomTextsApiConnection apiConnection = CreateApiConnection();
            apiConnection.ThrowOnTextsQuery = true;
            SettingsCustomTexts component = CreateComponent(apiConnection, out GlobalConfig globalConfig, out _);
            SetMember(component, "selectedLanguage", globalConfig.UiLanguages[0]);

            await InvokePrivateTask(component, "LoadDicts", globalConfig.UiLanguages[0]);

            Assert.Multiple(() =>
            {
                Assert.That(DictsLoadedField.GetValue(component), Is.EqualTo(false));
                Assert.That(GetMember<Dictionary<string, string>>(component, "actDict"), Is.Empty);
                Assert.That(apiConnection.Queries.Count(query => query == ConfigQueries.getTextsPerLanguage), Is.EqualTo(1));
            });
        }

        [Test]
        public async Task Page_SelectSearchAndSave_ChangesAndDeletesCustomTexts()
        {
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            RecordingCustomTextsApiConnection apiConnection = CreateApiConnection();
            await using BunitContext context = CreatePageContext(apiConnection, Roles.Admin, kUiLanguages, out UserConfig userConfig);
            IRenderedComponent<SettingsCustomTexts> page = RenderPage(context, messages);

            await page.InvokeAsync(() => page.Find("input[id^='dropdown-input-']").Focus());
            Assert.That(page.Markup, Does.Contain(userConfig.GetText("German")));
            Assert.That(page.FindAll("#cbx_case_sensitive"), Is.Empty);

            await page.InvokeAsync(() => FindButton(page, userConfig.GetText("select")).Click());
            FindSearchInput(page).Change("Alpha");
            page.Find("#cbx_case_sensitive").Change(false);
            page.Find("#cbx_ignore_helptexts").Change(true);
            await page.InvokeAsync(() => FindButton(page, userConfig.GetText("search")).Click());

            IElement editedRow = FindRow(page, "A1000");
            IElement customRow = FindRow(page, "C1000");
            Assert.Multiple(() =>
            {
                Assert.That(editedRow.QuerySelectorAll("input[type='checkbox']"), Is.Empty);
                Assert.That(customRow.QuerySelectorAll("input[type='checkbox']"), Has.Length.EqualTo(1));
                Assert.That(page.FindAll("tbody tr").Any(row => row.TextContent.Contains("B1000")), Is.False);
            });

            editedRow.QuerySelector("input[type='string']")!.Change("Alpha changed");
            FindRow(page, "C1000").QuerySelector("input[type='checkbox']")!.Change(true);
            await page.InvokeAsync(() => FindButton(page, userConfig.GetText("save")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(messages.Single().Message, Is.EqualTo(userConfig.GetText("U5301")));
                Assert.That(apiConnection.CustomTextsByLanguage["English"]["A1000"], Is.EqualTo("Alpha changed"));
                Assert.That(apiConnection.CustomTextsByLanguage["English"].ContainsKey("C1000"), Is.False);
            });

            // a custom text matching where its standard text does not shows the standard text next to it
            FindSearchInput(page).Change("custom");
            await page.InvokeAsync(() => FindButton(page, userConfig.GetText("search")).Click());

            Assert.That(FindRow(page, "B1000").TextContent, Does.Contain("Beta value"));
        }

        [Test]
        public async Task Page_AuditorWithoutLanguages_SeesADisabledSaveButton()
        {
            await using BunitContext context = CreatePageContext(CreateApiConnection(), Roles.Auditor, [], out UserConfig userConfig);

            IRenderedComponent<SettingsCustomTexts> page = RenderPage(context, []);

            Assert.Multiple(() =>
            {
                Assert.That(FindButton(page, userConfig.GetText("save")).HasAttribute("disabled"), Is.True);
                Assert.That(GetMember<Language>(page.Instance, "selectedLanguage").Name, Is.Empty);
            });
        }

        private static BunitContext CreatePageContext(RecordingCustomTextsApiConnection apiConnection, string role, Language[] languages, out UserConfig userConfig)
        {
            BunitContext context = new();
            GlobalConfig globalConfig = new SimulatedGlobalConfig { UiLanguages = languages };
            userConfig = UserConfig.ForGlobalSettings(globalConfig, apiConnection, "English");
            userConfig.User.Roles = [role];
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton(globalConfig);
            context.Services.AddSingleton(userConfig);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddLocalization();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));
            return context;
        }

        private static IRenderedComponent<SettingsCustomTexts> RenderPage(BunitContext context, List<(Exception? Exception, string Title, string Message, bool IsError)> messages)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, isError) => messages.Add((exception, title, message, isError));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SettingsCustomTexts>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        private static IElement FindButton(IRenderedComponent<SettingsCustomTexts> page, string text)
        {
            return page.FindAll("button").Single(button => button.TextContent.Trim() == text);
        }

        private static IElement FindSearchInput(IRenderedComponent<SettingsCustomTexts> page)
        {
            return page.FindAll("input[type='text']").Single(input => !(input.Id ?? "").StartsWith("dropdown-input-"));
        }

        private static IElement FindRow(IRenderedComponent<SettingsCustomTexts> page, string key)
        {
            return page.FindAll("tbody tr").Single(row => row.QuerySelectorAll("td").Any(cell => cell.TextContent.Trim() == key));
        }

        private static SettingsCustomTexts CreateComponent(RecordingCustomTextsApiConnection apiConnection, out GlobalConfig globalConfig, out UserConfig userConfig, List<(Exception? Exception, string Title, string Message, bool IsError)>? messages = null)
        {
            globalConfig = new SimulatedGlobalConfig();
            globalConfig.UiLanguages = kUiLanguages;
            userConfig = UserConfig.ForGlobalSettings(globalConfig, apiConnection, "English");
            SettingsCustomTexts component = new();
            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "globalConfig", globalConfig);
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, message, isError) =>
            {
                messages?.Add((exception, title, message, isError));
            }));
            return component;
        }

        private static RecordingCustomTextsApiConnection CreateApiConnection()
        {
            RecordingCustomTextsApiConnection apiConnection = new();
            apiConnection.TextsByLanguage["English"] =
            [
                new() { Id = "A1000", Txt = "Alpha one", Language = "English" },
                new() { Id = "B1000", Txt = "Beta value", Language = "English" },
                new() { Id = "H2000", Txt = "Hidden help", Language = "English" }
            ];
            apiConnection.TextsByLanguage["German"] =
            [
                new() { Id = "A1000", Txt = "Alpha eins", Language = "German" },
                new() { Id = "B1000", Txt = "Beta wert", Language = "German" },
                new() { Id = "H2000", Txt = "Versteckte Hilfe", Language = "German" }
            ];
            apiConnection.CustomTextsByLanguage["English"] = new Dictionary<string, string>
            {
                { "B1000", "Beta custom" },
                { "C1000", "Alpha custom" }
            };
            apiConnection.CustomTextsByLanguage["German"] = new Dictionary<string, string>
            {
                { "A1000", "Alpha angepasst" },
                { "C1000", "Alpha benutzerdefiniert" }
            };
            return apiConnection;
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

        private static async Task InvokePrivateTask(object instance, string methodName, params object?[] args)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(instance.GetType().FullName, methodName);
            Task task = (Task)(method.Invoke(instance, args) ?? throw new InvalidOperationException($"{methodName} returned null task."));
            await task;
        }

        private static void InvokePrivateVoid(object instance, string methodName, params object?[] args)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(instance.GetType().FullName, methodName);
            method.Invoke(instance, args);
        }

        private sealed class RecordingCustomTextsApiConnection : SimulatedApiConnection
        {
            public List<string> Queries { get; } = [];
            public Dictionary<string, List<UiText>> TextsByLanguage { get; } = [];
            public Dictionary<string, Dictionary<string, string>> CustomTextsByLanguage { get; } = [];
            public bool ThrowOnTextsQuery { get; set; }
            public bool ThrowOnUpsert { get; set; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);

                if (query == ConfigQueries.getConfigItemsByUser && typeof(QueryResponseType) == typeof(ConfigItem[]))
                {
                    return Task.FromResult((QueryResponseType)(object)Array.Empty<ConfigItem>());
                }

                if (query == ConfigQueries.getTextsPerLanguage && typeof(QueryResponseType) == typeof(List<UiText>))
                {
                    if (ThrowOnTextsQuery)
                    {
                        throw new InvalidOperationException("text load failed");
                    }
                    string language = variables?.GetType().GetProperty("language")?.GetValue(variables)?.ToString() ?? "";
                    return Task.FromResult((QueryResponseType)(object)(TextsByLanguage.TryGetValue(language, out List<UiText>? texts) ? texts : []));
                }

                if (query == ConfigQueries.getCustomTextsPerLanguage && typeof(QueryResponseType) == typeof(List<UiText>))
                {
                    string language = variables?.GetType().GetProperty("language")?.GetValue(variables)?.ToString() ?? "";
                    if (!CustomTextsByLanguage.TryGetValue(language, out Dictionary<string, string>? customTexts))
                    {
                        return Task.FromResult((QueryResponseType)(object)new List<UiText>());
                    }

                    List<UiText> result = customTexts.Select(entry => new UiText { Id = entry.Key, Txt = entry.Value, Language = language }).ToList();
                    return Task.FromResult((QueryResponseType)(object)result);
                }

                if (query == ConfigQueries.deleteCustomText && typeof(QueryResponseType) == typeof(object))
                {
                    string language = variables?.GetType().GetProperty("lang")?.GetValue(variables)?.ToString() ?? "";
                    string id = variables?.GetType().GetProperty("id")?.GetValue(variables)?.ToString() ?? "";
                    if (CustomTextsByLanguage.TryGetValue(language, out Dictionary<string, string>? customTexts))
                    {
                        customTexts.Remove(id);
                    }
                    return Task.FromResult((QueryResponseType)(object)new object());
                }

                if (query == ConfigQueries.upsertCustomText && typeof(QueryResponseType) == typeof(object))
                {
                    if (ThrowOnUpsert)
                    {
                        throw new InvalidOperationException("upsert failed");
                    }
                    string language = variables?.GetType().GetProperty("lang")?.GetValue(variables)?.ToString() ?? "";
                    string id = variables?.GetType().GetProperty("id")?.GetValue(variables)?.ToString() ?? "";
                    string text = variables?.GetType().GetProperty("text")?.GetValue(variables)?.ToString() ?? "";
                    if (!CustomTextsByLanguage.TryGetValue(language, out Dictionary<string, string>? customTexts))
                    {
                        customTexts = [];
                        CustomTextsByLanguage[language] = customTexts;
                    }
                    customTexts[id] = text;
                    return Task.FromResult((QueryResponseType)(object)new object());
                }

                throw new InvalidOperationException($"Unexpected query: {query}");
            }
        }
    }
}
