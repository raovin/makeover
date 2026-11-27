# App activation and native tray repair

## Release status

Implementation, staged validation, review, and the controlled physical-click test
are complete. The user installed the release through interactive promotion on
October 23. Installed binaries match the tested release manifest, and all five
scheduled shell components are running. Post-install checks passed, including
the user's confirmation that all three physical-click checks worked. The release
is installed and verified on the connected single display. Mixed-DPI validation
remains conditional on connecting the external display.

On October 26 the Dock disappeared after a reservation failure. Recovery required
restarting Explorer and requesting Dock mode again. See the
[incident and recovery record](DOCK-RECOVERY-2026-10-26.md); the original acceptance
does not establish that this later Explorer/AppBar stall is permanently fixed.

## Changes

- Dock and MenuBar share application-window discovery and activation. Discovery
  checks executable or package identity and the current session, filters helper
  windows, and preserves Explorer folder filtering. Activation restores minimized
  windows and verifies foreground ownership with a two-second limit. A failed
  activation of an existing window never requests another launch.
- Saved window choices retain their original process ownership. A recycled window
  handle cannot silently select a different process.
- Dock keeps the latest app refresh pending until the pointer gesture finishes.
  Capture loss, removal of the pressed item, and display teardown still cancel it.
- Placeholder artwork appears immediately. Two background STA workers share a
  bounded queue and cache across displays. Removed items and disposed surfaces
  reject late results.
- Windows tray switches to Explorer's taskbar. Back to Dock restores the Dock.
  The resident dispatcher and current-user, session-specific command pipe survive
  removal of visible Dock forms. Failed reservation recovery returns to the native
  taskbar, and the control permits a retry.
- Tailscale and Awake retain their menu support. Other tray icons try a verified
  application window, then offer native tray access instead of relaunching an exe.

## Evidence so far

The latest staged build at `qa/goal-20261023/staged` completed at 15:45 on October 23
after the test-only manual setup change. Its preflight passed again
(`preflight-click-setup.txt`); the unchanged live audio check was not repeated.
Full static/staged preflight passed, including the live audio test. The final regression report
`qa/goal-20261023/regression-final/20261023-153641-native-shell-regression.json` passed
activation decisions, identity separation, Outlook package fallback, mode
transitions and pipe handling, pointer preservation, blocked artwork loading,
item/surface disposal, existing lifecycle checks, layout checks, promotion
preflight failure handling, and the performance sampler smoke test. The final
component checks also passed separately (`final-component-tests.json`). The
current diff passes whitespace checks.

The first test attempt could not start because the system .NET installation was
being replaced. The successful staged checks used Visual Studio's bundled .NET
10.0.13 runtime explicitly. The standard installation subsequently returned with
SDK 10.0.402 and Windows Desktop runtime 10.0.13. This is an environment event,
not evidence of a shell regression.

A real coordinate click started the controlled native-window harness. Normal
activation and minimized restoration passed; the modal-dialog assertion failed.
The result incorrectly named the parent while its modal dialog was opening.
That failure is retained in `qa/goal-20261023/activation-interactive-modal-failure.txt`.
A native diagnostic found that `GA_ROOTOWNER` returned the owned WinForms dialog
itself, while `GW_OWNER` correctly identified its parent. The resolver now follows
the explicit owner chain and cannot report a disabled parent as successful.
The native diagnostic using the shared resolver passed. The final interactive
run passed normal activation, minimized restoration, modal foreground ownership,
stale-handle rejection, and the hung-target limit without an unintended launch.
It reached the cross-process click step. That step requires a physical click:
the desktop automation API explicitly focuses its target before sending input,
which violates the test's other-app-foreground precondition. The failure is saved
in `activation-interactive-automation-limit.txt`. The strict precondition is
unchanged. Its test surface is taskbar-listed for discoverability and retains
`WS_EX_NOACTIVATE`, `MA_NOACTIVATE`, and the foreground assertions.

The user's first physical run passed the earlier checks but failed before the
final click surface appeared: the background setup could not make the comparison
app foreground. That result is retained in
`activation-interactive-setup-failure.txt` and
`activation-interactive-setup-diagnostics.jsonl`. The harness now asks the user
to click a labelled **Step 1** comparison window, then the **Step 2** no-activate
surface. The automatic setup request was removed; the actual foreground,
minimized-state, exact-window, and zero-launch assertions remain enforced. The
parent ran the preceding native checks and observed both labelled windows ready
for the user's physical clicks. The user completed both steps; the process exited
with code **0**. The final click restored the exact minimized target in another
process, verified its actual foreground ownership, and made zero launch requests.
The activation took **93 ms** in this run. Evidence is retained in
`activation-interactive-passed.jsonl` and `activation-interactive-exit.txt`.
This single controlled measurement is not a general click-latency benchmark.

Independent source review found two issues: a failed mode transition prevented
retries, and context-menu window ownership was captured too late. Both were
corrected and the reviewer confirmed the fixes. The modal correction also passed
independent review.

## Post-install evidence

- Interactive promotion reported `SUCCEEDED` with exit code 0, run
  `eedd6b060dca4788b1b1ad95db6ad98c`. Installed executable and assembly hashes match
  the tested stage.
- Live profiles passed in Dock mode, native-taskbar mode, after Explorer restart
  in native mode, and after returning to Dock. Evidence files are
  `live-profile-dock.txt`, `live-profile-native.txt`,
  `live-profile-native-restarted.txt`, and `live-profile-dock-returned.txt` under
  `qa/goal-20261023`. These checks omitted the unchanged live audio test.
- Duplicate native and Dock commands succeeded without changing the resident
  Dock process (PID 18172). Explorer restarted from PID 16340 to 32276 while Dock
  retained native mode. See `explorer-restart-native.json`, `native-repeat-*.json`,
  and `dock-repeat-*.json`.
- Real Alt+Tab switched between two controlled processes in both modes; the
  expected target reported actual focus. Maximized and restored test windows
  respected the active layout. Desktop captures include
  `live-native-maximized.png`, `live-native-alttab.png`,
  `live-dock-maximized.png`, `live-dock-restored.png`, and `live-dock-alttab.png`.
  The temporary test processes and their copied apphosts were removed afterward.
- Native Windows taskbar auto-hide is enabled in the user's settings. Native mode
  preserves it: the taskbar remains at the bottom edge until hovered. The user
  confirmed Windows tray, bottom-edge reveal, opening a tray menu, and Back to
  Dock all worked.
- Pin configuration was preserved during installation. Two removal preferences
  differ from the backup but were saved before promotion; they were retained.
- The user confirmed minimized-app restoration through a Dock click and app
  activation through a top-bar icon. Installed-process logs record Chrome
  activation at 98 and 130 ms, Teams at 155 ms, and ChatGPT at 77 and 55 ms. All
  five recorded outcomes are `Activated`, with no launch requests in these logs.
  These are individual observations, not a general latency benchmark. Copies are
  saved as `live-accepted-activation-18172.jsonl` and
  `live-accepted-activation-12316.jsonl`.
- The final profile after the user's checks passed in Dock mode, with the same
  resident Dock and MenuBar processes. See `live-profile-user-accepted.txt`.

## Hardware-dependent follow-up

- Repeat mixed-DPI checks when the external display is connected. The current
  preflight detected only one display.

## Recovery preparation

The installed binaries and pin configuration were copied to
`%LOCALAPPDATA%/MacMakeover/backups/before-activation-repair-20261023-152313`.
Every executable and managed assembly in that copy matches the installed
deployment manifest. The original configuration remains untouched.

In the new release, Windows tray provides immediate access to Explorer's taskbar.
Binary rollback uses the [interactive recovery procedure](ACTIVATION-REPAIR-ROLLBACK.md).
The command block parsed successfully and passed independent review; it was not
executed against the live desktop. Review identified the Supervisor's repeating
scheduled trigger as a restart risk during copying. The procedure disables tasks
before stopping processes and leaves them disabled after a failed verification.
The promotion workflow now disables and verifies scheduled tasks before stopping,
registers replacements disabled, verifies the complete copied file set before
enabling tasks, and reaches Explorer recovery after a partial stop. A partial
copy leaves tasks disabled. Nondisruptive failure tests and independent review
passed. The backup MenuBar also passed its self-test on the restored system runtime.
