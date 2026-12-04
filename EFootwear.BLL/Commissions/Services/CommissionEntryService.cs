using EFootwear.BLL.Commissions.Abstractions;
using EFootwear.BLL.Commissions.Contracts;
using EFootwear.BLL.Common;
using EFootwear.BLL.Core.Services;
using EFootwear.Domain.Commissions;
using EFootwear.Domain.Common;

namespace EFootwear.BLL.Commissions.Services;

/// <summary>
/// The commission entries (Part 16.2). Entries are made by the database when a sale is posted and reversed when it is returned or voided; the unique source
/// reference of every entry (invoice line, staff member and plan) stops one sale from being counted twice. No approval is needed: the salary sheet of the month
/// takes them, and an entry becomes paid when that salary line is paid.
/// </summary>
public sealed class CommissionEntryService(
    ICommissionEntryRepository commissionEntryRepository,
    StoreAccessGuard storeAccessGuard)
{
    public async Task<PagedResult<CommissionEntryResponse>> SearchAsync(CommissionEntrySearchRequest filter, PageRequest pageRequest, CancellationToken cancellationToken)
    {
        await EnsureFilterIsValidAsync(filter, cancellationToken);
        return await commissionEntryRepository.SearchAsync(filter, pageRequest.Normalized(), cancellationToken);
    }

    public async Task<CommissionEntryTotalsResponse> GetTotalsAsync(CommissionEntrySearchRequest filter, CancellationToken cancellationToken)
    {
        await EnsureFilterIsValidAsync(filter, cancellationToken);
        return await commissionEntryRepository.GetTotalsAsync(filter, cancellationToken);
    }

    private async Task EnsureFilterIsValidAsync(CommissionEntrySearchRequest filter, CancellationToken cancellationToken)
    {
        if (filter.StoreId is { } storeId) await storeAccessGuard.EnsureAccessibleAsync(storeId, cancellationToken);
        if (filter.StatusCode is not null && !CommissionEntryStatusCodes.IsValid(filter.StatusCode))
            throw new DomainException(ErrorKind.Validation, "Choose a valid commission status.");
        if (filter.FromDate is { } fromDate && filter.ToDate is { } toDate) CommissionRules.EnsureDateRangeIsValid(fromDate, toDate);
    }
}
