using EFootwear.BLL.Abstractions;
using EFootwear.BLL.Accounting.Abstractions;
using EFootwear.BLL.Common;
using EFootwear.BLL.Reports.Abstractions;
using EFootwear.BLL.Reports.Contracts;
using EFootwear.Domain.Common;
using EFootwear.Domain.Security;
using EFootwear.Domain.Security.Permissions;

namespace EFootwear.BLL.Dashboards;

/// <summary>
/// The Dashboard. The role decides which parts a person is shown and the permissions they already hold decide whether they may have each one. The figures
/// come from the same queries as the reports, so a dashboard number always matches its report. Row-level security keeps them to the caller's stores.
/// </summary>
public sealed class DashboardService(
    IDashboardRepository dashboardRepository,
    IBusinessReportRepository reportRepository,
    ICashAndBankBalanceRepository cashRepository,
    ICurrentUser currentUser)
{
    private const int TopProductCount = 10;
    private const int CutSizeRowLimit = 5000;

    /// <summary>The sales figures cover the bills of the dates and times asked for, today when none are given. Stock, money and approvals are as they stand now.</summary>
    public async Task<DashboardResponse> GetAsync(
        DateOnly? fromDate, TimeOnly? fromTime, DateOnly? toDate, TimeOnly? toTime, Guid? storeId, CancellationToken cancellationToken)
    {
        if (storeId is { } id && !currentUser.CanAccessStore(id))
            throw new DomainException(ErrorKind.Forbidden, "You do not have access to this store.");

        var today = await dashboardRepository.GetTodayAsync(cancellationToken);
        var from = fromDate ?? today;
        var to = toDate ?? today;
        var savedRange = SavedTimeRange.Create(from, fromTime, to, toTime);
        var response = new DashboardResponse(from, to, null, null, null, null, null, null, null, null, null);

        if (currentUser.RoleCode == RoleCodes.CashierSalesman)
            return response with { OwnSales = await dashboardRepository.GetOwnSalesAsync(savedRange, storeId, cancellationToken) };

        var isOwner = currentUser.RoleCode == RoleCodes.CompanyOwner;
        var isAccountant = currentUser.RoleCode == RoleCodes.Accountant;
        var salesFilter = new SalesReportFilter(storeId, null, null, null, null, null, null);

        if (currentUser.HasPermission(PermissionCodes.Reports.SaleReport.View))
        {
            var rows = await reportRepository.GetSalesSummaryAsync(savedRange, salesFilter, "MONTH", cancellationToken);
            response = response with
            {
                Sales = new DashboardSalesResponse(rows.Sum(row => row.NetSalesAmount), rows.Sum(row => row.InvoiceCount), rows.Sum(row => row.ReturnAmount),
                    rows.Sum(row => row.DiscountAmount), isOwner ? rows.Sum(row => row.CostAmount) : null),
            };
            if (!isAccountant)
            {
                var products = await reportRepository.GetSalesByGroupAsync(savedRange, salesFilter, "PRODUCT", TopProductCount, cancellationToken, isTopByQuantity: true);
                response = response with
                {
                    StoreSales = rows.GroupBy(row => (row.StoreId, row.StoreName))
                        .Select(group => new DashboardStoreSalesResponse(group.Key.StoreId, group.Key.StoreName, group.Sum(row => row.NetSalesAmount), group.Sum(row => row.InvoiceCount)))
                        .OrderByDescending(store => store.NetSalesAmount).ToList(),
                    TopProducts = products.TopGroups.Take(TopProductCount)
                        .Select(product => new DashboardTopProductResponse(product.GroupKey, product.GroupName, product.NetQuantity, product.NetSalesAmount)).ToList(),
                };
            }
        }

        if (!isAccountant)
        {
            if (currentUser.HasPermission(PermissionCodes.Reports.StockValueReport.View))
            {
                var stock = await reportRepository.GetStockPositionAsync(new StockPositionFilter(storeId, null, null, null, null, "STORE"), CutSizeRowLimit, cancellationToken);
                response = response with
                {
                    Stock = new DashboardStockResponse(stock.Rows.Sum(row => row.PieceCount), stock.Rows.Sum(row => row.SaleValueAmount),
                        isOwner ? stock.Rows.Sum(row => row.CostValueAmount) : null),
                };
            }
            if (currentUser.HasPermission(PermissionCodes.Reports.CutSizeReport.View))
            {
                var cutSizes = await reportRepository.GetCutSizeAsync(new CutSizeFilter(storeId, null, null, null, null, 1), CutSizeRowLimit, cancellationToken);
                response = response with { CutSizeArticleCount = cutSizes.Rows.Count };
            }
            response = response with { Approvals = await dashboardRepository.GetPendingApprovalsAsync(storeId, cancellationToken) };
        }
        else
        {
            if (currentUser.HasPermission(PermissionCodes.Voucher.CashAndBankBalances.View))
            {
                var balances = await cashRepository.GetAsync(today, storeId, cancellationToken);
                response = response with { Cash = new DashboardCashResponse(balances.TotalCashAmount, balances.TotalBankAmount) };
            }
            if (currentUser.HasPermission(PermissionCodes.HumanResources.SalaryPayments.View))
                response = response with { UnpaidSalary = await dashboardRepository.GetUnpaidSalaryAsync(storeId, cancellationToken) };
        }

        return response;
    }
}
