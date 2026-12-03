using EFootwear.BLL.Abstractions;
using EFootwear.BLL.Common;
using EFootwear.BLL.Inventory.Services;
using EFootwear.BLL.Purchases.Abstractions;
using EFootwear.BLL.Purchases.Contracts;
using EFootwear.Domain.Common;
using Microsoft.Extensions.Logging;

namespace EFootwear.BLL.Purchases.Services;

/// <summary>
/// Purchase Return and its report. One request is one transaction: the database function numbers the return, takes the pieces out of the store at their average
/// cost and credits the vendor (the journal is posted by the database), then the service commits. A return that would take stock below zero is refused.
/// Open business decision, not enforced here: returns are not tied to the purchase bill they came from (there is no New Purchase screen yet).
/// </summary>
public sealed class PurchaseReturnService(
    IPurchaseReturnRepository repository,
    ICurrentUser currentUser,
    IUnitOfWork unitOfWork,
    ILogger<PurchaseReturnService> logger)
{
    public const int MaximumLines = 200;
    public const decimal MaximumQuantityPerLine = 999_999m;
    private const int TextMaximumLength = 500;
    private const int ReferenceMaximumLength = 100;
    private const int ReportRowLimit = 5000;

    public async Task<PurchaseReturnResponse> CreateAsync(CreatePurchaseReturnRequest request, CancellationToken cancellationToken)
    {
        InventoryRequestValidator.EnsureStoreAccess(currentUser, request.StoreId);
        InventoryRequestValidator.EnsureClientTransactionId(request.ClientTransactionId);
        if (request.VendorId == Guid.Empty) throw new DomainException(ErrorKind.Validation, "Choose the vendor the goods go back to.");
        InventoryRequestValidator.EnsureDateIsGiven(request.ReturnDate, "the return date");
        var lines = request.Lines ?? [];
        InventoryRequestValidator.EnsureLineCount(lines.Count, MaximumLines, "purchase return");
        for (var index = 0; index < lines.Count; index++)
        {
            InventoryRequestValidator.EnsureVariantIsGiven(lines[index].VariantId, index + 1);
            var quantity = lines[index].Quantity;
            if (quantity <= 0 || quantity > MaximumQuantityPerLine || decimal.Round(quantity, 3) != quantity)
                throw new DomainException(ErrorKind.Validation, $"Line {index + 1}: the quantity must be above zero, with at most 3 decimals.");
        }
        InventoryRequestValidator.EnsureNoRepeatedSize(lines.Select(line => line.VariantId));

        var reference = Clean(request.VendorReference, ReferenceMaximumLength, "The vendor reference");
        var note = Clean(request.Note, TextMaximumLength, "The note");
        var documentId = await repository.PostAsync(request, reference, note, cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);

        var posted = await GetPostedAsync(documentId, cancellationToken);
        logger.LogInformation("Purchase return {DocumentNumber} ({DocumentId}) of {LineCount} lines to vendor {VendorId} posted from store {StoreId} of company {CompanyId} by user {UserId}",
            posted.DocumentNumber, posted.Id, posted.Lines.Count, posted.VendorId, posted.StoreId, currentUser.CompanyId, currentUser.UserId);
        return posted;
    }

    public async Task<PurchaseReturnResponse> GetAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var posted = await GetPostedAsync(documentId, cancellationToken);
        InventoryRequestValidator.EnsureStoreAccess(currentUser, posted.StoreId);
        return posted;
    }

    public Task<PurchaseReturnReportResponse> GetReportAsync(PurchaseReturnReportFilter filter, CancellationToken cancellationToken)
    {
        InventoryRequestValidator.EnsureDateRange(filter.FromDate, filter.ToDate);
        if (filter.StoreId is not null) InventoryRequestValidator.EnsureStoreAccess(currentUser, filter.StoreId.Value);
        return repository.BuildReportAsync(filter, ReportRowLimit, cancellationToken);
    }

    private async Task<PurchaseReturnResponse> GetPostedAsync(Guid documentId, CancellationToken cancellationToken) =>
        await repository.FindAsync(documentId, cancellationToken) ?? throw new DomainException(ErrorKind.NotFound, "The purchase return was not found.");

    private static string? Clean(string? text, int maximumLength, string fieldName)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        if (trimmed.Length > maximumLength) throw new DomainException(ErrorKind.Validation, $"{fieldName} can have at most {maximumLength} characters.");
        return trimmed;
    }
}
