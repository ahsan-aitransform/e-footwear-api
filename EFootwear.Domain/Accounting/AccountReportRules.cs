
namespace EFootwear.Domain.Accounting;

/// <summary>Limits shared by the account reports (docx 8.1, 8.3) and the dropdowns that feed them.</summary>
public static class AccountReportRules
{
    /// <summary>How many choices a searchable account or contact dropdown returns at most.</summary>
    public const int LookupResultLimit = 50;

    /// <summary>How many accounts are returned at most when nothing is typed: the dropdown then offers the whole chart of accounts.</summary>
    public const int AccountListLimit = 5000;
}
