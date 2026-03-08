namespace TimeGuard.Service;

internal sealed record ProcessEventInfo(
    int ProcessId,
    string ProcessName,
    string ExecutablePath,
    DateTime? StartedLocal);
