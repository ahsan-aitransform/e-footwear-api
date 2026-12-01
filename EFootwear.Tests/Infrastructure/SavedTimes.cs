namespace EFootwear.Tests.Infrastructure;

/// <summary>
/// The reports go by the date and time a record was saved. Tests date their records in fixed months, so this makes every record of a company look saved at
/// noon (company time) of its own business date.
/// </summary>
public static class SavedTimes
{
    public static Task SaveRecordsOnTheirOwnDatesAsync(this ApiTestEnvironment environment, Guid companyId) =>
        // "replica" switches off the triggers that protect journal entries and posted documents against changes, for this statement only.
        environment.Database.ExecuteAsOwnerAsync($"""
            set session_replication_role = replica;
            update acct.journal_entries set posted_at = (entry_date + time '12:00') at time zone 'Asia/Karachi' where company_id = '{companyId}';
            update inv.documents set created_at = (doc_date + time '12:00') at time zone 'Asia/Karachi' where company_id = '{companyId}';
            update inv.claims set created_at = (claim_date + time '12:00') at time zone 'Asia/Karachi' where company_id = '{companyId}';
            update hr.commission_entries set created_at = (sale_date + time '12:00') at time zone 'Asia/Karachi' where company_id = '{companyId}';
            set session_replication_role = default;
            """);
}
