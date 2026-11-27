# Dock fallback recovery, October 30

## Observed failure

The bottom Dock disappeared and Explorer's taskbar became the selected surface.
The resident Dock reported `NativeTaskbar`, no transition, and no error. Its
process was still the one started on October 29, before Explorer. This recurrence
therefore happened during the existing session. The exact event that triggered
the fallback was not recorded by the installed build.

An explicit Dock request exceeded the pipe client's eight-second wait. A later
status query reported `Dock work-area reservations were not restored within five
seconds.` A graceful shutdown also failed to finish within the recovery wait.
The Dock process was stopped; the Supervisor started a replacement. The replacement
reported settled Dock mode without an error, and a desktop capture confirmed the
visible Dock. Explorer was not restarted and installed files were not changed.

## Recovery change

The controller previously used the visible mode as the target for later display
and Explorer changes. After a failed Dock transition, that target became
`NativeTaskbar`. A later successful native reconciliation could also clear the
original error. The running process then stayed in native mode without retrying
the Dock request.

The update separates the requested mode from that fallback. A separate UI timer
retries a failed Dock request up to six times, with waits of 2, 4, 8, 16, 32, and
60 seconds. Explicit native selection cancels recovery, including when the visible
mode is already native. Retries read the current request after acquiring the same
ownership gate as manual commands. Manual Dock selection starts a fresh schedule.
Shutdown disposes the timer before releasing the native surfaces.

A slow native call can finish with correct reservations after the timeout has
elapsed. That working layout is now accepted. The timeout still applies while
reservations are missing. This does not interrupt a blocked Windows call.

Diagnostics record command, startup, display-change, Explorer-taskbar-created, and
automatic-recovery sources, phase starts/ends, elapsed time, and failures. A
reservation timeout also records fresh native monitor/work-area rectangles and
each gap AppBar's recovery state. Records use a bounded background queue and a
rotating per-process file under `%LOCALAPPDATA%\MacMakeover\logs`.

## Validation

- Release build passed with no warnings or errors.
- Staged preflight passed with download and live audio checks omitted.
- All ten selected staged regression checks passed. These include the new
  recovery cases, existing mode/pipe checks, window activation decisions, pointer
  gestures, pin/menu lifetimes, layout, MenuHost dismissal decisions, Supervisor,
  Awake schedule, and deployment checks.
- An isolated hidden STA message loop exercised the actual production WinForms
  timer with fake surfaces. It verified automatic retries, increasing waits,
  recovery, stopping after success, explicit native cancellation, and disposal.
- Controller tests covered initial and lifecycle failures, queued native choices,
  shutdown during recovery, slow successful reservations, and diagnostic failures.
- Independent read-only review found no actionable issues in the final change.
- The recovered installed shell passed its live profile in Dock mode with one
  resident Dock process. Live audio was omitted. The profile retained a warning
  about an earlier MenuBar diagnostic error.
- The first staged regression run also passed the missing-process performance
  sample. The final run omitted that unchanged check.

Local evidence is under `qa/dock-recurrence-20261030`. Original source snapshots
are retained there alongside failure responses, before/after captures, build
output, regression JSON, and artifact comparisons.

## Installation status

The recovery update was promoted on October 31 from an interactive PowerShell 7
session. The installer reported `Native replacement promoted and accepted.` The
installed Dock DLL matches the tested staged DLL. Follow-up live profile checks
passed in Dock mode, and a desktop capture confirmed the Dock below the maximized
application with one Terminal entry. Evidence is under
`qa/powershell-shortcuts-20261031`.

The staged tests establish recovery behavior with injected failures. Successful
installation and these live checks do not establish that the underlying
Explorer/AppBar stall has been eliminated.

## Windows PowerShell entry repair, October 31

An installation attempt from Windows PowerShell 5.1 stopped at
`ConvertFrom-Json -AsHashtable` in user-profile preparation, before replacing the
installed files. PowerShell 7 was already installed.

The entry script now hands installation to PowerShell 7 before loading helpers or
running preparation. It preserves `-SkipBuild`, reports a failed child process,
and gives a clear error when PowerShell 7 is missing. The normal-user guard runs
before the handoff. Isolated tests run the real entry script through Windows
PowerShell with harmless phase scripts, including a path containing spaces and
an apostrophe. The tests verify exactly-once phase execution, version selection,
switch forwarding, and both failure paths. Independent review found no actionable
issues. Evidence is under `qa/installer-host-20261031`.

The failed attempt and isolated tests did not replace the installed Dock. The
subsequent successful interactive promotion installed the update as recorded above.
