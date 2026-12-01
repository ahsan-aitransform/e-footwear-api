using E_Footwear_Api.Authorization;
using E_Footwear_Api.Routing;
using EFootwear.BLL.Accounting.Contracts;
using EFootwear.BLL.Accounting.Services;
using EFootwear.BLL.Common;
using EFootwear.Domain.Security.Permissions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace E_Footwear_Api.Controllers.Accounting;

/// <summary>
/// Account Ledger, Account Balance, Trial Balance and General Journal (docx 8.1 to 8.3, 8.28). Read-only. The queries
/// check the legacy REPORT_ACCOUNTS code inside the database, so every report requires it together with the permission of its screen.
/// Leaving <c>storeId</c> empty means "all stores the caller may see".
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.CompanyUserOnly)]
[Route(ApiRoutes.AccountReports.Root)]
public sealed class AccountReportsController(AccountReportService accountReportService) : ControllerBase
{
    [HttpGet(ApiRoutes.AccountReports.Accounts)]
    [RequirePermission(PermissionCodes.Reports.AccountLedger.View)]
    public async Task<ActionResult<IReadOnlyList<AccountLookupItemResponse>>> SearchAccounts(
        [FromQuery] string? searchText, [FromQuery] string? mainTypeCode, [FromQuery] string? groupCode, [FromQuery] Guid? storeId, CancellationToken cancellationToken) =>
        Ok(await accountReportService.SearchAccountsAsync(searchText, mainTypeCode, groupCode, storeId, cancellationToken));

    [HttpGet(ApiRoutes.AccountReports.BalanceTypes)]
    [RequirePermission(PermissionCodes.Reports.AccountBalance.View)]
    public async Task<ActionResult<IReadOnlyList<AccountBalanceTypeOptionResponse>>> ListBalanceTypeOptions(
        [FromQuery] Guid? storeId, CancellationToken cancellationToken) =>
        Ok(await accountReportService.ListBalanceTypeOptionsAsync(storeId, cancellationToken));

    [HttpGet(ApiRoutes.AccountReports.Ledger)]
    [RequirePermission(PermissionCodes.Reports.AccountLedger.View)]
    [RequirePermission(PermissionCodes.RestrictedOperations.Reporting.ReportAccounts)]
    public async Task<ActionResult<AccountLedgerResponse>> GetLedger(
        [FromQuery] Guid? accountId, [FromQuery] string? accountCode, [FromQuery] DateOnly fromDate, [FromQuery] DateOnly toDate,
        [FromQuery] TimeOnly? fromTime, [FromQuery] TimeOnly? toTime, [FromQuery] Guid? storeId, [FromQuery] bool includeDescriptions,
        [FromQuery] PageRequest pageRequest, CancellationToken cancellationToken) =>
        Ok(await accountReportService.GetLedgerAsync(accountId, accountCode, fromDate, toDate, fromTime, toTime, storeId, includeDescriptions, pageRequest, cancellationToken));

    [HttpGet(ApiRoutes.AccountReports.Balances)]
    [RequirePermission(PermissionCodes.Reports.AccountBalance.View)]
    [RequirePermission(PermissionCodes.RestrictedOperations.Reporting.ReportAccounts)]
    public async Task<ActionResult<AccountBalanceReportResponse>> GetAccountBalances(
        [FromQuery] DateOnly asOfDate, [FromQuery] TimeOnly? asOfTime, [FromQuery] Guid? storeId, [FromQuery] string accountTypeFilter,
        [FromQuery] string? amountTypeFilter, CancellationToken cancellationToken) =>
        Ok(await accountReportService.GetAccountBalancesAsync(asOfDate, asOfTime, storeId, accountTypeFilter, amountTypeFilter, cancellationToken));

    [HttpGet(ApiRoutes.AccountReports.TrialBalance)]
    [RequirePermission(PermissionCodes.Reports.TrialBalance.View)]
    [RequirePermission(PermissionCodes.RestrictedOperations.Reporting.ReportAccounts)]
    public async Task<ActionResult<TrialBalanceResponse>> GetTrialBalance(
        [FromQuery] DateOnly asOfDate, [FromQuery] TimeOnly? asOfTime, [FromQuery] Guid? storeId, [FromQuery] bool includeZeroBalances,
        CancellationToken cancellationToken) =>
        Ok(await accountReportService.GetTrialBalanceAsync(asOfDate, asOfTime, storeId, includeZeroBalances, cancellationToken));

    [HttpGet(ApiRoutes.AccountReports.GeneralJournal)]
    [RequirePermission(PermissionCodes.Reports.GeneralJournal.View)]
    [RequirePermission(PermissionCodes.RestrictedOperations.Reporting.ReportAccounts)]
    public async Task<ActionResult<GeneralJournalResponse>> GetGeneralJournal(
        [FromQuery] DateOnly fromDate, [FromQuery] DateOnly toDate, [FromQuery] TimeOnly? fromTime, [FromQuery] TimeOnly? toTime,
        [FromQuery] Guid? storeId, [FromQuery] string? typeCode, [FromQuery] PageRequest pageRequest, CancellationToken cancellationToken) =>
        Ok(await accountReportService.GetGeneralJournalAsync(fromDate, toDate, fromTime, toTime, storeId, typeCode, pageRequest, cancellationToken));
}
