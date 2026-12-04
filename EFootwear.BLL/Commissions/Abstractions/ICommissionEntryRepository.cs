using EFootwear.BLL.Commissions.Contracts;
using EFootwear.BLL.Common;

namespace EFootwear.BLL.Commissions.Abstractions;

/// <summary>
/// The commission entries (hr.commission_entries), read only. They are created and reversed by the database when a sale is posted, returned or voided.
/// The tables are isolated by company and store; the queries also name the caller's stores.
/// </summary>
public interface ICommissionEntryRepository
{
    Task<PagedResult<CommissionEntryResponse>> SearchAsync(CommissionEntrySearchRequest filter, PageRequest pageRequest, CancellationToken cancellationToken);

    Task<CommissionEntryTotalsResponse> GetTotalsAsync(CommissionEntrySearchRequest filter, CancellationToken cancellationToken);
}
