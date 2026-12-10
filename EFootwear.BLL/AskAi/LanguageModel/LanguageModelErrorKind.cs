namespace EFootwear.BLL.AskAi.LanguageModel;

/// <summary>Why a call to the language model provider failed.</summary>
public enum LanguageModelErrorKind
{
    /// <summary>The provider's rate limit (free tier tokens or requests per minute or day).</summary>
    RateLimited,
    InvalidKey,
    /// <summary>The configured model does not exist (any more) at the provider.</summary>
    ModelNotFound,
    Unreachable,
    /// <summary>The provider refused a malformed tool call the model produced; asking again usually works.</summary>
    ToolCallRejected,
    Failed,
}
