using EFootwear.Domain.Common;

namespace EFootwear.Domain.Core;

/// <summary>
/// A store of one company. Table: core.stores. What belongs to the company as a whole (company accounts, salary, opening balances of vendors
/// and staff) has no store at all: its store id is empty.
/// </summary>
public sealed class Store : IHasRowVersion
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public string? Address { get; set; }
    public string? Phone { get; set; }
    public long RowVersion { get; set; }
}
