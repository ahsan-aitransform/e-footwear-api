namespace EFootwear.Domain.Core.Settings;

/// <summary>
/// The built-in payment methods, which every company has (it may switch them off). The owner adds more, such as JazzCash; their codes
/// follow <see cref="CustomCodePattern"/>, the same shape sales.payments.method accepts.
/// </summary>
public static class PaymentMethodCodes
{
    public const string Cash = "CASH";
    public const string Card = "CARD";
    public const string BankTransfer = "BANK_TRANSFER";
    public const string Cheque = "CHEQUE";
    public const string Online = "ONLINE";

    /// <summary>All methods, in the order a screen lists them when nothing is configured.</summary>
    public static readonly IReadOnlyList<string> All = [Cash, Card, BankTransfer, Cheque, Online];

    public const string CustomCodePattern = "^[A-Z0-9_]{2,30}$";
}
