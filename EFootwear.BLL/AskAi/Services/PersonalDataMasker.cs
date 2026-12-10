using System.Text.RegularExpressions;

namespace EFootwear.BLL.AskAi.Services;

/// <summary>
/// Hides personal contact data in anything Ask AI sends to the language model or shows: Pakistani mobile numbers, e-mail addresses and CNIC
/// numbers. The ask_ai views already leave those columns out; this catches the ones typed into free text (a note, a walk-in name).
/// Barcodes and invoice numbers are not touched (they do not have these shapes).
/// </summary>
public static partial class PersonalDataMasker
{
    public const string EmailMask = "[email]";
    public const string PhoneMask = "[phone]";
    public const string CnicMask = "[cnic]";

    public static string Mask(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var masked = Email().Replace(text, EmailMask);
        masked = Cnic().Replace(masked, CnicMask);
        return PakistaniMobileNumber().Replace(masked, PhoneMask);
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    [GeneratedRegex(@"(?<!\d)\d{5}-\d{7}-\d(?!\d)")]
    private static partial Regex Cnic();

    [GeneratedRegex(@"(?<![\d+])(?:\+?92|0092|0)[\s-]?3\d{2}[\s-]?\d{7}(?!\d)")]
    private static partial Regex PakistaniMobileNumber();
}
