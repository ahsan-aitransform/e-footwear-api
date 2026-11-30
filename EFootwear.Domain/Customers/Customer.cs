using EFootwear.Domain.Common;
using EFootwear.Domain.Contacts;

namespace EFootwear.Domain.Customers;

/// <summary>
/// A customer. Table: contacts.customers. The name and phone are required by the screens and the API; the table keeps the phone
/// nullable because the walk-in customer "Cash Sale" and older rows may have none. Customers get no credit, so there is no balance
/// and no code. Rows are soft-deleted.
/// </summary>
public sealed class Customer : IHasRowVersion
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; }

    /// <summary>True for the one "Cash Sale" customer of a company, made by the database. It cannot be edited or deleted.</summary>
    public bool IsWalkIn { get; set; }

    public string Name { get; set; } = "";
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public DateOnly? BirthDate { get; set; }
    public Guid? CityId { get; set; }

    /// <summary>National identity card number, stored as 12345-1234567-1. Optional.</summary>
    public string? Cnic { get; set; }

    /// <summary>REGULAR or SPECIAL (<see cref="CustomerTypeCodes"/>).</summary>
    public string CustomerType { get; set; } = CustomerTypeCodes.Regular;

    public string Status { get; set; } = ContactStatusCodes.Active;
    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public long RowVersion { get; set; }
}
