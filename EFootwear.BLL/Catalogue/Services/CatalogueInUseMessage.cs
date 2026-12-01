using EFootwear.BLL.Common;
using EFootwear.Domain.Catalogue;
using EFootwear.Domain.Common;

namespace EFootwear.BLL.Catalogue.Services;

/// <summary>
/// The refusal to delete a product or remove a size that records still point at, in the words of the person who asked: what kind of records
/// hold it, and what to do instead. The database tables are not named.
/// </summary>
internal static class CatalogueInUseMessage
{
    // The schema of a table says what kind of record it holds. The order here is the order they are named in.
    private static readonly (string TablePrefix, string RecordKind)[] RecordKinds =
    [
        ("sales.", "sales"), ("inv.", "stock"), ("purch.", "purchase"), ("promo.", "promotion"),
    ];

    private const string OtherRecordKind = "other";

    public static DomainException ProductCannotBeDeleted(string productCode, string productName, string statusCode, IReadOnlyList<RowUsageResponse> usages) =>
        Refusal($"Product {productCode} \"{productName}\" cannot be deleted because it is used in {DescribeRecords(usages)} records. "
                + (statusCode == ProductStatusCodes.Inactive ? "It is already Inactive, so it cannot be sold." : "Set it to Inactive instead."));

    public static DomainException SizeCannotBeRemoved(string productCode, string sizeCode, string statusCode, IReadOnlyList<RowUsageResponse> usages) =>
        Refusal($"Size {sizeCode} of product {productCode} cannot be removed because it is used in {DescribeRecords(usages)} records. "
                + (statusCode == ProductStatusCodes.Inactive ? "Keep it on the product: it is already Inactive, so it cannot be sold." : "Set this size to Inactive instead."));

    private static DomainException Refusal(string message) => new(ErrorKind.Conflict, message, ErrorCodes.RecordInUse);

    // "sales", "sales and stock", "sales, stock and purchase"
    private static string DescribeRecords(IReadOnlyList<RowUsageResponse> usages)
    {
        var kinds = usages
            .Select(usage => Array.FindIndex(RecordKinds, kind => usage.TableName.StartsWith(kind.TablePrefix, StringComparison.Ordinal)))
            .Select(index => index < 0 ? RecordKinds.Length : index)
            .Distinct()
            .Order()
            .Select(index => index < RecordKinds.Length ? RecordKinds[index].RecordKind : OtherRecordKind)
            .ToList();
        return kinds.Count == 1 ? kinds[0] : string.Join(", ", kinds.Take(kinds.Count - 1)) + " and " + kinds[^1];
    }
}
