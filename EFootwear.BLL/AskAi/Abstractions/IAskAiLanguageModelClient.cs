using EFootwear.BLL.AskAi.LanguageModel;

namespace EFootwear.BLL.AskAi.Abstractions;

/// <summary>The language model provider (any OpenAI-compatible chat API, Groq by default).</summary>
public interface IAskAiLanguageModelClient
{
    /// <summary>False when no API key is configured.</summary>
    bool IsConfigured { get; }

    string ModelName { get; }

    /// <summary>Streams the answer. Throws <see cref="LanguageModelException"/> when the provider refuses or cannot be reached.</summary>
    IAsyncEnumerable<LanguageModelStreamUpdate> StreamChatAsync(LanguageModelChatRequest request, CancellationToken cancellationToken);
}
