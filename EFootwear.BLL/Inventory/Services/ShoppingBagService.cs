using EFootwear.BLL.Abstractions;
using EFootwear.BLL.Inventory.Abstractions;
using EFootwear.BLL.Inventory.Contracts;
using EFootwear.Domain.Common;
using EFootwear.Domain.Inventory;
using Microsoft.Extensions.Logging;

namespace EFootwear.BLL.Inventory.Services;

/// <summary>
/// The Shopping Bags screen: the bags each store holds, the bags added, used and left day by day, and putting bags in or taking them out. Taking bags out for a sale is
/// part of posting the sale (SaleInvoicePostingService), not of this service.
/// </summary>
public sealed class ShoppingBagService(
    IShoppingBagRepository repository,
    ICurrentUser currentUser,
    IUnitOfWork unitOfWork,
    ILogger<ShoppingBagService> logger)
{
    public async Task<IReadOnlyList<ShoppingBagStockResponse>> ListStockAsync(CancellationToken cancellationToken) =>
        (await repository.ListStockAsync(cancellationToken)).Where(stock => currentUser.CanAccessStore(stock.StoreId)).ToList();

    public async Task<ShoppingBagDailyResponse> ListDailyAsync(Guid? storeId, DateOnly fromDate, DateOnly toDate, CancellationToken cancellationToken)
    {
        if (storeId is { } id) EnsureStoreAccess(id);
        if (fromDate > toDate)
            throw new DomainException(ErrorKind.Validation, "The To date cannot be before the From date.");
        if (toDate.DayNumber - fromDate.DayNumber >= ShoppingBagRules.MaximumDaysShown)
            throw new DomainException(ErrorKind.Validation, $"Choose at most {ShoppingBagRules.MaximumDaysShown} days.");
        var days = (await repository.ListDaysAsync(storeId, fromDate, toDate, cancellationToken)).Where(day => currentUser.CanAccessStore(day.StoreId)).ToList();
        return new ShoppingBagDailyResponse(days, days.Sum(day => day.Added), days.Sum(day => day.UsedInSales), days.Sum(day => day.Removed));
    }

    public Task<ShoppingBagStockResponse> AddAsync(ChangeShoppingBagStockRequest request, CancellationToken cancellationToken) =>
        ChangeAsync(request, ShoppingBagMovementTypeCodes.Added, cancellationToken);

    public Task<ShoppingBagStockResponse> RemoveAsync(ChangeShoppingBagStockRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Note))
            throw new DomainException(ErrorKind.Validation, "Say why the bags are removed.");
        return ChangeAsync(request, ShoppingBagMovementTypeCodes.Removed, cancellationToken);
    }

    private async Task<ShoppingBagStockResponse> ChangeAsync(ChangeShoppingBagStockRequest request, string movementTypeCode, CancellationToken cancellationToken)
    {
        EnsureStoreAccess(request.StoreId);
        ShoppingBagRules.EnsureStockChangeIsValid(request.Quantity);
        if (request.ClientTransactionId == Guid.Empty)
            throw new DomainException(ErrorKind.Validation, "The request needs a client transaction id (a new Guid, sent again unchanged on a retry).");
        var note = request.Note?.Trim();
        if (note?.Length > ShoppingBagRules.NoteMaximumLength)
            throw new DomainException(ErrorKind.Validation, $"The note can be at most {ShoppingBagRules.NoteMaximumLength} characters.");

        var store = (await repository.ListStockAsync(cancellationToken)).FirstOrDefault(stock => stock.StoreId == request.StoreId)
                    ?? throw new DomainException(ErrorKind.NotFound, "The store was not found or is not active.");
        var signedQuantity = movementTypeCode == ShoppingBagMovementTypeCodes.Removed ? -request.Quantity : request.Quantity;
        var quantityOnHand = await repository.PostMoveAsync(request.StoreId, movementTypeCode, signedQuantity, null, note, request.ClientTransactionId, cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        logger.LogInformation("{Quantity} shopping bags ({MovementType}) in store {StoreId} of company {CompanyId} by user {UserId}, {QuantityOnHand} left",
            signedQuantity, movementTypeCode, request.StoreId, currentUser.CompanyId, currentUser.UserId, quantityOnHand);
        return store with { QuantityOnHand = quantityOnHand };
    }

    private void EnsureStoreAccess(Guid storeId)
    {
        if (storeId == Guid.Empty || !currentUser.CanAccessStore(storeId))
            throw new DomainException(ErrorKind.Forbidden, "You cannot work in this store.", ErrorCodes.Forbidden);
    }
}
