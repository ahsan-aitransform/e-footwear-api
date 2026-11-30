namespace EFootwear.BLL.Catalogue.Contracts;

/// <summary>A price band as a choice in a filter: its name and its range of list prices.</summary>
public sealed record PriceBandOptionResponse(Guid Id, string Name, long MinimumPrice, long? MaximumPrice);
