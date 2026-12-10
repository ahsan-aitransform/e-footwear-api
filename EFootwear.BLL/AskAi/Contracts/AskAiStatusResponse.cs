namespace EFootwear.BLL.AskAi.Contracts;

/// <summary>Whether Ask AI can be used on this server, the model it uses, and how many questions the person has left this hour.</summary>
public sealed record AskAiStatusResponse(bool IsConfigured, string ModelName, int QuestionsLeftThisHour);
