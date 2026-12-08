using System.Text.RegularExpressions;
using EFootwear.Domain.Common;

namespace EFootwear.Domain.Core.Settings;

public static class PaymentMethodsSettingsRules
{
    /// <summary>
    /// Every code appears once. A missing built-in method is an error (it is not added silently); a method the owner created needs a
    /// name, and may be left out of the list to remove it.
    /// </summary>
    public static PaymentMethodsSettings Normalize(PaymentMethodsSettings settings)
    {
        var methods = settings.Methods ?? [];
        var duplicates = methods.GroupBy(method => method.Code?.Trim()).Where(group => group.Count() > 1).Select(group => group.Key).ToList();
        if (duplicates.Count > 0)
            throw new DomainException(ErrorKind.Validation, $"Payment method listed twice: {string.Join(", ", duplicates)}.");

        var normalized = methods.Select(method =>
        {
            var code = method.Code?.Trim() ?? "";
            var isBuiltIn = PaymentMethodCodes.All.Contains(code);
            if (!isBuiltIn && (!Regex.IsMatch(code, PaymentMethodCodes.CustomCodePattern) || string.IsNullOrWhiteSpace(method.DisplayNameEnglish)))
                throw new DomainException(ErrorKind.Validation,
                    "A new payment method needs a name and a code of 2 to 30 capital letters, digits or underscores.");
            if (method.SortOrder < 0 || method.SortOrder > SettingsLimits.PaymentMethodSortOrderMaximum)
                throw new DomainException(ErrorKind.Validation,
                    $"Sort order must be between 0 and {SettingsLimits.PaymentMethodSortOrderMaximum}.");
            return new PaymentMethodSetting(code, method.IsEnabled,
                SettingsValueNormalizer.NormalizeOptionalText(method.DisplayNameEnglish, SettingsLimits.PaymentMethodDisplayNameMaximumLength, "Payment method name"),
                SettingsValueNormalizer.NormalizeOptionalText(method.DisplayNameUrdu, SettingsLimits.PaymentMethodDisplayNameMaximumLength, "Payment method name (Urdu)"),
                method.SortOrder);
        }).ToList();

        var missing = PaymentMethodCodes.All.Where(code => normalized.All(method => method.Code != code)).ToList();
        if (missing.Count > 0)
            throw new DomainException(ErrorKind.Validation, $"Payment methods missing from the list: {string.Join(", ", missing)}.");
        var repeatedName = normalized.Where(method => method.DisplayNameEnglish is not null)
            .GroupBy(method => method.DisplayNameEnglish!, StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1);
        if (repeatedName is not null)
            throw new DomainException(ErrorKind.Validation, $"Two payment methods are named {repeatedName.Key}.");
        return new PaymentMethodsSettings(normalized.OrderBy(method => method.SortOrder).ThenBy(method => method.Code, StringComparer.Ordinal).ToList());
    }

    /// <summary>The list shown when a company has configured nothing: the built-in methods and the two common mobile wallets, switched on.</summary>
    public static PaymentMethodsSettings DefaultWhenNotConfigured() => new(
        PaymentMethodCodes.All.Select((code, index) => new PaymentMethodSetting(code, true, null, null, index))
            .Append(new PaymentMethodSetting("JAZZCASH", true, "JazzCash", null, PaymentMethodCodes.All.Count))
            .Append(new PaymentMethodSetting("EASYPAISA", true, "EasyPaisa", null, PaymentMethodCodes.All.Count + 1))
            .ToList());
}
