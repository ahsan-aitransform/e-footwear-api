namespace EFootwear.DAL.Catalogue.Repositories;

/// <summary>
/// A price band is an attribute of a size: the band its company list sale price (catalog.variant_prices.sale_price) falls in. It is worked out when
/// read, so it follows every price change and every change of the band ranges. The database refuses overlapping ranges, so a size has at most one band.
/// A store price does not move a size to another band. Both fragments expect the list price row under the alias "vp".
/// </summary>
internal static class PriceBandSql
{
    /// <summary>Joins the size's band as "pb"; its columns are null when no band covers the price.</summary>
    public static string Join => "left join catalog.price_bands pb on pb.company_id = vp.company_id and not pb.is_deleted and " + Covers("pb");

    /// <summary>True for a size in any of the bands; the parameter holds the band ids as an array.</summary>
    public static string IsInAny(string bandIdsParameter) =>
        "exists (select 1 from catalog.price_bands fb where fb.company_id = vp.company_id and not fb.is_deleted"
        + $" and fb.id = any({bandIdsParameter}) and {Covers("fb")})";

    private static string Covers(string band) => $"vp.sale_price >= {band}.min_price and ({band}.max_price is null or vp.sale_price <= {band}.max_price)";
}
