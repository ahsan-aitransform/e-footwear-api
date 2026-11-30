namespace EFootwear.BLL.Sales.Contracts;

/// <summary>A customer for the picker.</summary>
public sealed record SaleCustomerLookupResponse(Guid CustomerId, string Name, string? PhoneNumber);
