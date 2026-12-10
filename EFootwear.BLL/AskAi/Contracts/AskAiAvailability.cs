namespace EFootwear.BLL.AskAi.Contracts;

/// <summary>Whether a question can be asked now. Checked before the answer starts streaming, so the API can still answer with an error status.</summary>
public enum AskAiAvailability
{
    Ready,
    NotConfigured,
    HourlyLimitReached,
}
