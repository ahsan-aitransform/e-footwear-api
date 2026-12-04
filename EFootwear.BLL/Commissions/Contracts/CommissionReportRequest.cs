namespace EFootwear.BLL.Commissions.Contracts;

/// <summary>Filters of the commission reports (docx 8.14): a store (empty = every store the person may see), one salesman or all, and the dates and times the entries were saved.</summary>
public sealed record CommissionReportRequest(
    Guid? StoreId, Guid? StaffId, DateOnly FromDate, DateOnly ToDate, TimeOnly? FromTime = null, TimeOnly? ToTime = null,
    Guid? CategoryId = null, Guid? BrandId = null, Guid? SeasonId = null, Guid? GenderId = null);
