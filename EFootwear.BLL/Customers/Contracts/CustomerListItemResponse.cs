namespace EFootwear.BLL.Customers.Contracts;

/// <summary>A row of View Customers.</summary>
public sealed record CustomerListItemResponse(
    Guid Id,
    string Name,
    string? Phone,
    string? Email,
    DateOnly? BirthDate,
    Guid? CityId,
    string? CityName,
    string StatusCode,
    long RowVersion,
    string? Cnic,
    string CustomerTypeCode);
