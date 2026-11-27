# Vesper Shell (mac-makeover)

Vesper Shell is a macOS-inspired Windows 11 desktop shell that keeps Windows in charge of productivity.

The production profile uses an owned native menu bar, small native menu panels,
and a no-activation native dock. The retired Seelen UI
generation is preserved under `archive/seelen-ui/` only for reference or rollback.

## What You Get

- Apple mark and focused app at the left of a 28 px logical menu bar.
- The original Seelen `Big Sur (Day)` 6K wallpaper, preserved and managed locally.
- Crisp Segoe UI Variable Text typography, optically scaled for mixed-DPI displays.
- Symbolic CPU, RAM, and network-throughput readouts, gently biased left to
  preserve room for the right-side controls, followed by explicit battery,
  charging-source, and Windows power-mode state.
- Separate Wi-Fi, Bluetooth, volume, Control Center, date, and notification controls.
- Live tray applications with fallback names for missing tooltips and a `+N`
  overflow menu when space is limited. Tailscale and Awake expose their supported
  native menus; other icons bring forward an existing app window or open access
  to the real Windows tray when no app window is available.
  Click (or right-click) Tailscale's icon to open its exit-node/preferences menu.
  When it is under `+N`, choose `Tailscale` → `Open menu`. Opening the menu does
  not change your VPN connection or selected exit node.
- Apple-style power and session commands without the old full-screen launcher.
- A centered opaque dock with the inherited pin set, live running apps and
  persistent `Pin to Dock` / `Remove from Dock` actions.
- Existing app windows are restored and checked for foreground focus before a
  click reports success. Failed activation does not start another app instance.
- Dock refreshes wait for a click or drag to finish. Icons load in the background
  while placeholders keep the dock usable.
- **Windows tray** temporarily replaces the dock with Explorer's taskbar.
  **Back to Dock** restores the dock. The top menu bar stays available in both modes.
- Right-click an app and choose `Quit application…` to stop it and its background
  helpers. This also works for pinned apps with no open windows. Quit asks for
  confirmation because unsaved changes may be lost; `Close All Windows` closes windows normally.
- Spotlight-style local search through `Alt+Space`, with Bing results suppressed.
- Native Explorer ownership of Alt+Tab, Win+Tab, snap, maximize, Start, and Search.

## Reliability Contract

- Maximized apps must fit between the menu bar and the active bottom surface.
- The bar and selected bottom surface must remain present for maximized, restored,
  and desktop states. Native-tray mode stays selected through display changes and
  Explorer restarts; a new Dock process starts in Dock mode.
- One control opens one surface; Wi-Fi and Bluetooth never open the generic panel.
- Menus must dismiss immediately when Alt+Tab starts.
- Show Desktop must remain reversible even when mixed with `Win+D`.
- No polling window mover, replacement task switcher, DOM toolbar, or Seelen service
  is allowed in the production profile.
- The retired hot-corner Startup shortcut must remain absent; the native AppBar owns
  both Show Desktop corners without a global mouse hook.
- Managed wallpaper policy must use the ADMX `CropToFit` value (`4`) and the hidden
  repair task must preserve it across device-management refreshes.
- Visual polish is not accepted until screenshot QA passes on the actual desktop.

## Architecture

| Surface | Owner |
| --- | --- |
| Top bar | `MacMakeover.MenuBar` (.NET WinForms AppBar) |
| Apple and system panels | `MacMakeover.MenuHost` (.NET WinForms) |
| Dock rendering and pin actions | `MacMakeover.Dock` (.NET WinForms tool window) |
| App switching and window lifecycle | Windows Explorer |
| Notifications and calendar | Windows Notification Center |
| Spotlight-style launcher | Microsoft Command Palette / PowerToys Run |

See [Native Shell Architecture](docs/NATIVE-SHELL-ARCHITECTURE.md) for ownership,
security boundaries, and release gates. The measured native-versus-Seelen resource
comparison is in [Performance Comparison](docs/PERFORMANCE-COMPARISON-2026-07-17.md).
The latest two-display signoff is in
[Mixed-DPI QA](docs/NATIVE-SHELL-QA-2026-07-20.md).
The post-restart regression analysis and current acceptance boundary are in
[Restart Regression QA](docs/NATIVE-SHELL-REGRESSION-QA-2026-07-21.md).
The Wi-Fi outage, memory analysis, Windows repair, rollback material, and firmware
follow-up are recorded in
[System Reliability Audit](docs/SYSTEM-RELIABILITY-AUDIT-2026-07-22.md).
Platform-specific failure modes and the recovery runbook are recorded in
[Known Quirks](docs/NATIVE-SHELL-KNOWN-QUIRKS.md).
The latest source audit, hardening changes, and validation limits are recorded in
[Hardening Review](docs/HARDENING-REVIEW-2026-09-25.md).
The AGY browser interruption and responsiveness fixes are recorded in
[October 13 Project Audit](docs/PROJECT-AUDIT-2026-10-13.md).

The top bar reads the weekly Gemini quota from Antigravity CLI's status line.
To connect the two, add this block to `~/.gemini/antigravity-cli/settings.json`
and run `/usage` in Antigravity CLI.

```json
{
  "statusLine": {
    "type": "command",
    "command": "dotnet \"%LOCALAPPDATA%\\MacMakeover\\bin\\MacMakeover.MenuBar.dll\" --record-agy-usage",
    "stack_with_default": true
  }
}
```

The bar reads the saved percentage and reset time on its next refresh. A tilde
marks a reading older than five minutes. The reading expires at the quota reset.
Antigravity only runs when opened separately.

See the [24 November provider usage incident](docs/AI-USAGE-INCIDENT-2026-11-24.md)
for the causes and verification.

## Install Or Upgrade

Building requires the .NET 10 SDK. The deployed components require the x64 .NET 10
Windows Desktop runtime. A staged build is ready for installation only after
preflight and regression checks pass; desktop acceptance follows installation.

Open a normal interactive PowerShell session in this repository. Do not start it as
administrator; the script requests elevation only for the legacy-mod and scheduled
task phase. Do not launch the promoter from a background agent terminal: the person
at the desktop must run it in their own interactive session.

PowerShell 7 is required and must already be installed. The entry script switches
to it automatically when launched from Windows PowerShell 5.1.

```powershell
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass
.\scripts\Promote-NativeShell.ps1
```

Approve the one Windows UAC prompt. The promoter builds and stages the binaries,
checks Core Audio and dock invariants, applies the privileged phase,
restarts Explorer once, starts each shell component through its own interactive
scheduled task, and runs acceptance checks. A lightweight native watchdog re-runs
any component task that exits unexpectedly. The task boundary keeps the shell alive
after a successful interactive installation.

To verify an existing installation without changing it:

```powershell
.\scripts\Test-NativeShellPreflight.ps1 -SkipDownloadCheck -SkipLiveAudioCheck
.\scripts\Test-NativeShellProfile.ps1 -SkipLiveAudioCheck
.\scripts\Test-NativeTaskbarPins.ps1
```

The optional Core Audio check briefly adjusts the master volume and restores its
original level. Leave out `-SkipLiveAudioCheck` when you want to run that hardware
check; use the switch for source and read-only profile verification.

To run the repeatable native-shell regression suite, including a safe missing-process
performance smoke test:

```powershell
.\scripts\Test-NativeShellRegression.ps1
```

The standard suite includes activation decisions, gesture and artwork tests, native
tray transitions and pipe requests. Controlled foreground-window checks are opt-in:

```powershell
.\scripts\Test-NativeShellRegression.ps1 -IncludeActivationWindows
```

The separate interaction and recovery gates perform one real Alt+Tab and intentionally
terminate/recover MenuHost, MenuBar, Dock, and the Supervisor:

```powershell
.\scripts\Test-NativeShellRegression.ps1 -IncludeInteractiveAltTab -IncludeLiveRecovery
```

Timestamped JSON evidence and performance samples are written under `qa/regression/`
and remain local.

## Dock And Windows Tray

Use **Windows tray** on the top bar to reach apps whose native menus are not
available through the bar. Select **Back to Dock** when finished. A failed return
to Dock mode leaves the Windows taskbar available and displays an error.

The recovery update keeps a failed Dock request active and makes up to six
automatic attempts, waiting 2, 4, 8, 16, 32, and 60 seconds between attempts.
Selecting **Windows tray** cancels recovery. **Back to Dock** starts a fresh attempt.
See [October 30 Dock recovery](docs/DOCK-RECOVERY-2026-10-30.md) for validation and
installation status.

The installed Dock also accepts commands from a normal PowerShell session. Run the
desired mode command, or query its status:

```powershell
$dockExe = Join-Path $env:LOCALAPPDATA 'MacMakeover\bin\MacMakeover.Dock.exe'
# Show the native taskbar:
Start-Process -FilePath $dockExe -ArgumentList '--mode native-taskbar' -Wait -WindowStyle Hidden
# Return to the dock:
Start-Process -FilePath $dockExe -ArgumentList '--mode dock' -Wait -WindowStyle Hidden
# Read the current mode:
$statusPath = Join-Path $env:TEMP 'vesper-dock-status.json'
Start-Process -FilePath $dockExe -ArgumentList @('--status', '--output', ('"{0}"' -f $statusPath)) -Wait -WindowStyle Hidden
Get-Content -LiteralPath $statusPath
```

Mode commands address the resident Dock for the current user and Windows session.
Status reports `Mode`, `Transitioning`, `Error`, and `IsReachable`. The live profile
checks the selected layout: Dock windows and exact bottom reservations in Dock mode;
visible Explorer taskbars and no Dock windows or Dock reservations in native-tray mode.
An unavailable status endpoint fails verification instead of assuming Dock mode.

Activation results and timings are written to
`%LOCALAPPDATA%\MacMakeover\logs\activation-<process-id>.jsonl`. These distinguish
foreground activation, restore or focus failures, and accepted or failed launch
requests. Each process rotates its log after 512 KB to a `.previous` file.

The recovery update also records mode requests, native-call phases, timings, and
reservation failures in `%LOCALAPPDATA%\MacMakeover\logs\dock-mode-<process-id>.jsonl`.
These logs use a background queue and retain one `.previous` file after 512 KB.

## Rollback

For temporary access to the native taskbar, use **Windows tray** above. Promotion
failures before the shell is stopped leave the running installation intact. If a
later promotion step fails, the promoter attempts to restore Explorer and restart
the deployed shell. This recovery does not restore previous executable versions.

Run rollback from a normal PowerShell session. It requests elevation only to
disable the native profile and re-enable the Seelen scheduled task; user-profile state
is restored after returning to the normal token. Rollback also removes all five
native-shell startup tasks so the two shells cannot race at the next sign-in.

```powershell
.\archive\seelen-ui\scripts\Restore-SeelenProfile.ps1
```

## Repository Layout

```text
assets/                         Wallpapers and visual assets
archive/seelen-ui/              Retired Seelen profile, scripts, and history
config/windhawk/native-dock.json Archived Windhawk rollback profile
config/native-taskbar-pins.json  Required dock pins inherited from Seelen
%LOCALAPPDATA%/MacMakeover/config/dock-pins.json  Per-user Dock pin overrides
config/powertoys/               Spotlight-style launcher settings
scripts/Promote-NativeShell.ps1 Production installer/orchestrator
scripts/Test-NativeShell*.ps1   Preflight and live acceptance checks
scripts/Test-NativeShellRegression.ps1 Repeatable interaction and recovery suite
scripts/Measure-ShellPerformance.ps1 Restart-safe native process sampler
archive/seelen-ui/scripts/      Optional legacy rollback utilities
tools/MacMakeover.MenuBar/      Owned per-monitor top AppBar
tools/MacMakeover.MenuHost/     Apple and system panels
tools/MacMakeover.Dock/         No-activation mixed-DPI dock
tools/Shared/                  Shared activation, Dock mode IPC, Core Audio, process identity, and rolling log helpers
docs/                           Architecture, QA, and historical notes
qa/                             Local visual evidence (normally uncommitted)
```

## Safety And Portability

- No credentials, remote-access passwords, browser sessions, or work tokens are
  intentionally stored.
- Restart, shutdown, sleep, and log out require confirmation.
- Windhawk remains installed for rollback, with its styler disabled and service set to manual.
- The active shell uses Windows' native variable text faces; bundled OFL fonts are
  retained as portable legacy/rollback material and need no machine-wide install.
- The external display must be physically connected before mixed-DPI signoff.
- Review registry exports and local paths before publishing a fork.

The configured remote is `git@github.com:raovin/makeover.git`.
