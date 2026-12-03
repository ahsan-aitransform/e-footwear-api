using EFootwear.BLL.Purchases.Contracts;

namespace EFootwear.BLL.Purchases.Abstractions;

public interface IPurchaseReturnRepository
{
    Task<Guid> PostAsync(CreatePurchaseReturnRequest request, string? vendorReference, string? note, CancellationToken cancellationToken);

    Task<PurchaseReturnResponse?> FindAsync(Guid documentId, CancellationToken cancellationToken);

    Task<PurchaseReturnReportResponse> BuildReportAsync(PurchaseReturnReportFilter filter, int rowLimit, CancellationToken cancellationToken);
}
