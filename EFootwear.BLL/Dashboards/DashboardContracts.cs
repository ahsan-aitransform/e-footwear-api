using EFootwear.BLL.Common;

namespace EFootwear.BLL.Dashboards;

/// <summary>What the posted bills of the period came to. Cost is filled for the company owner only.</summary>
public sealed record DashboardSalesResponse(long NetSalesAmount, long BillCount, long ReturnAmount, long DiscountAmount, long? CostAmount);

public sealed record DashboardStoreSalesResponse(Guid StoreId, string StoreName, long NetSalesAmount, long BillCount);

public sealed record DashboardTopProductResponse(string Key, string Name, decimal NetQuantity, long NetSalesAmount);

/// <summary>The stock in hand now. The value at cost is filled for the company owner only.</summary>
public sealed record DashboardStockResponse(decimal PieceCount, long SaleValueAmount, long? CostValueAmount);

public sealed record DashboardApprovalsResponse(int StockAuditCount, int ClaimCount);

public sealed record DashboardCashResponse(long CashAmount, long BankAmount);

public sealed record DashboardUnpaidSalaryResponse(long Amount, int StaffCount);

/// <summary>The caller's own selling. Commission is empty when the user account is not linked to a staff member.</summary>
public sealed record DashboardOwnSalesResponse(long BillCount, decimal PieceCount, long? CommissionAmount);

/// <summary>Each part is empty when the caller's role does not show it or the caller lacks the permission for it.</summary>
public sealed record DashboardResponse(
    DateOnly FromDate,
    DateOnly ToDate,
    DashboardSalesResponse? Sales,
    IReadOnlyList<DashboardStoreSalesResponse>? StoreSales,
    IReadOnlyList<DashboardTopProductResponse>? TopProducts,
    DashboardStockResponse? Stock,
    int? CutSizeArticleCount,
    DashboardApprovalsResponse? Approvals,
    DashboardCashResponse? Cash,
    DashboardUnpaidSalaryResponse? UnpaidSalary,
    DashboardOwnSalesResponse? OwnSales);

public interface IDashboardRepository
{
    /// <summary>Today in the company's own time zone.</summary>
    Task<DateOnly> GetTodayAsync(CancellationToken cancellationToken);
    Task<DashboardApprovalsResponse> GetPendingApprovalsAsync(Guid? storeId, CancellationToken cancellationToken);
    Task<DashboardUnpaidSalaryResponse> GetUnpaidSalaryAsync(Guid? storeId, CancellationToken cancellationToken);
    Task<DashboardOwnSalesResponse> GetOwnSalesAsync(SavedTimeRange savedRange, Guid? storeId, CancellationToken cancellationToken);
}
