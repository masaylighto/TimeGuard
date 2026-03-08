using System;
using System.IO;

namespace TimeGuard.Common;

public static class RuleIdentity
{
    public static bool TryNormalizeExecutablePath(
        string? rawPath,
        out string normalizedPath,
        out string error)
    {
        normalizedPath = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            error = "Executable path cannot be empty.";
            return false;
        }

        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(rawPath.Trim().Trim('"'));
            var fullPath = Path.GetFullPath(expanded).Trim();

            if (!fullPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                error = "Executable path must point to a .exe file.";
                return false;
            }

            normalizedPath = fullPath.ToLowerInvariant();
            return true;
        }
        catch (Exception ex) when (
            ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"Invalid executable path: {ex.Message}";
            return false;
        }
    }

    public static string NormalizeExecutablePathOrEmpty(string? rawPath)
    {
        return TryNormalizeExecutablePath(rawPath, out var normalizedPath, out _)
            ? normalizedPath
            : string.Empty;
    }

    public static string NormalizeProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return string.Empty;
        }

        var trimmed = processName.Trim().Trim('"').ToLowerInvariant();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : $"{trimmed}.exe";
    }

    public static string BuildRuleKey(string normalizedExecutablePath)
    {
        return normalizedExecutablePath.ToLowerInvariant();
    }
}
