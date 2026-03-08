using System;
using System.Collections.Generic;

namespace TimeGuard.Common;

public static class RuleValidator
{
    public static List<ProcessRule> NormalizeRules(
        IEnumerable<ProcessRule>? sourceRules,
        out List<string> warnings)
    {
        warnings = new List<string>();
        var normalizedRules = new List<ProcessRule>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (sourceRules is null)
        {
            return normalizedRules;
        }

        var ruleIndex = 0;
        foreach (var rawRule in sourceRules)
        {
            ruleIndex++;

            if (!RuleIdentity.TryNormalizeExecutablePath(
                    rawRule.ExePath,
                    out var normalizedPath,
                    out var pathError))
            {
                warnings.Add($"Rule #{ruleIndex} skipped: {pathError}");
                continue;
            }

            if (rawRule.DailyLimitMinutes <= 0)
            {
                warnings.Add($"Rule #{ruleIndex} skipped: limit must be greater than 0.");
                continue;
            }

            var allowedDays = rawRule.AllowedDays is { Count: > 0 }
                ? new HashSet<DayOfWeek>(rawRule.AllowedDays)
                : new HashSet<DayOfWeek>();

            if (allowedDays.Count == 0)
            {
                warnings.Add($"Rule #{ruleIndex} skipped: no allowed days.");
                continue;
            }

            var ruleKey = RuleIdentity.BuildRuleKey(normalizedPath);
            if (!seenKeys.Add(ruleKey))
            {
                warnings.Add($"Rule #{ruleIndex} skipped: duplicate executable path '{normalizedPath}'.");
                continue;
            }

            normalizedRules.Add(new ProcessRule
            {
                ExePath = normalizedPath,
                ExeName = RuleIdentity.NormalizeProcessName(rawRule.ExeName) switch
                {
                    "" => RuleIdentity.NormalizeProcessName(System.IO.Path.GetFileName(normalizedPath)),
                    var normalizedName => normalizedName
                },
                AllowedDays = allowedDays,
                DailyLimitMinutes = rawRule.DailyLimitMinutes
            });
        }

        return normalizedRules;
    }
}
