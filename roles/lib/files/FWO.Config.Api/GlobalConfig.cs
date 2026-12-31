using FWO.Logging;
using FWO.Config.File;
using FWO.Basics;
using FWO.Api.Client;
using FWO.Config.Api.Data;
using FWO.Api.Client.Queries;

namespace FWO.Config.Api
{
    /// <summary>
    /// Collection of all publicly available config data needed for the UI server at startup
    /// </summary>
    public class GlobalConfig : Config
    {
        /// <summary>
        /// Global config constants
        /// </summary>
        public string ProductVersion { get; set; }
        public Language[] UiLanguages { get; set; }
        public Dictionary<string, Dictionary<string, string>> LangDict { get; set; }
        public Dictionary<string, Dictionary<string, string>> OverDict { get; set; }

        /// <summary>Creates a config collection used centrally once in a UI server for all users.</summary>
        /// <param name="jwt">JWT used for the API connection.</param>
        /// <param name="loadLanguageData">Whether language and translation data should be loaded.</param>
        /// <param name="withSubscription">Whether the config change subscription should be opened.</param>
        /// <param name="exitOnFailure">Whether a language-loading failure should terminate the process; set false for request-scoped callers.</param>
        public static async Task<GlobalConfig> ConstructAsync(string jwt, bool loadLanguageData = true, bool withSubscription = false, bool exitOnFailure = true)
        {
            ApiConnection apiConnection = new GraphQlApiConnection(ConfigFile.ApiServerUri, jwt);
            try
            {
                return await ConstructAsync(apiConnection, loadLanguageData, withSubscription, owningApiConnection: true, exitOnFailure: exitOnFailure);
            }
            catch
            {
                apiConnection.Dispose();
                throw;
            }
        }

        /// <summary>Creates a global config collection using an existing API connection.</summary>
        /// <param name="apiConnection">API connection used to load the config.</param>
        /// <param name="loadLanguageData">Whether language and translation data should be loaded.</param>
        /// <param name="withSubscription">Whether the config change subscription should be opened.</param>
        /// <param name="owningApiConnection">Whether the returned config disposes the API connection.</param>
        /// <param name="exitOnFailure">Whether a language-loading failure should terminate the process; set false for request-scoped callers.</param>
        public static async Task<GlobalConfig> ConstructAsync(ApiConnection apiConnection, bool loadLanguageData = true, bool withSubscription = false, bool owningApiConnection = false, bool exitOnFailure = true)
        {
            string productVersion = ConfigFile.ProductVersion;

            Language[] uiLanguages = [];
            Dictionary<string, Dictionary<string, string>> tmpLangDicts = [];
            Dictionary<string, Dictionary<string, string>> tmpLangOverDicts = [];

            if (loadLanguageData)
            {
                // get languages defined 
                try
                {
                    uiLanguages = await apiConnection.SendQueryAsync<Language[]>(ConfigQueries.getLanguages);
                }
                catch (Exception exception)
                {
                    Log.WriteError("ApiConfig connection", $"Could not connect to API server to get languages.", exception);
                    if (exitOnFailure)
                    {
                        Environment.Exit(1); // Exit with error
                    }
                    throw;
                }
                try
                {
                    // add language dictionaries to dictionary of dictionaries
                    foreach (Language lang in uiLanguages)
                    {
                        tmpLangDicts.Add(lang.Name, await LoadLangDict(lang, apiConnection));
                        tmpLangOverDicts.Add(lang.Name, await LoadLangDict(lang, apiConnection, true));
                    }
                }
                catch (Exception exception)
                {
                    Log.WriteError("ApiConfig connection", $"Could not connect to API server.", exception);
                    if (exitOnFailure)
                    {
                        Environment.Exit(1); // Exit with error
                    }
                    throw;
                }
            }

            return new GlobalConfig(apiConnection, productVersion, uiLanguages, tmpLangDicts, tmpLangOverDicts, withSubscription, owningApiConnection);
        }

        /// <summary>
        /// constructor only used in unit tests
        /// </summary>
        public GlobalConfig() : base()
        {
            ProductVersion = "1.0";
            UiLanguages = [];
            LangDict = new() { [GlobalConst.kEnglish] = [] };
            OverDict = new() { [GlobalConst.kEnglish] = [] };
        }

        private GlobalConfig(ApiConnection apiConnection, string productVersion, Language[] uiLanguages, Dictionary<string, Dictionary<string, string>> langDict,
            Dictionary<string, Dictionary<string, string>> overDict, bool withSubscription = false, bool owningApiConnection = false)
            : base(apiConnection, 0, withSubscription, owningApiConnection)
        {
            ProductVersion = productVersion;
            UiLanguages = uiLanguages;
            LangDict = langDict;
            OverDict = overDict;
        }

        /// <summary>
        /// Returns a copy of this config whose config items are read freshly from the database, sharing the already
        /// loaded language data. Used where a config loaded once without subscription, e.g. in the middleware, would
        /// otherwise apply settings changed after its start. The caller disposes the copy.
        /// </summary>
        /// <param name="apiConnection">Connection to read the config items with; not disposed with the copy.</param>
        public async Task<GlobalConfig> WithCurrentConfigItemsAsync(ApiConnection apiConnection)
        {
            ThrowIfDisposed();
            GlobalConfig currentConfig = new(ProductVersion, UiLanguages, LangDict, OverDict);
            try
            {
                await currentConfig.InitWithUserId(apiConnection, 0);
            }
            catch
            {
                currentConfig.Dispose();
                throw;
            }
            return currentConfig;
        }

        /// <summary>
        /// Creates a config sharing the given language data, whose config items are loaded afterwards.
        /// </summary>
        private GlobalConfig(string productVersion, Language[] uiLanguages, Dictionary<string, Dictionary<string, string>> langDict,
            Dictionary<string, Dictionary<string, string>> overDict) : base()
        {
            ProductVersion = productVersion;
            UiLanguages = uiLanguages;
            LangDict = langDict;
            OverDict = overDict;
        }

        public override string GetText(string key)
        {
            ThrowIfDisposed();
            return GetTextInLanguage(key, DefaultLanguage);
        }

        public string GetNotificationLanguage()
        {
            ThrowIfDisposed();
            return string.IsNullOrWhiteSpace(NotificationLanguage) ? DefaultLanguage : NotificationLanguage;
        }

        public string GetNotificationText(string key)
        {
            ThrowIfDisposed();
            return GetTextInLanguage(key, GetNotificationLanguage());
        }

        public string GetTextInLanguage(string key, string? languageName)
        {
            ThrowIfDisposed();
            string resolvedLanguage = string.IsNullOrWhiteSpace(languageName) ? DefaultLanguage : languageName;
            if (LangDict.TryGetValue(resolvedLanguage, out Dictionary<string, string>? langDict) && langDict.TryGetValue(key, out string? value))
            {
                return System.Web.HttpUtility.HtmlDecode(value);
            }

            if (resolvedLanguage != DefaultLanguage && LangDict.TryGetValue(DefaultLanguage, out Dictionary<string, string>? defaultLangDict)
                && defaultLangDict.TryGetValue(key, out string? defaultValue))
            {
                return System.Web.HttpUtility.HtmlDecode(defaultValue);
            }

            if (resolvedLanguage != GlobalConst.kEnglish && DefaultLanguage != GlobalConst.kEnglish
                && LangDict.TryGetValue(GlobalConst.kEnglish, out Dictionary<string, string>? englishLangDict)
                && englishLangDict.TryGetValue(key, out string? englishValue))
            {
                return System.Web.HttpUtility.HtmlDecode(englishValue);
            }

            return GlobalConst.kUndefinedText;
        }

        private static async Task<Dictionary<string, string>> LoadLangDict(Language lang, ApiConnection apiConnection, bool over = false)
        {
            var languageVariable = new { language = lang.Name };
            Dictionary<string, string> dict = [];
            List<UiText> uiTexts = await apiConnection.SendQueryAsync<List<UiText>>(over ? ConfigQueries.getCustomTextsPerLanguage : ConfigQueries.getTextsPerLanguage, languageVariable);
            foreach (UiText text in uiTexts)
            {
                dict.Add(text.Id, text.Txt); // add "word" to dictionary
            }
            return dict;
        }
    }
}
