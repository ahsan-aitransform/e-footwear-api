namespace EFootwear.BLL.AskAi.LanguageModel;

/// <summary>A failed call to the language model provider. <see cref="RetryAfterSeconds"/> is set when the provider said how long to wait.</summary>
public sealed class LanguageModelException(LanguageModelErrorKind kind, string message, int? retryAfterSeconds = null, Exception? innerException = null)
    : Exception(message, innerException)
{
    public LanguageModelErrorKind Kind { get; } = kind;
    public int? RetryAfterSeconds { get; } = retryAfterSeconds;
}
