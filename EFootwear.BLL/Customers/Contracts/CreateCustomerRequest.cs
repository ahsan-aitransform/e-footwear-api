namespace EFootwear.BLL.Customers.Contracts;

/// <summary>
/// New Customer. Only the phone number is required (it is used as the name when no name is sent); the name, the email, the birth date, the city and the CNIC are optional. A customer sent
/// without a type is regular.
/// </summary>
public sealed record CreateCustomerRequest(
    string? Name,
    string? Phone,
    string? Email,
    DateOnly? BirthDate,
    Guid? CityId,
    string StatusCode,
    string? Cnic = null,
    string? CustomerTypeCode = null) : ICustomerEditableFields;
