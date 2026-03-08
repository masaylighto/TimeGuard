# TimeGuard

This project was written entirely with AI and has not been reviewed by a human.

TimeGuard is a Windows background service in C# that enforces per-executable playtime quotas.

- Target OS: Windows 10/11
- Service name: `TimeGuard`
- No GUI
- No paid dependencies
- Rules/state stored in local JSON under `%ProgramData%\TimeGuard`

## Project Layout

- `service/` - Windows service process watcher and enforcement engine
- `cli/` - command-line config/status tool
- `common/` - shared models, validation, and JSON storage

## Architecture

### 1. Rule and state storage

- Rules file: `%ProgramData%\TimeGuard\rules.json`
- State file: `%ProgramData%\TimeGuard\state.json`

`rules.json` contains:

- executable path (`ExePath`)
- executable name (`ExeName`)
- allowed days (`AllowedDays`)
- daily limit minutes (`DailyLimitMinutes`)

`state.json` contains:

- current local date key (`LocalDate`, format `yyyy-MM-dd`)
- accumulated minutes per rule (`UsedMinutesByRule`)
- active tracked processes (`ActiveProcesses`) with PID/start-time identity + last accounted timestamp

### 2. Service enforcement loop

`TimeGuardWorker` does:

1. Loads and validates rules.
2. Loads persisted state and reconciles active processes after restart.
3. Starts WMI process start/stop subscriptions.
4. Runs a maintenance tick every 5 seconds to:
   - account elapsed runtime for tracked processes
   - enforce day/limit rules
   - reset counters at local midnight
   - persist state
   - hot-reload rules when `rules.json` changes

### 3. Process matching

- Primary match: normalized executable path.
- Fallback match: process name only (used when path is unavailable).
- Duplicate/invalid rules are rejected by validation logic.

### 4. CLI

`TimeGuard.Cli.exe` supports:

- `add-rule --exe "<path>" --days sat,sun --limit 180`
- `list-rules`
- `remove-rule --exe "<path>"`
- `status`

## Windows APIs / Mechanisms Used

1. **WMI event subscription** (`Win32_ProcessStartTrace`, `Win32_ProcessStopTrace`) via `System.Management`.
   - Chosen for persistent system-wide process monitoring from a service without wrappers.
2. **Win32 process control** via .NET `System.Diagnostics.Process` (`Kill`, `StartTime`, PID access).
   - Practical, stable API for terminate/enforce and elapsed-time accounting.
3. **ProgramData storage** (`Environment.SpecialFolder.CommonApplicationData`).
   - Machine-wide location appropriate for service config/state.

## Security Boundaries and Bypass Limitations

This design is honest about enforcement limits in user mode:

1. It cannot prevent process creation pre-launch; it can only terminate quickly after launch.
2. A local administrator can stop/uninstall/disable the service or edit config/state.
3. Renaming/moving executables bypasses path-based rules until updated.
4. If executable path is unavailable and multiple rules share the same `.exe` name, service skips ambiguous enforcement by name-only.
5. Protected/privileged processes may resist termination.
6. If the service is down, enforcement pauses; on restart it reconciles state and running processes, but there can still be small accounting gaps.

## Build Instructions

## Prerequisites

- .NET 8 SDK
- Windows 10/11

## CLI build

```powershell
dotnet restore TimeGuard.sln
dotnet build TimeGuard.sln -c Release
```

## Visual Studio build

1. Open `TimeGuard.sln`.
2. Select `Release | x64` (or `Any CPU`).
3. Build Solution.

## Publish binaries

```powershell
dotnet publish service/TimeGuard.Service.csproj -c Release -r win-x64 --self-contained false -o .\out\service
dotnet publish cli/TimeGuard.Cli.csproj -c Release -r win-x64 --self-contained false -o .\out\cli
```

## Service Installation (sc.exe)

Run from an elevated PowerShell or CMD:

```powershell
New-Item -ItemType Directory -Force -Path "C:\Program Files\TimeGuard\Service" | Out-Null
New-Item -ItemType Directory -Force -Path "C:\Program Files\TimeGuard\Cli" | Out-Null
Copy-Item .\out\service\* "C:\Program Files\TimeGuard\Service\" -Force
Copy-Item .\out\cli\* "C:\Program Files\TimeGuard\Cli\" -Force

$svcExe = 'C:\Program Files\TimeGuard\Service\TimeGuard.Service.exe'
sc.exe create TimeGuard binPath= "`"$svcExe`"" start= auto
sc.exe description TimeGuard "TimeGuard playtime quota enforcement service"
sc.exe start TimeGuard

```

Service management:

```powershell
sc.exe query TimeGuard
sc.exe stop TimeGuard
sc.exe delete TimeGuard
```

## CLI Usage Examples

```powershell
# Add Elden Ring weekend-only, 180 min/day
"C:\Program Files\TimeGuard\Cli\TimeGuard.Cli.exe" add-rule --exe "D:\SteamLibrary\steamapps\common\Arc Raiders\PioneerGame.exe" --days sat,sun --limit 180

# List rules
"C:\Program Files\TimeGuard\Cli\TimeGuard.Cli.exe" list-rules

# Current usage/status
"C:\Program Files\TimeGuard\Cli\TimeGuard.Cli.exe" status

# Remove rule
"C:\Program Files\TimeGuard\Cli\TimeGuard.Cli.exe" remove-rule --exe "C:\SteamLibrary\steamapps\common\ELDEN RING\Game\eldenring.exe"
```

## Example Config

See [`rules.example.json`](rules.example.json).

## Minimal Test Plan

1. Install/start service and confirm `sc.exe query TimeGuard` is `RUNNING`.
2. Add a weekend-only rule with 180-minute limit using CLI.
3. On a weekday (Mon-Fri), launch target EXE; verify it is terminated quickly.
4. On Saturday/Sunday, launch target EXE; verify process stays running initially.
5. Stop/relaunch target EXE multiple times; verify `status` shows cumulative daily minutes.
6. Reach or exceed daily limit; verify process is terminated and subsequent launches are blocked for that day.
7. Restart service while target EXE is running; verify usage continues accumulating (not reset to zero).
8. Cross local midnight with process running; verify counters reset and new day policy is applied.
