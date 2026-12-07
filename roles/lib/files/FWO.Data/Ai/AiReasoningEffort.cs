namespace FWO.Data.Ai
{
    /// <summary>
    /// How much the model may reason before it answers, for every request of the AI harness (FWO.Ai.Harness). Stored by name
    /// in the global config (<see cref="AiSettings.kReasoningEffortKey"/>). The harness passes it to the provider as
    /// reasoning option of Microsoft.Extensions.AI, which each provider client translates: OpenAI sends reasoning_effort,
    /// Anthropic thinking and effort, Google its thinking config, Ollama think.
    /// </summary>
    public enum AiReasoningEffort
    {
        /// <summary>Nothing is sent, so that the default of the provider and model applies.</summary>
        ProviderDefault,

        /// <summary>
        /// No reasoning (OpenAI reasoning_effort none). Some models refuse tools together with reasoning, e.g. Azure OpenAI
        /// models in /v1/chat/completions, so that the AI chat needs this.
        /// </summary>
        None,

        /// <summary>Little reasoning (low).</summary>
        Low,

        /// <summary>Medium reasoning (medium).</summary>
        Medium,

        /// <summary>Much reasoning (high).</summary>
        High,

        /// <summary>Very much reasoning (OpenAI and Anthropic xhigh; high for Google and Ollama).</summary>
        ExtraHigh
    }
}
