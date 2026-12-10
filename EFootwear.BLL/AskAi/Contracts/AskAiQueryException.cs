namespace EFootwear.BLL.AskAi.Contracts;

/// <summary>A query or table the model asked for could not be read. The message is shown to the model so it can correct itself.</summary>
public sealed class AskAiQueryException(string message, Exception? innerException = null) : Exception(message, innerException);
