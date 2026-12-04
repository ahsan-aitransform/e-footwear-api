namespace EFootwear.BLL.Common;

/// <summary>The product lists a report can be narrowed by; each is optional.</summary>
public sealed record ProductAttributeFilter(Guid? CategoryId = null, Guid? BrandId = null, Guid? SeasonId = null, Guid? GenderId = null);
