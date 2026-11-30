namespace EFootwear.BLL.Customers.Contracts;

/// <summary>Edit a customer. RowVersion is the value the screen loaded; a stale value is refused with 409. A null customer type leaves it as it is.</summary>
public sealed record UpdateCustomerRequest(
    string? Name,
    string? Phone,
    string? Email,
    DateOnly? BirthDate,
    Guid? CityId,
    string StatusCode,
    long RowVersion,
    string? Cnic = null,
    string? CustomerTypeCode = null) : ICustomerEditableFields;
