namespace EFootwear.BLL.Sales.Contracts;

public sealed record SaleInvoiceListItemResponse(
    Guid Id,
    Guid StoreId,
    string StoreName,
    string DocumentTypeCode,
    long InvoiceNumber,
    int? DailyBillNumber,
    DateOnly SaleDate,
    string? CustomerName,
    string? WalkInCustomerName,
    string? SalesmanName,
    long NetAmount,
    long PaidAmount,
    string StatusCode,
    bool IsPartOfExchange,
    string? VoidReason,
    DateTimeOffset? VoidedAt,
    string? VoidedByName,
    int ShoppingBagCount,
    // The saved customer's phone, or the mobile typed for a walk-in customer.
    string? CustomerPhone,
    // The barcodes of the items on the invoice, in line order.
    IReadOnlyList<string> Barcodes);
