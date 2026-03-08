using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TimeGuard.Common;

namespace TimeGuard.Service;

public sealed class TimeGuardWorker(
    ILogger<TimeGuardWorker> logger,
    TimeGuardDataStore dataStore) : BackgroundService
{
    private static readonly TimeSpan MaintenanceInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StatePersistInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RulesFileCheckInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan WatcherRetryInterval = TimeSpan.FromSeconds(30);

    private readonly object _gate = new();
    private readonly Dictionary<string, ProcessRule> _rulesByKey =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<ProcessRule>> _rulesByName =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, TrackedProcess> _trackedByPid = new();

    private UsageState _usageState = new();
    private DateTime _lastPersistLocal = DateTime.MinValue;
    private DateTime _lastRulesCheckLocal = DateTime.MinValue;
    private DateTime _lastWatcherRetryLocal = DateTime.MinValue;
    private DateTime _rulesFileLastWriteUtc = DateTime.MinValue;
    private bool _stateDirty;
    private ProcessEventWatcher? _watcher;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Starting TimeGuard service.");

        try
        {
            dataStore.EnsureDataDirectory();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Cannot create data directory at {DataDirectory}.", dataStore.BaseDirectory);
            return;
        }

        lock (_gate)
        {
            LoadRulesLocked();
            LoadStateLocked();
            RestoreTrackedProcessesFromStateLocked(DateTime.Now);
            PersistStateLocked(force: true);
        }

        // Reconcile against currently running processes so service restarts do not lose today's runtime.
        BootstrapRunningProcesses(includeRetroactiveAccounting: true);
        TryStartWatcher();

        using var timer = new PeriodicTimer(MaintenanceInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                RunMaintenanceTick();
            }
        }
        catch (OperationCanceledException)
        {
            // Normal service stop path.
        }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Stopping TimeGuard service.");
        DisposeWatcher();

        lock (_gate)
        {
            PersistStateLocked(force: true);
        }

        return base.StopAsync(cancellationToken);
    }

    private void RunMaintenanceTick()
    {
        var now = DateTime.Now;
        var killDecisions = new List<KillDecision>();
        var shouldBootstrap = false;

        lock (_gate)
        {
            if (now - _lastRulesCheckLocal >= RulesFileCheckInterval)
            {
                ReloadRulesIfChangedLocked();
                _lastRulesCheckLocal = now;
            }

            if (EnsureCurrentDateLocked(now))
            {
                shouldBootstrap = true;
                logger.LogInformation("Daily runtime counters reset for {Date}.", _usageState.LocalDate);
            }

            foreach (var tracked in _trackedByPid.Values.ToList())
            {
                AccountElapsedLocked(tracked, now);

                if (!_rulesByKey.TryGetValue(tracked.RuleKey, out var rule))
                {
                    _trackedByPid.Remove(tracked.ProcessId);
                    _stateDirty = true;
                    continue;
                }

                if (!ProcessCatalog.IsProcessInstanceRunning(
                        tracked.ProcessId,
                        tracked.ProcessStartUtcTicks))
                {
                    _trackedByPid.Remove(tracked.ProcessId);
                    _stateDirty = true;
                    continue;
                }

                if (!rule.AllowedDays.Contains(now.DayOfWeek))
                {
                    killDecisions.Add(
                        new KillDecision(
                            tracked.ProcessId,
                            $"Blocked on {now:dddd}."));
                    continue;
                }

                if (GetUsedMinutesLocked(rule.RuleKey) >= rule.DailyLimitMinutes)
                {
                    killDecisions.Add(
                        new KillDecision(
                            tracked.ProcessId,
                            $"Daily limit of {rule.DailyLimitMinutes} minutes reached."));
                }
            }

            PersistStateLocked(force: false);
        }

        foreach (var decision in DistinctByProcessId(killDecisions))
        {
            TryTerminateProcess(decision.ProcessId, decision.Reason);
        }

        if (shouldBootstrap)
        {
            BootstrapRunningProcesses(includeRetroactiveAccounting: true);
        }

        if (_watcher is null && now - _lastWatcherRetryLocal >= WatcherRetryInterval)
        {
            _lastWatcherRetryLocal = now;
            TryStartWatcher();
        }
    }

    private void TryStartWatcher()
    {
        if (_watcher is not null)
        {
            return;
        }

        try
        {
            var watcher = new ProcessEventWatcher(logger);
            watcher.ProcessStarted += OnProcessStarted;
            watcher.ProcessStopped += OnProcessStopped;
            watcher.Start();

            _watcher = watcher;
            logger.LogInformation("WMI process event watchers started.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to start WMI process watchers; will retry.");
            DisposeWatcher();
        }
    }

    private void DisposeWatcher()
    {
        if (_watcher is null)
        {
            return;
        }

        _watcher.ProcessStarted -= OnProcessStarted;
        _watcher.ProcessStopped -= OnProcessStopped;
        _watcher.Dispose();
        _watcher = null;
    }

    private void OnProcessStarted(ProcessEventInfo processInfo)
    {
        string? blockReason;
        lock (_gate)
        {
            blockReason = HandleProcessStartLocked(processInfo, includeRetroactiveAccounting: false);
        }

        if (blockReason is not null)
        {
            TryTerminateProcess(processInfo.ProcessId, blockReason);
        }
    }

    private void OnProcessStopped(int processId)
    {
        lock (_gate)
        {
            HandleProcessStopLocked(processId);
        }
    }

    private void BootstrapRunningProcesses(bool includeRetroactiveAccounting)
    {
        IReadOnlyList<ProcessEventInfo> runningProcesses;
        try
        {
            runningProcesses = ProcessCatalog.SnapshotRunningProcesses();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to snapshot running processes.");
            return;
        }

        foreach (var processInfo in runningProcesses)
        {
            string? blockReason;
            lock (_gate)
            {
                blockReason = HandleProcessStartLocked(
                    processInfo,
                    includeRetroactiveAccounting);
            }

            if (blockReason is not null)
            {
                TryTerminateProcess(processInfo.ProcessId, blockReason);
            }
        }
    }

    private string? HandleProcessStartLocked(
        ProcessEventInfo processInfo,
        bool includeRetroactiveAccounting)
    {
        if (processInfo.ProcessId <= 0 || _trackedByPid.ContainsKey(processInfo.ProcessId))
        {
            return null;
        }

        var now = DateTime.Now;
        EnsureCurrentDateLocked(now);

        var rule = ResolveRuleLocked(processInfo);
        if (rule is null)
        {
            return null;
        }

        if (!rule.AllowedDays.Contains(now.DayOfWeek))
        {
            return $"Launch blocked: {rule.ExeName} is not allowed on {now:dddd}.";
        }

        if (includeRetroactiveAccounting)
        {
            var sessionStart = processInfo.StartedLocal ?? now;
            if (sessionStart < now.Date)
            {
                sessionStart = now.Date;
            }

            if (sessionStart < now)
            {
                AddUsageMinutesLocked(rule.RuleKey, (now - sessionStart).TotalMinutes);
            }
        }

        if (GetUsedMinutesLocked(rule.RuleKey) >= rule.DailyLimitMinutes)
        {
            return $"Launch blocked: daily limit of {rule.DailyLimitMinutes} minutes reached.";
        }

        var processStartUtcTicks =
            ProcessCatalog.TryGetProcessStartUtcTicks(processInfo.ProcessId, out var liveStartUtcTicks)
                ? liveStartUtcTicks
                : processInfo.StartedLocal?.ToUniversalTime().Ticks ?? 0;

        _trackedByPid[processInfo.ProcessId] = new TrackedProcess
        {
            ProcessId = processInfo.ProcessId,
            RuleKey = rule.RuleKey,
            ProcessName = processInfo.ProcessName,
            ExecutablePath = processInfo.ExecutablePath,
            ProcessStartUtcTicks = processStartUtcTicks,
            LastAccountedLocal = now
        };

        _stateDirty = true;
        PersistStateLocked(force: true);
        return null;
    }

    private void HandleProcessStopLocked(int processId)
    {
        if (!_trackedByPid.Remove(processId, out var tracked))
        {
            return;
        }

        AccountElapsedLocked(tracked, DateTime.Now);
        _stateDirty = true;
        PersistStateLocked(force: true);
    }

    private void LoadRulesLocked()
    {
        RulesDocument document;
        try
        {
            document = dataStore.LoadRules();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to read rules file at {RulesPath}.", dataStore.RulesFilePath);
            _rulesByKey.Clear();
            _rulesByName.Clear();
            return;
        }

        var normalizedRules = RuleValidator.NormalizeRules(document.Rules, out var warnings);
        foreach (var warning in warnings)
        {
            logger.LogWarning("Rules warning: {Warning}", warning);
        }

        _rulesByKey.Clear();
        _rulesByName.Clear();

        foreach (var rule in normalizedRules)
        {
            _rulesByKey[rule.RuleKey] = rule;

            if (!_rulesByName.TryGetValue(rule.ExeName, out var rulesForName))
            {
                rulesForName = new List<ProcessRule>();
                _rulesByName[rule.ExeName] = rulesForName;
            }

            rulesForName.Add(rule);
        }

        RemoveTrackedProcessesWithoutRulesLocked();
        _rulesFileLastWriteUtc = SafeGetFileWriteTimeUtc(dataStore.RulesFilePath);
        logger.LogInformation("Loaded {RuleCount} valid rules.", _rulesByKey.Count);
    }

    private void ReloadRulesIfChangedLocked()
    {
        var currentWriteTimeUtc = SafeGetFileWriteTimeUtc(dataStore.RulesFilePath);
        if (currentWriteTimeUtc <= _rulesFileLastWriteUtc)
        {
            return;
        }

        LoadRulesLocked();
    }

    private void LoadStateLocked()
    {
        try
        {
            _usageState = dataStore.LoadState();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to read state file at {StatePath}. Starting with empty state.",
                dataStore.StateFilePath);
            _usageState = new UsageState();
        }

        _usageState.UsedMinutesByRule = new Dictionary<string, double>(
            _usageState.UsedMinutesByRule,
            StringComparer.OrdinalIgnoreCase);
        _usageState.ActiveProcesses ??= new List<ActiveProcessState>();

        if (!LocalDateKey.IsValid(_usageState.LocalDate))
        {
            _usageState.LocalDate = LocalDateKey.FromDateTime(DateTime.Now);
            _usageState.UsedMinutesByRule.Clear();
            _usageState.ActiveProcesses.Clear();
            _stateDirty = true;
        }
    }

    private void RestoreTrackedProcessesFromStateLocked(DateTime nowLocal)
    {
        _trackedByPid.Clear();

        if (!string.Equals(
                _usageState.LocalDate,
                LocalDateKey.FromDateTime(nowLocal),
                StringComparison.Ordinal))
        {
            _usageState.LocalDate = LocalDateKey.FromDateTime(nowLocal);
            _usageState.UsedMinutesByRule.Clear();
            _usageState.ActiveProcesses.Clear();
            _stateDirty = true;
            return;
        }

        foreach (var active in _usageState.ActiveProcesses.ToList())
        {
            if (!_rulesByKey.ContainsKey(active.RuleKey))
            {
                _stateDirty = true;
                continue;
            }

            if (!ProcessCatalog.IsProcessInstanceRunning(active.ProcessId, active.ProcessStartUtcTicks))
            {
                _stateDirty = true;
                continue;
            }

            var processInfo = ProcessCatalog.DescribeProcess(active.ProcessId, string.Empty);
            if (active.LastAccountedLocal != default)
            {
                var lastAccounted = active.LastAccountedLocal < nowLocal.Date
                    ? nowLocal.Date
                    : active.LastAccountedLocal > nowLocal
                        ? nowLocal
                        : active.LastAccountedLocal;

                AddUsageMinutesLocked(active.RuleKey, (nowLocal - lastAccounted).TotalMinutes);
            }

            _trackedByPid[active.ProcessId] = new TrackedProcess
            {
                ProcessId = active.ProcessId,
                RuleKey = active.RuleKey,
                ProcessName = processInfo.ProcessName,
                ExecutablePath = processInfo.ExecutablePath,
                ProcessStartUtcTicks =
                    ProcessCatalog.TryGetProcessStartUtcTicks(active.ProcessId, out var liveStartUtcTicks)
                        ? liveStartUtcTicks
                        : active.ProcessStartUtcTicks,
                LastAccountedLocal = nowLocal
            };
            _stateDirty = true;
        }
    }

    private bool EnsureCurrentDateLocked(DateTime nowLocal)
    {
        var todayKey = LocalDateKey.FromDateTime(nowLocal);
        if (string.Equals(_usageState.LocalDate, todayKey, StringComparison.Ordinal))
        {
            return false;
        }

        _usageState.LocalDate = todayKey;
        _usageState.UsedMinutesByRule.Clear();
        _trackedByPid.Clear();
        _usageState.ActiveProcesses.Clear();
        _stateDirty = true;
        PersistStateLocked(force: true);
        return true;
    }

    private void AccountElapsedLocked(TrackedProcess tracked, DateTime nowLocal)
    {
        if (nowLocal <= tracked.LastAccountedLocal)
        {
            return;
        }

        AddUsageMinutesLocked(tracked.RuleKey, (nowLocal - tracked.LastAccountedLocal).TotalMinutes);
        tracked.LastAccountedLocal = nowLocal;
    }

    private void AddUsageMinutesLocked(string ruleKey, double minutesToAdd)
    {
        if (minutesToAdd <= 0 || double.IsNaN(minutesToAdd))
        {
            return;
        }

        var current = GetUsedMinutesLocked(ruleKey);
        _usageState.UsedMinutesByRule[ruleKey] = current + minutesToAdd;
        _stateDirty = true;
    }

    private double GetUsedMinutesLocked(string ruleKey)
    {
        return _usageState.UsedMinutesByRule.TryGetValue(ruleKey, out var usedMinutes)
            ? usedMinutes
            : 0;
    }

    private ProcessRule? ResolveRuleLocked(ProcessEventInfo processInfo)
    {
        if (!string.IsNullOrWhiteSpace(processInfo.ExecutablePath) &&
            _rulesByKey.TryGetValue(processInfo.ExecutablePath, out var ruleByPath))
        {
            return ruleByPath;
        }

        var normalizedName = RuleIdentity.NormalizeProcessName(processInfo.ProcessName);
        if (string.IsNullOrWhiteSpace(normalizedName) ||
            !_rulesByName.TryGetValue(normalizedName, out var rulesByName))
        {
            return null;
        }

        if (rulesByName.Count == 1)
        {
            return rulesByName[0];
        }

        logger.LogWarning(
            "Cannot resolve rule for PID {ProcessId}: multiple rules share process name {ProcessName}.",
            processInfo.ProcessId,
            normalizedName);
        return null;
    }

    private void RemoveTrackedProcessesWithoutRulesLocked()
    {
        var removed = 0;
        foreach (var tracked in _trackedByPid.Values.ToList())
        {
            if (_rulesByKey.ContainsKey(tracked.RuleKey))
            {
                continue;
            }

            _trackedByPid.Remove(tracked.ProcessId);
            removed++;
        }

        if (removed > 0)
        {
            _stateDirty = true;
        }
    }

    private void PersistStateLocked(bool force)
    {
        var now = DateTime.Now;
        if (!force && !_stateDirty)
        {
            return;
        }

        if (!force && now - _lastPersistLocal < StatePersistInterval)
        {
            return;
        }

        _usageState.ActiveProcesses = _trackedByPid.Values
            .Select(
                tracked => new ActiveProcessState
                {
                    ProcessId = tracked.ProcessId,
                    RuleKey = tracked.RuleKey,
                    ProcessStartUtcTicks = tracked.ProcessStartUtcTicks,
                    LastAccountedLocal = tracked.LastAccountedLocal
                })
            .ToList();

        try
        {
            dataStore.SaveState(_usageState);
            _lastPersistLocal = now;
            _stateDirty = false;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to persist state file at {StatePath}.", dataStore.StateFilePath);
        }
    }

    private void TryTerminateProcess(int processId, string reason)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            process.Kill(entireProcessTree: true);
            logger.LogWarning("Terminated PID {ProcessId}. Reason: {Reason}", processId, reason);
        }
        catch (ArgumentException)
        {
            // Process already exited.
        }
        catch (Exception ex) when (
            ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            logger.LogError(ex, "Failed to terminate PID {ProcessId}. Reason: {Reason}", processId, reason);
        }
    }

    private static IEnumerable<KillDecision> DistinctByProcessId(
        IEnumerable<KillDecision> decisions)
    {
        var seen = new HashSet<int>();
        foreach (var decision in decisions)
        {
            if (seen.Add(decision.ProcessId))
            {
                yield return decision;
            }
        }
    }

    private static DateTime SafeGetFileWriteTimeUtc(string path)
    {
        try
        {
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        }
        catch (Exception)
        {
            return DateTime.MinValue;
        }
    }

    private sealed class TrackedProcess
    {
        public int ProcessId { get; init; }

        public string RuleKey { get; init; } = string.Empty;

        public string ProcessName { get; init; } = string.Empty;

        public string ExecutablePath { get; init; } = string.Empty;

        public long ProcessStartUtcTicks { get; init; }

        public DateTime LastAccountedLocal { get; set; }
    }

    private sealed record KillDecision(int ProcessId, string Reason);
}
