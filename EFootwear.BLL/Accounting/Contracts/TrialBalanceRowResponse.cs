namespace EFootwear.BLL.Accounting.Contracts;

/// <summary>
/// An account head with the totals of its accounts. <c>TotalDebitAmount</c> and <c>TotalCreditAmount</c> are the sums of all journal lines up to the date;
/// <c>BalanceDebitAmount</c> / <c>BalanceCreditAmount</c> show the net balance on its side.
/// </summary>
public sealed record TrialBalanceRowResponse(
    string GroupCode,
    string GroupTitle,
    string MainTypeCode,
    long TotalDebitAmount,
    long TotalCreditAmount,
    long BalanceDebitAmount,
    long BalanceCreditAmount);
