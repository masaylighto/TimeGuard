using System.Management;
using Microsoft.Extensions.Logging;
using TimeGuard.Common;

namespace TimeGuard.Service;

internal sealed class ProcessEventWatcher : IDisposable
{
    private readonly ILogger _logger;
    private readonly ManagementEventWatcher _startWatcher;
    private readonly ManagementEventWatcher _stopWatcher;
    private bool _isStarted;

    public ProcessEventWatcher(ILogger logger)
    {
        _logger = logger;
        _startWatcher = new ManagementEventWatcher(
            new WqlEventQuery("SELECT * FROM Win32_ProcessStartTrace"));
        _stopWatcher = new ManagementEventWatcher(
            new WqlEventQuery("SELECT * FROM Win32_ProcessStopTrace"));
    }

    public event Action<ProcessEventInfo>? ProcessStarted;

    public event Action<int>? ProcessStopped;

    public void Start()
    {
        if (_isStarted)
        {
            return;
        }

        _startWatcher.EventArrived += OnProcessStarted;
        _stopWatcher.EventArrived += OnProcessStopped;
        _startWatcher.Start();
        _stopWatcher.Start();
        _isStarted = true;
    }

    public void Dispose()
    {
        _startWatcher.EventArrived -= OnProcessStarted;
        _stopWatcher.EventArrived -= OnProcessStopped;

        if (_isStarted)
        {
            SafeStopWatcher(_startWatcher);
            SafeStopWatcher(_stopWatcher);
        }

        _startWatcher.Dispose();
        _stopWatcher.Dispose();
    }

    private void OnProcessStarted(object sender, EventArrivedEventArgs e)
    {
        try
        {
            var processId = Convert.ToInt32(e.NewEvent?["ProcessID"]);
            if (processId <= 0)
            {
                return;
            }

            var processNameHint = RuleIdentity.NormalizeProcessName(
                Convert.ToString(e.NewEvent?["ProcessName"]));
            var processInfo = ProcessCatalog.DescribeProcess(processId, processNameHint);
            ProcessStarted?.Invoke(processInfo);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Process-start event parsing failed.");
        }
    }

    private void OnProcessStopped(object sender, EventArrivedEventArgs e)
    {
        try
        {
            var processId = Convert.ToInt32(e.NewEvent?["ProcessID"]);
            if (processId <= 0)
            {
                return;
            }

            ProcessStopped?.Invoke(processId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Process-stop event parsing failed.");
        }
    }

    private static void SafeStopWatcher(ManagementEventWatcher watcher)
    {
        try
        {
            watcher.Stop();
        }
        catch (ManagementException)
        {
            // Best effort during service shutdown.
        }
    }
}
