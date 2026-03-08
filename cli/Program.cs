using System.Globalization;
using TimeGuard.Common;

namespace TimeGuard.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        var dataStore = new TimeGuardDataStore();

        if (args.Length == 0)
        {
            PrintHelp();
            return 1;
        }

        var command = args[0].ToLowerInvariant();
        var commandArgs = args.Skip(1).ToArray();

        return command switch
        {
            "add-rule" => AddRule(commandArgs, dataStore),
            "list-rules" => ListRules(dataStore),
            "remove-rule" => RemoveRule(commandArgs, dataStore),
            "status" => Status(dataStore),
            "help" => PrintHelpAndExit(),
            "--help" => PrintHelpAndExit(),
            "-h" => PrintHelpAndExit(),
            _ => UnknownCommand(command)
        };
    }

    private static int AddRule(string[] args, TimeGuardDataStore dataStore)
    {
        if (!TryReadOption(args, "--exe", out var rawExePath) ||
            !TryReadOption(args, "--days", out var rawDays) ||
            !TryReadOption(args, "--limit", out var rawLimit))
        {
            Console.Error.WriteLine("Missing required options. Use --exe, --days, --limit.");
            return 1;
        }

        if (!RuleIdentity.TryNormalizeExecutablePath(rawExePath, out var normalizedPath, out var pathError))
        {
            Console.Error.WriteLine(pathError);
            return 1;
        }

        if (!DaySetParser.TryParseCsv(rawDays, out var allowedDays, out var dayError))
        {
            Console.Error.WriteLine(dayError);
            return 1;
        }

        if (!int.TryParse(rawLimit, NumberStyles.Integer, CultureInfo.InvariantCulture, out var limitMinutes) ||
            limitMinutes <= 0)
        {
            Console.Error.WriteLine("Limit must be a positive integer number of minutes.");
            return 1;
        }

        var rules = LoadNormalizedRules(dataStore, out var warnings);
        PrintWarnings(warnings);

        var ruleKey = RuleIdentity.BuildRuleKey(normalizedPath);
        if (rules.Any(rule => string.Equals(rule.RuleKey, ruleKey, StringComparison.OrdinalIgnoreCase)))
        {
            Console.Error.WriteLine("A rule for this executable already exists.");
            return 1;
        }

        rules.Add(
            new ProcessRule
            {
                ExePath = normalizedPath,
                ExeName = RuleIdentity.NormalizeProcessName(Path.GetFileName(normalizedPath)),
                AllowedDays = allowedDays,
                DailyLimitMinutes = limitMinutes
            });

        var updatedDocument = new RulesDocument
        {
            Rules = rules.OrderBy(rule => rule.ExePath, StringComparer.OrdinalIgnoreCase).ToList()
        };

        try
        {
            dataStore.SaveRules(updatedDocument);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to save rules: {ex.Message}");
            return 1;
        }

        Console.WriteLine("Rule added.");
        Console.WriteLine($"Exe:   {normalizedPath}");
        Console.WriteLine($"Days:  {DaySetParser.ToCsv(allowedDays)}");
        Console.WriteLine($"Limit: {limitMinutes} minutes/day");
        return 0;
    }

    private static int ListRules(TimeGuardDataStore dataStore)
    {
        var rules = LoadNormalizedRules(dataStore, out var warnings);
        PrintWarnings(warnings);

        if (rules.Count == 0)
        {
            Console.WriteLine("No rules configured.");
            return 0;
        }

        Console.WriteLine($"Rules ({rules.Count}):");
        foreach (var rule in rules.OrderBy(rule => rule.ExePath, StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine(
                $"- {rule.ExePath} | days={DaySetParser.ToCsv(rule.AllowedDays)} | limit={rule.DailyLimitMinutes} min");
        }

        return 0;
    }

    private static int RemoveRule(string[] args, TimeGuardDataStore dataStore)
    {
        if (!TryReadOption(args, "--exe", out var rawExePath))
        {
            Console.Error.WriteLine("Missing required option --exe.");
            return 1;
        }

        if (!RuleIdentity.TryNormalizeExecutablePath(rawExePath, out var normalizedPath, out var pathError))
        {
            Console.Error.WriteLine(pathError);
            return 1;
        }

        var rules = LoadNormalizedRules(dataStore, out var warnings);
        PrintWarnings(warnings);

        var removedCount = rules.RemoveAll(
            rule => string.Equals(rule.RuleKey, normalizedPath, StringComparison.OrdinalIgnoreCase));

        if (removedCount == 0)
        {
            Console.Error.WriteLine("No matching rule found.");
            return 1;
        }

        try
        {
            dataStore.SaveRules(new RulesDocument { Rules = rules });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to save rules: {ex.Message}");
            return 1;
        }

        Console.WriteLine($"Removed rule for {normalizedPath}.");
        return 0;
    }

    private static int Status(TimeGuardDataStore dataStore)
    {
        var rules = LoadNormalizedRules(dataStore, out var warnings);
        PrintWarnings(warnings);

        UsageState state;
        try
        {
            state = dataStore.LoadState();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to read state: {ex.Message}");
            return 1;
        }

        var nowLocal = DateTime.Now;
        var todayKey = LocalDateKey.FromDateTime(nowLocal);
        var isTodayState = string.Equals(state.LocalDate, todayKey, StringComparison.Ordinal);

        Console.WriteLine($"Now (local): {nowLocal:yyyy-MM-dd HH:mm:ss}");
        Console.WriteLine($"State date:  {state.LocalDate}");
        Console.WriteLine($"Rules:       {rules.Count}");

        if (rules.Count == 0)
        {
            return 0;
        }

        Console.WriteLine();
        Console.WriteLine("Per-rule status:");

        foreach (var rule in rules.OrderBy(rule => rule.ExePath, StringComparer.OrdinalIgnoreCase))
        {
            var usedMinutes = isTodayState &&
                              state.UsedMinutesByRule.TryGetValue(rule.RuleKey, out var value)
                ? value
                : 0;
            var activeCount = isTodayState
                ? state.ActiveProcesses.Count(active => string.Equals(
                    active.RuleKey,
                    rule.RuleKey,
                    StringComparison.OrdinalIgnoreCase))
                : 0;

            Console.WriteLine($"- {rule.ExePath}");
            Console.WriteLine(
                $"  allowed={DaySetParser.ToCsv(rule.AllowedDays)} | used={usedMinutes.ToString("F1", CultureInfo.InvariantCulture)}/{rule.DailyLimitMinutes} min | active={activeCount}");
        }

        return 0;
    }

    private static List<ProcessRule> LoadNormalizedRules(
        TimeGuardDataStore dataStore,
        out List<string> warnings)
    {
        RulesDocument document;
        try
        {
            document = dataStore.LoadRules();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to read rules: {ex.Message}");
            warnings = new List<string>();
            return new List<ProcessRule>();
        }

        return RuleValidator.NormalizeRules(document.Rules, out warnings);
    }

    private static void PrintWarnings(IEnumerable<string> warnings)
    {
        foreach (var warning in warnings)
        {
            Console.Error.WriteLine($"warning: {warning}");
        }
    }

    private static bool TryReadOption(string[] args, string optionName, out string value)
    {
        value = string.Empty;

        for (var index = 0; index < args.Length - 1; index++)
        {
            if (!string.Equals(args[index], optionName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            value = args[index + 1];
            return true;
        }

        return false;
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"Unknown command: {command}");
        PrintHelp();
        return 1;
    }

    private static int PrintHelpAndExit()
    {
        PrintHelp();
        return 0;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("TimeGuard CLI");
        Console.WriteLine();
        Console.WriteLine("Commands:");
        Console.WriteLine("  add-rule --exe <path> --days <csv> --limit <minutes>");
        Console.WriteLine("  list-rules");
        Console.WriteLine("  remove-rule --exe <path>");
        Console.WriteLine("  status");
        Console.WriteLine();
        Console.WriteLine("Examples:");
        Console.WriteLine(
            "  TimeGuard.Cli.exe add-rule --exe \"C:\\Path\\eldenring.exe\" --days sat,sun --limit 180");
        Console.WriteLine("  TimeGuard.Cli.exe list-rules");
    }
}
