using System;
using System.Collections.Generic;

namespace TimeGuard.Common;

public sealed class UsageState
{
    public string LocalDate { get; set; } = LocalDateKey.FromDateTime(DateTime.Now);

    public Dictionary<string, double> UsedMinutesByRule { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    public List<ActiveProcessState> ActiveProcesses { get; set; } = new();
}

public sealed class ActiveProcessState
{
    public int ProcessId { get; set; }

    public string RuleKey { get; set; } = string.Empty;

    public long ProcessStartUtcTicks { get; set; }

    public DateTime LastAccountedLocal { get; set; }
}
