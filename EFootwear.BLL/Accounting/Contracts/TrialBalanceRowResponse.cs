namespace EFootwear.BLL.Accounting.Contracts;

/// <summary>
/// An account head in one store with the totals of its accounts. <c>TotalDebitAmount</c> and <c>TotalCreditAmount</c> are the sums of the journal lines
/// saved up to the chosen moment; <c>BalanceDebitAmount</c> / <c>BalanceCreditAmount</c> show the net balance on its side.
/// </summary>
public sealed record TrialBalanceRowResponse(
    string GroupCode,
    string GroupTitle,
    string MainTypeCode,
    long TotalDebitAmount,
    long TotalCreditAmount,
    long BalanceDebitAmount,
    long BalanceCreditAmount,
    Guid StoreId,
    string StoreName);
