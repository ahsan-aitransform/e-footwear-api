namespace EFootwear.BLL.AskAi.Services;

/// <summary>
/// The verdict of <see cref="AskAiSqlGuard"/>. When <see cref="IsAllowed"/>, <see cref="SqlToRun"/> is the query wrapped with a row limit;
/// otherwise <see cref="RefusalReason"/> says why, in words the model can act on.
/// </summary>
public sealed record AskAiSqlCheckResult(bool IsAllowed, string? SqlToRun, string? RefusalReason)
{
    public static AskAiSqlCheckResult Allowed(string sqlToRun) => new(true, sqlToRun, null);
    public static AskAiSqlCheckResult Refused(string reason) => new(false, null, reason);
}
