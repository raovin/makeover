# Native Shell Architecture

## Objective

Keep the useful macOS-inspired layout without replacing the Windows components
that provide reliable task switching, window management, and application lifecycle.

## Ownership Boundary

| Surface | Owner |
| --- | --- |
| Top menu bar rendering and hit testing | `MacMakeover.MenuBar` |
| Apple, Control Center, Network, and Bluetooth panels | `MacMakeover.MenuHost` |
| Bottom dock rendering and pin actions | `MacMakeover.Dock` |
| Sleep prevention and optional Teams activity tray control | `AwakeAndAvailable` |
| App switching, snap, maximize, and lifecycle | Windows Explorer |
| Alt+Tab, Win+Tab, snap, maximize, Start, and Search | Windows Explorer |
| Notifications and calendar | Windows Notification Center |
| Spotlight-style launcher | PowerToys Run / Command Palette |

Seelen, YASB, custom task switchers, window movers, and polling hot-corner helpers
are not part of the production profile.

## Menu Bar

`tools/MacMakeover.MenuBar` is an owner-drawn, per-monitor-aware WinForms app.
It registers as a top AppBar, so Windows reserves its work area.

The current visual target is captured in
[`concepts/native-shell-graphite.png`](concepts/native-shell-graphite.png).

- Left: Apple mark and focused application.
- Center: CPU, RAM, best-route network throughput, explicit battery/charging
  source, and the active Windows AC/DC power mode.
- Right: every live notification-area app extra, actual connection type, Bluetooth,
  volume, Control Center, date, bell, and Windows tray access. Tray-first apps use
  their real registered icon. Tailscale and Awake retain their dedicated native
  menus; other apps use the shared window resolver. An app with no available window
  opens native-tray access. A failed focus request shows feedback.
- Segoe UI Variable Text and its native semibold face render every text cluster on
  one baseline. Native hinting keeps the 100% external display as crisp as the
  150% laptop panel; geometry and type receive separate optical scaling.
- Exact top-left and top-right corners toggle Show Desktop.
- The bar remains visible for ordinary and fullscreen windows; hiding it proved too
  easy to misclassify and was removed as a reliability risk.
- Display changes rebuild one bar per active monitor.

Display changes are debounced on the UI thread. Every old bar explicitly releases
its AppBar with `ABM_REMOVE` while its HWND is still valid, then is synchronously
closed and disposed before any replacement calls `ABM_NEW`. Repeated Windows display
notifications therefore cannot overlap old and new reservations. Tray artwork prefers the current
`NotifyIconSettings\IconSnapshot`; its content identity participates in the cache
key, with a detached bitmap and executable icon fallback.

There are no child controls, web views, plugin hosts, global mouse hooks, or
synthetic window movers. Telemetry rejects overlapping samples.

## Menus

The bar sends commands over the resident MenuHost named pipe, qualified by the
current Windows session so same-user logons cannot deliver a panel command to a
different desktop. Protocol handlers invoke `MenuHost --show <command>`, which
routes to that session's resident host or starts one there. If the host is missing,
the bar starts the deployed executable without a console window.

- Apple opens only the Apple menu.
- Network opens only the live nearby-network panel.
- Bluetooth opens only the Bluetooth panel.
- Volume and sliders open Control Center.
- Date and bell open native Notification Center.

Panels paint immediately. Wi-Fi and Bluetooth settle independently in under one
second on the laptop; the slower brightness WMI probe cannot hold them up. The
Core Audio self-test changes the master volume by four percentage points, reads it
back, restores the original level, and verifies restoration.

MenuHost keeps outside-click dismissal separate from system-switcher dismissal:
an Alt-down observation closes a no-activate panel, while an ordinary foreground
change with Alt up is not classified as Alt+Tab. Network and Bluetooth requests
share an eight-instance named-pipe listener and are drained serially on the UI
thread, so closely spaced commands replace panels deterministically instead of
causing a host spawn/retry race. Sleep remains confirmation-gated and calls
`SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false)`
directly; it does not shell through `rundll32`.

Show Desktop enumerates real visible application windows on every invocation.
It therefore stays reversible when the user mixes the corners, Control Center,
the taskbar, and `Win+D`.

## Dock

`tools/MacMakeover.Dock` is an owner-drawn, per-monitor WinForms surface. It uses
`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`, so it cannot take focus and never appears in
Alt+Tab. It does not install keyboard hooks or replace Windows task switching.

The dock loads all 21 inherited pins from `config/native-taskbar-pins.json`, resolves
classic shortcut and packaged-app artwork through the Windows shell, spaces 28 px
logical icons in deterministic 44 px slots, and paints icons, hover lift, and live
running dots directly onto the same buffered surface as the frame. It deliberately
has no transparent child controls: WinForms child transparency composites against a
fallback color and creates black icon tiles. Every item has a placeholder before
artwork is ready. Two background STA workers resolve artwork through a queue of at
most 64 requests and a 96-entry cache shared across displays. Each recipient receives
an owned bitmap; completions return to the UI thread and discard images for removed
items or disposed forms. Shell extension calls cannot be forcibly cancelled, so
shutdown releases subscriptions and cache images without waiting for a blocked worker.

Dock and MenuBar share application identity matching and window activation in
`tools/Shared/AppWindowActivation.cs`. Resolution filters to the current session,
matches executable or packaged-app identity, excludes hidden and cloaked helper
windows, and prefers the frontmost matching root and its active modal dialog.
Minimized windows restore asynchronously. Activation checks actual foreground
ownership within two seconds. If a matching window cannot be raised, the click
shows feedback without starting another instance. Pinned apps launch only when
discovery finds no matching window; an accepted launch request is recorded
separately from verified foreground activation.

Activation diagnostics are written asynchronously to
`%LOCALAPPDATA%\MacMakeover\logs\activation-<process-id>.jsonl`, with the application,
outcome, window handle, and elapsed milliseconds. Each process rotates at 512 KB
and retains one `.previous` file.

Taskbar-eligible windows from unpinned applications are enumerated once per second,
grouped by executable, and appended as transient dock items. Multiple windows from
one app share one icon; the item disappears after the last real window closes.
Owned dialogs, cloaked windows, tool windows, lock/sign-in surfaces, and the shell's
own processes are excluded. Packaged apps hosted by `ApplicationFrameHost` are
separated by window title and deduplicated against their concrete process so Settings
and simultaneous hosted apps each receive one item. Slot spacing contracts only when
needed to keep a busy dock inside the current display.
`--snapshot-running <path>` exposes the live classification as JSON for regression QA.
Membership, pin, and layout changes wait while a pointer gesture is active; only
the latest pending refresh is retained. Capture loss, removal of the pressed item,
and display teardown still cancel the gesture. Applying an unrelated app refresh
therefore cannot discard a valid click or shift its target beneath the pointer.

The built-in File Explorer item is a special case: `explorer.exe` also owns the
desktop shell, and its process `MainWindowHandle` is not necessarily a folder
window. The Dock filters Explorer activation and closure to visible current-session
`CabinetWClass`/`ExploreWClass` windows, ignoring `Progman`/`WorkerW`; when no matching
folder window exists it launches `%WINDIR%\explorer.exe` directly. A failed attempt
to raise an existing folder does not launch another one. The blank target of a
user-pinned `File Explorer.lnk` and the `Microsoft.Windows.Explorer` AppID are not
reliable launch sources. See [Known Quirks](NATIVE-SHELL-KNOWN-QUIRKS.md).

Windows' native taskbar windows remain alive for Explorer ownership but are visually
hidden while Dock mode is selected. Hidden taskbars no longer retain work-area reservations
on current Windows builds, so a transparent `WorkAreaGapForm` AppBar owns the full
visual dock height plus its 8 px breathing room. Explorer records that full reserved
rectangle, while the AppBar's actual HWND is a nonpainting 1 px anchor at the bottom
edge. This leaves Windows' real wallpaper visible around the dock and prevents a
separate wallpaper approximation from creating a horizontal seam. The AppBar reacts
to position changes, re-registers after Explorer starts, and uses bounded startup
settling plus the taskbar guard to repair a dropped reservation. The same guard repairs
a hidden, de-topmost, or fullscreen-occluded dock surface without activating it.
Graceful shutdown removes the gap and restores every native taskbar.
The dock has no custom task switcher, window mover, or Explorer injection. Windhawk's
taskbar styler remains installed as rollback material, disabled with its service manual.

The top bar's **Windows tray** control selects native-tray mode and becomes
**Back to Dock**. Dock remains resident with a hidden dispatcher independent of
visible forms. Entering native mode stops the hiding guard, disposes Dock surfaces
and their menus, removes the gap AppBars while their HWNDs are valid, and reveals
freshly enumerated, current-session Explorer taskbars. No old cached HWND authorizes
showing a window. Returning prepares replacement surfaces, hides Explorer taskbars,
and verifies the reservations within five seconds before starting the guard. A
failed return removes partial surfaces and restores native-taskbar access.

Mode requests use a current-user-only named pipe whose name includes the user SID
and Windows session. `--mode native-taskbar`, `--mode dock`, and `--status` address
the resident process; `--output <path>` writes the JSON response for command-line
callers. Responses include `Mode`, `Transitioning`, `Error`, and `IsReachable`.
Transport failure has no authoritative mode. An operation failure can still report
a reachable resident process and its settled mode, allowing a retry. Repeated mode
commands are harmless. The choice is not persisted: a new process starts in Dock mode.

The controller tracks the requested mode separately from the visible fallback.
A failed Dock transition keeps the Dock request active through later display and
Explorer changes. A separate recovery timer makes up to six attempts, with waits
of 2, 4, 8, 16, 32, and 60 seconds. The timer stops during each attempt, on successful
recovery, on shutdown, or when native mode is explicitly selected. A manual Dock
request starts a fresh retry schedule. Retries acquire the same ownership gate
and read the latest request after acquiring it.

A completed native call may leave a correct Dock reservation after the five-second
deadline. The controller accepts that working layout; it only times out while the
reservation is still missing. Native calls remain synchronous and cannot be
interrupted by this timeout or by the retry timer.

Mode diagnostics use a background queue of up to 256 records and rotate at 512 KB
to `dock-mode-<process-id>.jsonl.previous`. Records identify the request source,
requested and visible modes, phase start/end, elapsed time, and errors. Reservation
timeouts include fresh native monitor/work-area rectangles and each AppBar's
recovery state. The October 30 incident note records whether this update has been
promoted to the installed shell.

Display and `TaskbarCreated` notifications are debounced on the UI thread. Ownership
changes are serialized and select the active mode after earlier user commands
complete. Native mode remains native during display changes and Explorer restarts;
Dock mode rebuilds its surfaces and reservations. Old reservations are removed
before replacement `ABM_NEW` calls.

The resident Supervisor waits until Explorer exists in its own interactive session
before asking `schtasks.exe` to launch a component. It distinguishes launcher
failures such as `0xC0000142` (`STATUS_DLL_INIT_FAILED`) from a successful task
launch whose child is still absent, and applies bounded exponential retry backoff
instead of polling every missing component every two seconds.

## Privilege Boundary

This Azure AD profile rejects Explorer HKCU changes from an elevated process.
Promotion is intentionally split:

1. `Prepare-NativeShellUserProfile.ps1` builds, deploys, registers user protocols,
   applies wallpaper/startup entries, and prepares Explorer from the normal token.
2. `Request-NativeShellPromotion.ps1` requests UAC for the narrow privileged phase.
3. `Switch-To-NativeShell.ps1` disables the legacy Windhawk profile and Seelen tasks.
4. `Complete-NativeShellPromotion.ps1` returns to the normal token, restarts Explorer,
   starts the owned processes, and runs live acceptance.

The privileged phase also sets the ADMX Desktop Wallpaper policy to `CropToFit`
(`4`; Windows' ordinary desktop key uses `10` for the same Fill result) and registers
`MacMakeover Wallpaper Guard`. The task action is `conhost.exe --headless` running
Windows PowerShell `-NoProfile -NonInteractive -ExecutionPolicy Bypass -File` at logon
and every 15 minutes to repair device-management reapplication without adding a
resident polling process or briefly flashing a PowerShell window.
Promotion removes the retired hot-corner Startup shortcut; the owned AppBar handles
both corners directly.

`Promote-NativeShell.ps1` orchestrates those phases. The optional archived rollback
uses the same split through `archive/seelen-ui/scripts/Restore-SeelenSystemProfile.ps1`
and `archive/seelen-ui/scripts/Restore-SeelenProfile.ps1`.

## Release Gates

1. Build, PowerShell parsing, dock invariants, activation and responsiveness tests,
   mode-controller/pipe tests, Awake schedule verification, and real Core Audio test pass.
2. Exactly one MenuBar, MenuHost, Dock, and managed Awake & Available process run;
   Seelen and YASB do not.
3. Every monitor reserves the top bar. Dock mode has one Dock and gap AppBar per
   monitor with its exact scaled bottom reservation and hidden native taskbars.
   Native-tray mode has visible Explorer taskbars, their native work areas, and no
   Dock or gap HWNDs. Unknown, unreachable, or transitioning mode fails the profile gate.
4. Desktop, maximized, restored, and snapped visual checks pass at real DPI.
5. Repeated Alt+Tab works with every custom panel open and closed.
6. Apple, Network, Bluetooth, Control Center, bell, date, volume, and corners are
   behaviorally independent.
7. Explorer navigation, restart, and sign-in preserve one coherent shell.
8. Unpinned Edge, Notepad, and packaged Windows apps appear while open and disappear
   after their last taskbar window closes; pinned items remain stable.
9. MenuBar and MenuHost stay below 100 MB; Dock stays below 120 MB without growth.
10. Rollback never leaves Seelen and the native profile running together.
11. Mixed-DPI signoff is repeated whenever the external display is connected.
12. Real clicks, minimized/multiple/modal windows, repeated mode switches, and
    Explorer/display changes pass against the installed build. Staged tests alone
    do not establish live release acceptance.
