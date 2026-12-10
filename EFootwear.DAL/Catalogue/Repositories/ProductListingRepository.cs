using System.Text;
using EFootwear.BLL.Abstractions;
using EFootwear.BLL.Catalogue.Abstractions;
using EFootwear.BLL.Catalogue.Contracts;
using EFootwear.BLL.Common;
using EFootwear.DAL.Common;
using EFootwear.DAL.Persistence;
using EFootwear.Domain.Catalogue;
using Microsoft.EntityFrameworkCore;

namespace EFootwear.DAL.Catalogue.Repositories;

/// <summary>
/// The read models of the catalogue screens, as set-based SQL. Filters and the sort column are chosen in code from fixed text (a whitelist), and every
/// value travels as a parameter. Stock comes from inv.stock_balances (row-level security hides stores the caller may not see); the discount comes from the
/// pricing engine's promo.effective_prices for the in-store point of sale channel.
/// </summary>
public sealed class ProductListingRepository(DatabaseSession databaseSession, ICurrentUser currentUser) : IProductListingRepository
{
    private const string PointOfSaleChannelSubquery =
        "(select ch.id from integ.channels ch where ch.company_id = v.company_id and ch.kind = 'STORE_POS' and ch.is_active order by ch.code limit 1)";

    private static readonly SortableFields<VariantListRow> SortableVariantFields = new SortableFields<VariantListRow>()
        .Allow("productName", row => row.ProductName)
        .Allow("productCode", row => row.ProductCode)
        .Allow("barcode", row => row.Barcode)
        .Allow("sizeCode", row => row.SizeCode)
        .AllowWithEmptyLast("unit", row => row.UnitName == null, row => row.UnitName)
        .Allow("stock", row => row.StockQuantity)
        .Allow("purchasePrice", row => row.PurchasePrice)
        .Allow("salePrice", row => row.SalePrice)
        .Allow("department", row => row.DepartmentName)
        .Allow("category", row => row.CategoryName)
        .Allow("vendor", row => row.VendorName)
        .AllowWithEmptyLast("brand", row => row.BrandName == null, row => row.BrandName)
        .AllowWithEmptyLast("gender", row => row.GenderName == null, row => row.GenderName)
        .AllowWithEmptyLast("season", row => row.SeasonName == null, row => row.SeasonName)
        .AllowWithEmptyLast("color", row => row.ColorName == null, row => row.ColorName)
        .Allow("status", row => row.Status)
        .AllowWithEmptyLast("priceBand", row => row.PriceBandMinimum == null, row => row.PriceBandMinimum);

    // The columns of Products Stock with Sizes on Multiple Stores. The size is not here: it sorts by two keys (see below).
    private static readonly SortableFields<StockByStoreRow> SortableStockByStoreFields = new SortableFields<StockByStoreRow>()
        .Allow("barcode", row => row.Barcode)
        .Allow("stockQuantity", row => row.StockQuantity)
        .Allow("storeName", row => row.StoreName)
        .Allow("productName", row => row.ProductName);

    private const string SizeSortField = "sizeCode";

    public async Task<PagedResult<ProductVariantListItemResponse>> ListVariantRowsAsync(ProductListFilter filter, PageRequest pageRequest, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var parameters = new SqlParameterList();
        var company = parameters.Add(currentUser.CompanyId);
        var store = filter.StoreId is { } storeId ? parameters.Add(storeId) : null;

        var storePriceJoin = store is null ? "" : $"left join catalog.store_price_overrides so on so.company_id = v.company_id and so.variant_id = v.id and so.store_id = {store}";
        var effectivePriceJoin = store is null ? "" :
            $"left join promo.effective_prices ep on ep.company_id = v.company_id and ep.variant_id = v.id and ep.store_id = {store} and ep.channel_id = {PointOfSaleChannelSubquery}";
        var salePrice = store is null ? "vp.sale_price" : "coalesce(so.sale_price, vp.sale_price)";
        var stockStoreCondition = store is null ? "" : $"and sb.store_id = {store}";
        var discountPercent = store is null ? "null::numeric" : "ep.discount_percent";
        var discountAmount = store is null ? "0::bigint" : "coalesce(ep.discount_amount, 0)";

        var where = new StringBuilder($"v.company_id = {company} and not v.is_deleted and not p.is_deleted");
        if (filter.OnlyActive) where.Append(" and p.status = 'ACTIVE' and v.status = 'ACTIVE'");
        if (filter.DepartmentId is { } departmentId) where.Append($" and p.department_id = {parameters.Add(departmentId)}");
        if (filter.CategoryId is { } categoryId) where.Append($" and p.category_id = {parameters.Add(categoryId)}");
        if (filter.BrandId is { } brandId) where.Append($" and p.brand_id = {parameters.Add(brandId)}");
        if (filter.GenderId is { } genderId) where.Append($" and p.gender_id = {parameters.Add(genderId)}");
        if (filter.SeasonId is { } seasonId) where.Append($" and p.season_id = {parameters.Add(seasonId)}");
        if (filter.ColorId is { } colorId) where.Append($" and v.color_id = {parameters.Add(colorId)}");
        if (filter.PriceBandId is { } priceBandId) where.Append(" and " + PriceBandSql.IsInAny(parameters.Add(new[] { priceBandId })));
        if (pageRequest.SearchText is { } searchText)
            where.Append(" and " + BuildSearchCondition(searchText, parameters));

        var order = SortableVariantFields.Requested(pageRequest, out _)
            .Ascending(row => row.ProductName).Ascending(row => row.ProductId)
            .ThenByNaturalSize(row => row.SizeNumber, row => row.SizeCode).Ascending(row => row.VariantId);

        var rows = databaseContext.Database.SqlQueryRaw<VariantListRow>($"""
            select count(*) over() as "TotalCount", p.id as "ProductId", v.id as "VariantId", p.code as "ProductCode", v.barcode as "Barcode",
                   p.name as "ProductName", p.name_ur as "ProductNameUrdu", u.name as "UnitName", v.size_code as "SizeCode", col.name as "ColorName",
                   coalesce(stock.quantity, 0) as "StockQuantity", stock.average_cost as "AverageCost", vp.purchase_price as "PurchasePrice", {salePrice} as "SalePrice",
                   {discountPercent} as "DiscountPercent", {discountAmount} as "DiscountAmount",
                   d.name as "DepartmentName", c.name as "CategoryName", vn.name as "VendorName", b.name as "BrandName", g.name as "GenderName", s.name as "SeasonName",
                   case when p.status = 'ACTIVE' then v.status else p.status end as "Status",
                   pb.name as "PriceBandName", pb.min_price as "PriceBandMinimum", {NaturalSizeSql.NumberColumn}
            from catalog.variants v
            join catalog.products p on p.company_id = v.company_id and p.id = v.product_id
            join catalog.variant_prices vp on vp.company_id = v.company_id and vp.variant_id = v.id
            {PriceBandSql.Join}
            join master.departments d on d.company_id = p.company_id and d.id = p.department_id
            join master.categories c on c.company_id = p.company_id and c.id = p.category_id
            join contacts.vendors vn on vn.company_id = p.company_id and vn.id = p.vendor_id
            left join master.brands b on b.company_id = p.company_id and b.id = p.brand_id
            left join master.genders g on g.company_id = p.company_id and g.id = p.gender_id
            left join master.seasons s on s.company_id = p.company_id and s.id = p.season_id
            left join master.units u on u.company_id = p.company_id and u.id = p.unit_id
            left join master.colors col on col.company_id = v.company_id and col.id = v.color_id
            {storePriceJoin}
            {effectivePriceJoin}
            left join lateral (select sum(sb.qty_on_hand) as quantity,
                                      cast(round(sum(sb.qty_on_hand * sb.avg_cost) / nullif(sum(sb.qty_on_hand), 0)) as bigint) as average_cost
                                 from inv.stock_balances sb
                               where sb.company_id = v.company_id and sb.variant_id = v.id {stockStoreCondition}) stock on true
            where {where}
            """, parameters.ToArray());

        return await rows.ToCursorPageAsync(order, pageRequest, row => row.TotalCount, ToResponse, cancellationToken);
    }

    public async Task<VariantPriceLookupResponse?> FindPriceLookupAsync(string barcode, Guid? storeId, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var parameters = new SqlParameterList();
        var company = parameters.Add(currentUser.CompanyId);
        var barcodeParameter = parameters.Add(await BarcodeMatching.FindStoredBarcodeAsync(databaseContext, currentUser.CompanyId, barcode, cancellationToken));
        var store = storeId is { } id ? parameters.Add(id) : null;

        var storePriceJoin = store is null ? "" : $"left join catalog.store_price_overrides so on so.company_id = v.company_id and so.variant_id = v.id and so.store_id = {store}";
        var effectivePriceJoin = store is null ? "" :
            $"left join promo.effective_prices ep on ep.company_id = v.company_id and ep.variant_id = v.id and ep.store_id = {store} and ep.channel_id = {PointOfSaleChannelSubquery}";
        var storePrice = store is null ? "vp.sale_price" : "coalesce(so.sale_price, vp.sale_price)";
        var effectivePrice = store is null ? "vp.sale_price" : "coalesce(ep.sale_price, coalesce(so.sale_price, vp.sale_price))";
        var discountAmount = store is null ? "0::bigint" : "coalesce(ep.discount_amount, 0)";
        var discountPercent = store is null ? "null::numeric" : "ep.discount_percent";
        var isConflict = store is null ? "false" : "coalesce(ep.is_conflict, false)";
        var stockStoreCondition = store is null ? "" : $"and sb.store_id = {store}";

        var row = await databaseContext.Database.SqlQueryRaw<PriceLookupRow>($"""
            select v.id as "VariantId", p.id as "ProductId", p.code as "ProductCode", v.barcode as "Barcode", p.name as "ProductName", p.name_ur as "ProductNameUrdu",
                   v.size_code as "SizeCode", col.name as "ColorName", b.name as "BrandName", coalesce(stock.quantity, 0) as "StockQuantity",
                   vp.sale_price as "ListPrice", {storePrice} as "StorePrice", {effectivePrice} as "EffectiveSalePrice",
                   {discountAmount} as "DiscountAmount", {discountPercent} as "DiscountPercent", {isConflict} as "IsPriceInConflict"
            from catalog.variants v
            join catalog.products p on p.company_id = v.company_id and p.id = v.product_id
            join catalog.variant_prices vp on vp.company_id = v.company_id and vp.variant_id = v.id
            left join master.brands b on b.company_id = p.company_id and b.id = p.brand_id
            left join master.colors col on col.company_id = v.company_id and col.id = v.color_id
            {storePriceJoin}
            {effectivePriceJoin}
            left join lateral (select sum(sb.qty_on_hand) as quantity from inv.stock_balances sb
                               where sb.company_id = v.company_id and sb.variant_id = v.id {stockStoreCondition}) stock on true
            where v.company_id = {company} and v.barcode = {barcodeParameter} and not v.is_deleted and not p.is_deleted
            """, parameters.ToArray()).SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : new VariantPriceLookupResponse(row.VariantId, row.ProductId, row.ProductCode, row.Barcode, row.ProductName, row.ProductNameUrdu,
            row.SizeCode, row.ColorName, row.BrandName, row.StockQuantity, row.ListPrice, row.StorePrice, row.EffectiveSalePrice, row.DiscountAmount,
            row.DiscountPercent, row.IsPriceInConflict, storeId);
    }

    public async Task<Guid?> FindProductIdByBarcodeAsync(string barcode, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        var storedBarcode = await BarcodeMatching.FindStoredBarcodeAsync(databaseContext, companyId, barcode, cancellationToken);
        var productId = await databaseContext.ProductVariants.AsNoTracking()
            .Where(variant => variant.CompanyId == companyId && variant.Barcode == storedBarcode && !variant.IsDeleted)
            .Select(variant => (Guid?)variant.ProductId).FirstOrDefaultAsync(cancellationToken);
        if (productId is not null) return productId;

        // a product code means the whole product, however many sizes it has
        var lowerCode = barcode.ToLowerInvariant();
        return await databaseContext.Products.AsNoTracking()
            .Where(product => product.CompanyId == companyId && !product.IsDeleted && product.Code.ToLower() == lowerCode)
            .Select(product => (Guid?)product.Id).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProductLookupResponse>> ListSizesByProductCodeAsync(string productCode, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var companyId = currentUser.CompanyId;
        // A barcode wins over a product code: text that is a size's barcode lists nothing.
        if (await BarcodeMatching.IsBarcodeAsync(databaseContext, companyId, productCode, cancellationToken)) return [];
        var lowerCode = productCode.ToLowerInvariant();
        var rows = await (from variant in databaseContext.ProductVariants.AsNoTracking()
                          join product in databaseContext.Products.AsNoTracking()
                              on new { variant.CompanyId, Id = variant.ProductId } equals new { product.CompanyId, product.Id }
                          where variant.CompanyId == companyId && !variant.IsDeleted && !product.IsDeleted && product.Code.ToLower() == lowerCode
                                && variant.Status == ProductStatusCodes.Active && product.Status == ProductStatusCodes.Active
                          select new { ProductId = product.Id, VariantId = variant.Id, ProductCode = product.Code, ProductName = product.Name, variant.Barcode, variant.SizeCode, variant.ColorId })
            .ToListAsync(cancellationToken);
        var colorIds = rows.Where(row => row.ColorId is not null).Select(row => row.ColorId!.Value).Distinct().ToArray();
        var colors = colorIds.Length == 0 ? [] : await databaseContext.Database.SqlQuery<ColorNameRow>(
            $"select id as \"Id\", name as \"Name\" from master.colors where company_id = {companyId} and id = any({colorIds})").ToListAsync(cancellationToken);
        var colorNames = colors.ToDictionary(color => color.Id, color => color.Name);
        return rows.Select(row => new ProductLookupResponse(row.ProductId, row.VariantId, row.ProductCode, row.ProductName, row.Barcode, row.SizeCode,
                row.ColorId is { } colorId ? colorNames.GetValueOrDefault(colorId) : null, null))
            .OrderBy(size => size.ColorName).ThenBy(size => size.SizeCode.Length).ThenBy(size => size.SizeCode).ToList();
    }

    private sealed class ColorNameRow
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
    }

    public async Task<PagedResult<ProductStockByStoreRowResponse>> ListStockByStoreAsync(ProductStockFilter filter, PageRequest pageRequest, CancellationToken cancellationToken)
    {
        // Only the caller's own stores; the owner has them all.
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var parameters = new SqlParameterList();
        var company = parameters.Add(currentUser.CompanyId);
        var search = "";
        if (pageRequest.SearchText is { } searchText)
        {
            var pattern = parameters.Add(LikePattern.Contains(searchText));
            search = $"and (p.name ilike {pattern} escape '\\' or p.code ilike {pattern} escape '\\' or v.barcode ilike {pattern} escape '\\')";
        }
        var band = filter.PriceBandId is { } priceBandId ? "and " + PriceBandSql.IsInAny(parameters.Add(new[] { priceBandId })) : "";

        var rows = databaseContext.Database.SqlQueryRaw<StockByStoreRow>($"""
            select count(*) over() as "TotalCount", p.id as "ProductId", p.code as "ProductCode", p.name as "ProductName", st.id as "StoreId", st.name as "StoreName",
                   v.size_code as "SizeCode", v.barcode as "Barcode", sb.qty_on_hand as "StockQuantity", pb.name as "PriceBandName",
                   v.id as "VariantId", {NaturalSizeSql.NumberColumn}
            from inv.stock_balances sb
            join catalog.variants v on v.company_id = sb.company_id and v.id = sb.variant_id and not v.is_deleted
            join catalog.products p on p.company_id = v.company_id and p.id = v.product_id and not p.is_deleted
            join core.stores st on st.company_id = sb.company_id and st.id = sb.store_id
            left join catalog.variant_prices vp on vp.company_id = v.company_id and vp.variant_id = v.id
            {PriceBandSql.Join}
            where sb.company_id = {company} and sb.qty_on_hand > 0 and core.store_allowed(sb.store_id) {search} {band}
            """, parameters.ToArray());
        // The requested column first; equal rows, and a list nobody sorted, go by product, store and size.
        var order = SortableStockByStoreFields.Requested(pageRequest, out _);
        if (string.Equals(pageRequest.SortField, SizeSortField, StringComparison.OrdinalIgnoreCase))
            order.Then(row => row.SizeNumber, pageRequest.SortDirection).Then(row => row.SizeCode, pageRequest.SortDirection);   // 7, 8, 9, 10, then L, M, S
        return await rows.ToCursorPageAsync(
            order.Ascending(row => row.ProductName).Ascending(row => row.ProductId).Ascending(row => row.StoreName)
                 .ThenByNaturalSize(row => row.SizeNumber, row => row.SizeCode).Ascending(row => row.VariantId).Ascending(row => row.StoreId),
            pageRequest, row => row.TotalCount, row => new ProductStockByStoreRowResponse(row.ProductId, row.ProductCode, row.ProductName, row.StoreId, row.StoreName,
                                                                          row.SizeCode, row.Barcode, row.StockQuantity, row.PriceBandName), cancellationToken);
    }

    public async Task<PagedResult<ProductReportRowResponse>> ListProductReportAsync(ProductReportFilter filter, PageRequest pageRequest, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var parameters = new SqlParameterList();
        var company = parameters.Add(currentUser.CompanyId);
        var where = new StringBuilder($"p.company_id = {company} and not p.is_deleted");
        if (filter.BrandId is { } brandId) where.Append($" and p.brand_id = {parameters.Add(brandId)}");
        if (filter.SeasonId is { } seasonId) where.Append($" and p.season_id = {parameters.Add(seasonId)}");
        if (filter.CategoryId is { } categoryId) where.Append($" and p.category_id = {parameters.Add(categoryId)}");
        if (filter.GenderId is { } genderId) where.Append($" and p.gender_id = {parameters.Add(genderId)}");
        if (filter.ColorId is { } colorId)
            where.Append($" and exists (select 1 from catalog.variants cv where cv.company_id = p.company_id and cv.product_id = p.id and not cv.is_deleted and cv.color_id = {parameters.Add(colorId)})");
        if (filter.PriceBandId is { } priceBandId) where.Append(" and " + PriceBandSql.IsInAny(parameters.Add(new[] { priceBandId })));
        if (pageRequest.SearchText is { } searchText)
        {
            var pattern = parameters.Add(LikePattern.Contains(searchText));
            where.Append($" and (p.name ilike {pattern} escape '\\' or p.code ilike {pattern} escape '\\')");
        }

        var rows = databaseContext.Database.SqlQueryRaw<ProductReportRow>($"""
            select count(*) over() as "TotalCount", p.id as "ProductId", p.code as "ProductCode", p.name as "ProductName",
                   max(vp.purchase_price) as "PurchasePrice", max(coalesce(so.sale_price, vp.sale_price)) as "SalePrice",
                   vn.name as "VendorName", b.name as "BrandName", s.name as "SeasonName",
                   (select string_agg(distinct col.name, ', ' order by col.name) from catalog.variants cv
                      join master.colors col on col.company_id = cv.company_id and col.id = cv.color_id
                     where cv.company_id = p.company_id and cv.product_id = p.id and not cv.is_deleted) as "ColorName",
                   st.id as "StoreId", st.name as "StoreName", coalesce(sum(sb.qty_on_hand), 0) as "StockQuantity",
                   cast(round(sum(sb.qty_on_hand * sb.avg_cost) / nullif(sum(sb.qty_on_hand), 0)) as bigint) as "AverageCost",
                   string_agg(distinct pb.name, ', ' order by pb.name) as "PriceBandName"
            from catalog.products p
            join catalog.variants v on v.company_id = p.company_id and v.product_id = p.id and not v.is_deleted
            join catalog.variant_prices vp on vp.company_id = v.company_id and vp.variant_id = v.id
            {PriceBandSql.Join}
            join core.stores st on st.company_id = p.company_id and st.is_active and core.store_allowed(st.id)
            left join catalog.store_price_overrides so on so.company_id = v.company_id and so.variant_id = v.id and so.store_id = st.id
            left join inv.stock_balances sb on sb.company_id = v.company_id and sb.variant_id = v.id and sb.store_id = st.id
            left join master.brands b on b.company_id = p.company_id and b.id = p.brand_id
            left join master.seasons s on s.company_id = p.company_id and s.id = p.season_id
            join contacts.vendors vn on vn.company_id = p.company_id and vn.id = p.vendor_id
            where {where}
            group by p.company_id, p.id, p.code, p.name, vn.name, b.name, s.name, st.id, st.name
            """, parameters.ToArray());
        return await rows.ToCursorPageAsync(
            new CursorOrder<ProductReportRow>().Ascending(row => row.ProductName).Ascending(row => row.ProductId).Ascending(row => row.StoreName)
                                               .Ascending(row => row.StoreId),
            pageRequest, row => row.TotalCount, row => new ProductReportRowResponse(row.ProductId, row.ProductCode, row.ProductName, row.PurchasePrice, row.SalePrice, row.VendorName, row.BrandName,
                                                                    row.SeasonName, row.ColorName, row.StoreId, row.StoreName, row.StockQuantity, row.PriceBandName, row.AverageCost), cancellationToken);
    }

    public async Task<BarcodeLabelData?> FindLabelDataAsync(Guid variantId, Guid? storeId, CancellationToken cancellationToken)
    {
        var databaseContext = await databaseSession.GetDatabaseContextAsync(cancellationToken);
        var parameters = new SqlParameterList();
        var company = parameters.Add(currentUser.CompanyId);
        var variant = parameters.Add(variantId);
        var store = storeId is { } id ? parameters.Add(id) : null;
        var storePriceJoin = store is null ? "" : $"left join catalog.store_price_overrides so on so.company_id = v.company_id and so.variant_id = v.id and so.store_id = {store}";
        var salePrice = store is null ? "vp.sale_price" : "coalesce(so.sale_price, vp.sale_price)";

        return await databaseContext.Database.SqlQueryRaw<LabelRow>($"""
            select v.id as "VariantId", v.barcode as "Barcode", p.code as "ProductCode", p.name as "ProductName", p.name_ur as "ProductNameUrdu",
                   v.size_code as "SizeCode", col.name as "ColorName", b.name as "BrandName", {salePrice} as "SalePrice"
            from catalog.variants v
            join catalog.products p on p.company_id = v.company_id and p.id = v.product_id and not p.is_deleted
            join catalog.variant_prices vp on vp.company_id = v.company_id and vp.variant_id = v.id
            left join master.brands b on b.company_id = p.company_id and b.id = p.brand_id
            left join master.colors col on col.company_id = v.company_id and col.id = v.color_id
            {storePriceJoin}
            where v.company_id = {company} and v.id = {variant} and not v.is_deleted
            """, parameters.ToArray())
            .Select(row => new BarcodeLabelData(row.VariantId, row.Barcode, row.ProductCode, row.ProductName, row.ProductNameUrdu, row.SizeCode, row.ColorName,
                                                row.BrandName, row.SalePrice))
            .SingleOrDefaultAsync(cancellationToken);
    }

    private static string BuildSearchCondition(string searchText, SqlParameterList parameters)
    {
        var pattern = parameters.Add(LikePattern.Contains(searchText));
        string Like(string column) => $"{column} ilike {pattern} escape '\\'";

        return "(" + Like("p.name") + " or " + Like("p.code") + " or " + Like("v.barcode") + " or " + Like("p.name_ur") + ")";
    }

    private static ProductVariantListItemResponse ToResponse(VariantListRow row)
    {
        var netPrice = ProductPricingFormulas.NetPrice(row.SalePrice, row.DiscountAmount);
        return new ProductVariantListItemResponse(row.ProductId, row.VariantId, row.ProductCode, row.Barcode, row.ProductName, row.ProductNameUrdu, row.UnitName,
            row.SizeCode, row.ColorName, row.StockQuantity, row.PurchasePrice, row.SalePrice, row.DiscountPercent, row.DiscountAmount, netPrice,
            ProductPricingFormulas.MarginPercent(netPrice, row.PurchasePrice), ProductPricingFormulas.MarkupPercent(netPrice, row.PurchasePrice),
            row.DepartmentName, row.CategoryName, row.VendorName, row.BrandName, row.GenderName, row.SeasonName, row.Status, row.PriceBandName, row.AverageCost);
    }

    private sealed class VariantListRow
    {
        public long? AverageCost { get; set; }
        public decimal? SizeNumber { get; set; }
        public decimal? PriceBandMinimum { get; set; }
        public string? PriceBandName { get; set; }
        public long TotalCount { get; set; }
        public Guid ProductId { get; set; }
        public Guid VariantId { get; set; }
        public string ProductCode { get; set; } = "";
        public string Barcode { get; set; } = "";
        public string ProductName { get; set; } = "";
        public string? ProductNameUrdu { get; set; }
        public string? UnitName { get; set; }
        public string SizeCode { get; set; } = "";
        public string? ColorName { get; set; }
        public decimal StockQuantity { get; set; }
        public long PurchasePrice { get; set; }
        public long SalePrice { get; set; }
        public decimal? DiscountPercent { get; set; }
        public long DiscountAmount { get; set; }
        public string DepartmentName { get; set; } = "";
        public string CategoryName { get; set; } = "";
        public string VendorName { get; set; } = "";
        public string? BrandName { get; set; }
        public string? GenderName { get; set; }
        public string? SeasonName { get; set; }
        public string Status { get; set; } = "";
    }

    private sealed class PriceLookupRow
    {
        public Guid VariantId { get; set; }
        public Guid ProductId { get; set; }
        public string ProductCode { get; set; } = "";
        public string Barcode { get; set; } = "";
        public string ProductName { get; set; } = "";
        public string? ProductNameUrdu { get; set; }
        public string SizeCode { get; set; } = "";
        public string? ColorName { get; set; }
        public string? BrandName { get; set; }
        public decimal StockQuantity { get; set; }
        public long ListPrice { get; set; }
        public long StorePrice { get; set; }
        public long EffectiveSalePrice { get; set; }
        public long DiscountAmount { get; set; }
        public decimal? DiscountPercent { get; set; }
        public bool IsPriceInConflict { get; set; }
    }

    private sealed class StockByStoreRow
    {
        public decimal? SizeNumber { get; set; }
        public Guid VariantId { get; set; }
        public string? PriceBandName { get; set; }
        public long TotalCount { get; set; }
        public Guid ProductId { get; set; }
        public string ProductCode { get; set; } = "";
        public string ProductName { get; set; } = "";
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public string SizeCode { get; set; } = "";
        public string Barcode { get; set; } = "";
        public decimal StockQuantity { get; set; }
    }

    private sealed class ProductReportRow
    {
        public long? AverageCost { get; set; }
        public string? PriceBandName { get; set; }
        public long TotalCount { get; set; }
        public Guid ProductId { get; set; }
        public string ProductCode { get; set; } = "";
        public string ProductName { get; set; } = "";
        public long PurchasePrice { get; set; }
        public long SalePrice { get; set; }
        public string VendorName { get; set; } = "";
        public string? BrandName { get; set; }
        public string? SeasonName { get; set; }
        public string? ColorName { get; set; }
        public Guid StoreId { get; set; }
        public string StoreName { get; set; } = "";
        public decimal StockQuantity { get; set; }
    }

    private sealed class LabelRow
    {
        public Guid VariantId { get; set; }
        public string Barcode { get; set; } = "";
        public string ProductCode { get; set; } = "";
        public string ProductName { get; set; } = "";
        public string? ProductNameUrdu { get; set; }
        public string SizeCode { get; set; } = "";
        public string? ColorName { get; set; }
        public string? BrandName { get; set; }
        public long SalePrice { get; set; }
    }
}
