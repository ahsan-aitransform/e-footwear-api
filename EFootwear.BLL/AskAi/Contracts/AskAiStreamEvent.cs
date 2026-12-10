namespace EFootwear.BLL.AskAi.Contracts;

/// <summary>
/// One line of the streamed answer (newline-delimited JSON). <paramref name="Type"/> is one of <see cref="AskAiStreamEventTypes"/>; the other
/// fields are filled as that type needs:
///  * Status: <paramref name="Code"/> is one of <see cref="AskAiProgressCodes"/> (the screen translates it), <paramref name="WaitSeconds"/> when waiting;
///  * Text: <paramref name="Text"/> is more of the answer;
///  * Step: <paramref name="Step"/>;
///  * Done: <paramref name="Answer"/> (the whole answer) and <paramref name="TotalTokens"/>;
///  * Error: <paramref name="Code"/> is one of <see cref="AskAiStreamErrorCodes"/> and <paramref name="Text"/> an English explanation.
/// </summary>
public sealed record AskAiStreamEvent(
    string Type,
    string? Code = null,
    string? Text = null,
    int? WaitSeconds = null,
    AskAiStepResponse? Step = null,
    string? Answer = null,
    int? TotalTokens = null);
