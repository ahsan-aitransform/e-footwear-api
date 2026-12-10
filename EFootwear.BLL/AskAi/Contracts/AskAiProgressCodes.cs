namespace EFootwear.BLL.AskAi.Contracts;

/// <summary>What the assistant is doing while the person waits (Status events). The screen shows a translated text for each.</summary>
public static class AskAiProgressCodes
{
    public const string Thinking = "THINKING";
    public const string ReadingTable = "READING_TABLE";
    public const string RunningQuery = "RUNNING_QUERY";

    /// <summary>The provider's free-tier limit was hit; the assistant waits WaitSeconds and tries again by itself.</summary>
    public const string WaitingForProviderLimit = "WAITING_FOR_PROVIDER_LIMIT";
}
