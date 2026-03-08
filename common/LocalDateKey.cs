using System;
using System.Globalization;

namespace TimeGuard.Common;

public static class LocalDateKey
{
    public static string FromDateTime(DateTime localTime)
    {
        return localTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static bool IsValid(string? dateKey)
    {
        if (string.IsNullOrWhiteSpace(dateKey))
        {
            return false;
        }

        return DateOnly.TryParseExact(
            dateKey,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out _);
    }
}
