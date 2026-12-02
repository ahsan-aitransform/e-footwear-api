namespace EFootwear.BLL.Accounting.Contracts;

/// <summary>
/// The opening balances of one store (or of the company itself, when <c>StoreId</c> is empty: its own accounts and every vendor and staff member). The totals are those of the saved
/// balances. The difference is carried by the company's Opening balance equity account, because every opening entry is balanced
/// against it (see migration 0200).
/// </summary>
public sealed record OpeningBalanceSheetResponse(
    Guid? StoreId,
    IReadOnlyList<OpeningBalanceRowResponse> Rows,
    long TotalDebitAmount,
    long TotalCreditAmount)
{
    public long DifferenceAmount => TotalDebitAmount - TotalCreditAmount;
}
