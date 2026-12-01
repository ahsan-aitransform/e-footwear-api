using System.Globalization;
using EFootwear.Domain.Common;

namespace EFootwear.BLL.Common;

/// <summary>
/// Which records a report covers, by the date and time each was saved, read on the company's own clock. <c>From</c> is the first moment included and
/// <c>Before</c> the first moment left out, both as "yyyy-MM-dd HH:mm:ss" without a time zone (the queries compare them with the saved time converted to
/// the company's time zone); null leaves that side open.
/// </summary>
public sealed record SavedTimeRange(string? From, string? Before)
{
    /// <summary>A date without a time covers the whole day. The To time includes its whole minute.</summary>
    public static SavedTimeRange Create(DateOnly? fromDate, TimeOnly? fromTime, DateOnly? toDate, TimeOnly? toTime)
    {
        DateTime? from = fromDate?.ToDateTime(fromTime ?? TimeOnly.MinValue);
        DateTime? before = toDate?.ToDateTime(toTime ?? new TimeOnly(23, 59)).AddMinutes(1);
        if (from >= before)
            throw new DomainException(ErrorKind.Validation, "The To date and time cannot be before the From date and time.");
        return new SavedTimeRange(Text(from), Text(before));
    }

    /// <summary>Everything saved up to a moment ("as of").</summary>
    public static SavedTimeRange UpTo(DateOnly asOfDate, TimeOnly? asOfTime) => Create(null, null, asOfDate, asOfTime);

    private static string? Text(DateTime? moment) => moment?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
