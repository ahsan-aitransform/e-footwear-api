namespace EFootwear.BLL.AskAi.Contracts;

/// <summary>
/// A question for Ask AI. <paramref name="History"/> holds at most the last few turns of the chat. <paramref name="LanguageCode"/> (en or ur) is the
/// language of the screen; the answer is written in it.
/// </summary>
public sealed record AskAiQuestionRequest(string Question, IReadOnlyList<AskAiConversationTurn>? History, string? LanguageCode);
