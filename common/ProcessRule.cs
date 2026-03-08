using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TimeGuard.Common;

public sealed class ProcessRule
{
    public string ExePath { get; set; } = string.Empty;

    public string ExeName { get; set; } = string.Empty;

    public HashSet<DayOfWeek> AllowedDays { get; set; } = new();

    public int DailyLimitMinutes { get; set; }

    [JsonIgnore]
    public string RuleKey => RuleIdentity.BuildRuleKey(ExePath);
}
