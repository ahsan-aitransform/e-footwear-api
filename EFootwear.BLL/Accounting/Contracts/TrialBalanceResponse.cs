namespace EFootwear.BLL.Accounting.Contracts;

/// <summary>
/// The Trial Balance (docx 8.3) as on a date, one row per account head and store. <c>IsBalanced</c> is true when total debits equal total credits (they always
/// do, because every journal entry balances); a false value is a data fault that the screen must show.
/// </summary>
public sealed record TrialBalanceResponse(
    DateOnly AsOfDate,
    Guid? StoreId,
    IReadOnlyList<TrialBalanceRowResponse> Rows,
    long TotalDebitAmount,
    long TotalCreditAmount,
    long TotalBalanceDebitAmount,
    long TotalBalanceCreditAmount,
    bool IsBalanced);
