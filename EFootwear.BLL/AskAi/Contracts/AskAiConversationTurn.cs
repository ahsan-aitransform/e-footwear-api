namespace EFootwear.BLL.AskAi.Contracts;

/// <summary>An earlier question and its answer in the same chat, so a follow-up like "compare those two" can be understood.</summary>
public sealed record AskAiConversationTurn(string Question, string Answer);
