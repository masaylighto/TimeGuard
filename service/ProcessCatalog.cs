using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using TimeGuard.Common;

namespace TimeGuard.Service;

internal static class ProcessCatalog
{
    public static ProcessEventInfo DescribeProcess(int processId, string processNameHint)
    {
        if (TryReadProcessByPidFromWmi(processId, out var processInfo))
        {
            return processInfo;
        }

        var normalizedName = RuleIdentity.NormalizeProcessName(processNameHint);
        var startLocal = TryGetProcessStartLocal(processId);
        return new ProcessEventInfo(processId, normalizedName, string.Empty, startLocal);
    }

    public static IReadOnlyList<ProcessEventInfo> SnapshotRunningProcesses()
    {
        var processes = new List<ProcessEventInfo>();
        const string query = "SELECT ProcessId, Name, ExecutablePath, CreationDate FROM Win32_Process";

        using var searcher = new ManagementObjectSearcher(query);
        using var results = searcher.Get();
        foreach (ManagementObject row in results)
        {
            var processId = Convert.ToInt32(row["ProcessId"]);
            var processName = RuleIdentity.NormalizeProcessName(Convert.ToString(row["Name"]));
            var executablePath = RuleIdentity.NormalizeExecutablePathOrEmpty(
                Convert.ToString(row["ExecutablePath"]));
            var startedLocal = ParseWmiCreationDate(Convert.ToString(row["CreationDate"]));

            processes.Add(
                new ProcessEventInfo(processId, processName, executablePath, startedLocal));
        }

        return processes;
    }

    public static bool IsProcessInstanceRunning(int processId, long expectedStartUtcTicks)
    {
        if (!TryGetProcessStartUtcTicks(processId, out var liveStartTicks))
        {
            return false;
        }

        return expectedStartUtcTicks <= 0 || expectedStartUtcTicks == liveStartTicks;
    }

    public static bool TryGetProcessStartUtcTicks(int processId, out long startUtcTicks)
    {
        startUtcTicks = 0;

        try
        {
            using var process = Process.GetProcessById(processId);
            startUtcTicks = process.StartTime.ToUniversalTime().Ticks;
            return true;
        }
        catch (Exception ex) when (
            ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            if (!TryReadProcessByPidFromWmi(processId, out var processInfo) ||
                processInfo.StartedLocal is null)
            {
                return false;
            }

            startUtcTicks = processInfo.StartedLocal.Value.ToUniversalTime().Ticks;
            return true;
        }
    }

    private static bool TryReadProcessByPidFromWmi(int processId, out ProcessEventInfo processInfo)
    {
        processInfo = new ProcessEventInfo(processId, string.Empty, string.Empty, null);
        var query =
            $"SELECT ProcessId, Name, ExecutablePath, CreationDate FROM Win32_Process WHERE ProcessId = {processId}";

        try
        {
            using var searcher = new ManagementObjectSearcher(query);
            using var results = searcher.Get();
            foreach (ManagementObject row in results)
            {
                var processName = RuleIdentity.NormalizeProcessName(Convert.ToString(row["Name"]));
                var executablePath = RuleIdentity.NormalizeExecutablePathOrEmpty(
                    Convert.ToString(row["ExecutablePath"]));
                var startedLocal = ParseWmiCreationDate(Convert.ToString(row["CreationDate"]));

                processInfo = new ProcessEventInfo(
                    processId,
                    processName,
                    executablePath,
                    startedLocal);
                return true;
            }
        }
        catch (ManagementException)
        {
            return false;
        }
        catch (InvalidCastException)
        {
            return false;
        }

        return false;
    }

    private static DateTime? ParseWmiCreationDate(string? rawCreationDate)
    {
        if (string.IsNullOrWhiteSpace(rawCreationDate))
        {
            return null;
        }

        try
        {
            var parsed = ManagementDateTimeConverter.ToDateTime(rawCreationDate);
            return parsed.Kind == DateTimeKind.Local ? parsed : parsed.ToLocalTime();
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static DateTime? TryGetProcessStartLocal(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.StartTime;
        }
        catch (Exception ex) when (
            ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }
}
