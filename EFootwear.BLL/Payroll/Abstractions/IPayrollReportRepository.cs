using EFootwear.BLL.Payroll.Contracts;

namespace EFootwear.BLL.Payroll.Abstractions;

/// <summary>The Staff Salary report. Plain reads over the salary sheet tables; row-level security limits them to the caller's stores.</summary>
public interface IPayrollReportRepository
{
    Task<StaffSalaryReportResponse> GetStaffSalaryReportAsync(StaffSalaryReportRequest request, int rowLimit, CancellationToken cancellationToken);
}
