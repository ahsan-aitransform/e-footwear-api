namespace EFootwear.BLL.AskAi.Contracts;

/// <summary>Why an answer stopped with an Error event (the HTTP status was already 200 when it happened).</summary>
public static class AskAiStreamErrorCodes
{
    /// <summary>The language model provider's limit (free tier): try again in a minute.</summary>
    public const string ProviderLimitReached = "PROVIDER_LIMIT_REACHED";

    /// <summary>The server's Ask AI settings are wrong (key or model): only an administrator can fix it.</summary>
    public const string ConfigurationProblem = "CONFIGURATION_PROBLEM";

    public const string TooManySteps = "TOO_MANY_STEPS";
    public const string Failed = "FAILED";
}
