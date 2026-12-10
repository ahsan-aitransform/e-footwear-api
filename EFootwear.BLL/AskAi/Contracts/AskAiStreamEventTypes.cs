namespace EFootwear.BLL.AskAi.Contracts;

/// <summary>The kinds of <see cref="AskAiStreamEvent"/>. The last event of an answer is always Done or Error.</summary>
public static class AskAiStreamEventTypes
{
    /// <summary>What the assistant is doing now ("Running a query…"), for the waiting indicator.</summary>
    public const string Status = "status";

    /// <summary>More text of the answer.</summary>
    public const string Text = "text";

    /// <summary>The text streamed so far was not the answer (the model went on to use a tool): clear it.</summary>
    public const string Reset = "reset";

    public const string Step = "step";
    public const string Done = "done";
    public const string Error = "error";
}
