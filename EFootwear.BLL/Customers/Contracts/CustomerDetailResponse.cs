namespace EFootwear.BLL.Customers.Contracts;

/// <summary>Everything the New Customer screen shows for one customer. IsWalkIn marks the "Cash Sale" customer of the system.</summary>
public sealed record CustomerDetailResponse(
    Guid Id,
    string Name,
    string? Phone,
    string? Email,
    DateOnly? BirthDate,
    Guid? CityId,
    string? CityName,
    string StatusCode,
    DateTimeOffset CreatedAt,
    long RowVersion,
    string? Cnic,
    string CustomerTypeCode,
    bool IsWalkIn);
