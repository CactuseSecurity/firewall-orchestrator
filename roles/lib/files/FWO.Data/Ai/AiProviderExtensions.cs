namespace FWO.Data.Ai
{
    /// <summary>
    /// Properties of the AI providers.
    /// </summary>
    public static class AiProviderExtensions
    {
        /// <summary>
        /// Tells whether the provider is OpenAI or an OpenAI compatible endpoint, with the Chat Completions or the
        /// Responses API; only these support OAuth 2.0.
        /// </summary>
        /// <param name="provider">The provider</param>
        public static bool UsesOpenAiApi(this AiProvider provider)
        {
            return provider is AiProvider.OpenAi or AiProvider.OpenAiResponses;
        }
    }
}
