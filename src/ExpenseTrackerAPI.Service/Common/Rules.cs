using System.Globalization;

namespace ExpenseTrackerAPI.Service.Common;

public static class Money
{
    public const decimal Max = 1_000_000_000m;

    // Returns an error message, or null when the amount is acceptable. Never rounds silently.
    public static string? Validate(decimal? amount)
    {
        if (amount is null or <= 0)
            return "Amount must be more than 0.";
        if (amount > Max)
            return "Amount can't be more than 1,000,000,000.";
        if (decimal.Round(amount.Value, 2) != amount.Value)
            return "Amount can have at most 2 decimal places.";

        return null;
    }
}

public static class EntryDates
{
    public static readonly DateOnly Earliest = new(2000, 1, 1);

    public static string? Validate(DateOnly date, DateOnly today)
    {
        if (date > today)
            return "Date can't be in the future.";
        if (date < Earliest)
            return "Date can't be before 2000-01-01.";

        return null;
    }
}

// A range of days, both ends included.
public readonly record struct DateRange(DateOnly From, DateOnly To)
{
    public const int MaxDays = 366;

    public int Days => To.DayNumber - From.DayNumber + 1;

    // Omitted ends: 'to' is today and 'from' is the first of that month, so no dates at all
    // means this month so far. Returns an error message, or null.
    public static string? Resolve(DateOnly? from, DateOnly? to, DateOnly today, out DateRange range)
    {
        var end = to ?? today;
        range = new DateRange(from ?? new DateOnly(end.Year, end.Month, 1), end);

        if (range.From > range.To)
            return "'from' can't be later than 'to'.";
        if (range.Days > MaxDays)
            return $"The date range can be up to {MaxDays} days.";

        return null;
    }
}

// Months travel and are stored as "yyyy-MM".
public static class Months
{
    public const string InvalidMessage = "Month must look like 2026-12.";

    public static string Of(DateOnly date) => date.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public static bool TryParse(string? value, out DateOnly firstDay) =>
        DateOnly.TryParseExact(value, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out firstDay)
        && firstDay.Year is >= 2000 and <= 2100;
}
