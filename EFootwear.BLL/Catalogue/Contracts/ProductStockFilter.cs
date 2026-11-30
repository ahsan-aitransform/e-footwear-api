namespace EFootwear.BLL.Catalogue.Contracts;

/// <summary>Products Stock with Sizes On Multiple Stores (docx 4.14) filter: only the sizes of one price band. Optional.</summary>
public sealed record ProductStockFilter(Guid? PriceBandId = null);
