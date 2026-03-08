using System;
using System.IO;

namespace TimeGuard.Common;

public static class TimeGuardPaths
{
    private const string ProductFolderName = "TimeGuard";

    public static string ResolveBaseDirectory(string? overrideDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
        {
            return overrideDirectory;
        }

        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        return Path.Combine(programData, ProductFolderName);
    }
}
