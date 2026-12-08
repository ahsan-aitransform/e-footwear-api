namespace EFootwear.BLL.Commissions.Contracts;

/// <summary>
/// The plan one staff member earns by today in one role (SALESMAN for everyone, MANAGER also for store managers), chosen the way a sale chooses it.
/// The plan fields are empty when no plan applies. <c>IsNamedInPlan</c> is false for a plan that is open to everybody of the role.
/// </summary>
public sealed record CommissionStaffPlanResponse(
    Guid StaffId, string StaffCode, string StaffName, string? Designation, Guid StoreId, string StoreName, string RoleCode,
    Guid? PlanId, string? PlanName, string? CalculationTypeCode, decimal? DefaultRate, long? DefaultFixedAmountPerPiece,
    DateOnly? ValidFrom, DateOnly? ValidTo, bool IsNamedInPlan, int RuleCount);
