namespace EFootwear.BLL.Accounting.Contracts;

/// <summary>
/// One line of an account ledger. <c>RunningBalanceAmount</c> is the absolute running balance (opening balance included) and
/// <c>RunningBalanceSideCode</c> its side. <c>Description</c> is null when the caller asked for "No Description". <c>SavedAt</c> is when the entry was
/// saved, on the company's clock ("yyyy-MM-dd HH:mm").
/// </summary>
public sealed record AccountLedgerRowResponse(
    DateOnly EntryDate,
    Guid EntryId,
    string SourceTypeCode,
    string? Description,
    string? ContactKindCode,
    Guid? CustomerId,
    Guid? VendorId,
    Guid? StaffId,
    long DebitAmount,
    long CreditAmount,
    long RunningBalanceAmount,
    string RunningBalanceSideCode,
    Guid StoreId,
    string StoreName,
    string SavedAt);
