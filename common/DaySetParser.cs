using System;
using System.Collections.Generic;
using System.Linq;

namespace TimeGuard.Common;

public static class DaySetParser
{
    private static readonly Dictionary<string, DayOfWeek> DayMap =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["mon"] = DayOfWeek.Monday,
            ["monday"] = DayOfWeek.Monday,
            ["tue"] = DayOfWeek.Tuesday,
            ["tues"] = DayOfWeek.Tuesday,
            ["tuesday"] = DayOfWeek.Tuesday,
            ["wed"] = DayOfWeek.Wednesday,
            ["wednesday"] = DayOfWeek.Wednesday,
            ["thu"] = DayOfWeek.Thursday,
            ["thurs"] = DayOfWeek.Thursday,
            ["thursday"] = DayOfWeek.Thursday,
            ["fri"] = DayOfWeek.Friday,
            ["friday"] = DayOfWeek.Friday,
            ["sat"] = DayOfWeek.Saturday,
            ["saturday"] = DayOfWeek.Saturday,
            ["sun"] = DayOfWeek.Sunday,
            ["sunday"] = DayOfWeek.Sunday
        };

    private static readonly DayOfWeek[] DisplayOrder =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday
    ];

    public static bool TryParseCsv(
        string? rawDays,
        out HashSet<DayOfWeek> days,
        out string error)
    {
        days = new HashSet<DayOfWeek>();
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(rawDays))
        {
            error = "Allowed days cannot be empty.";
            return false;
        }

        var tokens = rawDays
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        foreach (var token in tokens)
        {
            if (!DayMap.TryGetValue(token, out var day))
            {
                error = $"Invalid day token '{token}'. Use values like mon,tue,sat.";
                return false;
            }

            days.Add(day);
        }

        if (days.Count == 0)
        {
            error = "At least one day must be provided.";
            return false;
        }

        return true;
    }

    public static string ToCsv(IEnumerable<DayOfWeek> days)
    {
        var shortNames = new Dictionary<DayOfWeek, string>
        {
            [DayOfWeek.Monday] = "mon",
            [DayOfWeek.Tuesday] = "tue",
            [DayOfWeek.Wednesday] = "wed",
            [DayOfWeek.Thursday] = "thu",
            [DayOfWeek.Friday] = "fri",
            [DayOfWeek.Saturday] = "sat",
            [DayOfWeek.Sunday] = "sun"
        };

        return string.Join(
            ",",
            DisplayOrder.Where(days.Contains).Select(day => shortNames[day]));
    }
}
