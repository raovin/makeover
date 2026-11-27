# Project audit — 13 October 2026

## Scope and starting state

The reported issue was AGY repeatedly launching and interrupting Chrome, alongside
a sluggish shell workflow. The audit covered all five native projects, background
provider readers, Dock ownership and pin refresh, menu IPC and controls, watchdog
recovery, build/promotion scripts, profile checks, and performance sampling.

Existing uncommitted README, MenuBar usage/tooltip/Tailscale changes and the
October 3/7 audit notes were preserved. No commits or pushes were made.

## Confirmed fixes

### AGY launches from background telemetry

`GeminiUsageReader` started `agy -p /usage` every two minutes, and also on startup,
network restoration, resume and unlock. The October 7 fix assumed
`AGY_CLI_NONINTERACTIVE_HEADLESS=1` plus `CreateNoWindow` made this harmless.
Those settings hide the console but do not prevent a CLI authentication flow from
opening the user's browser. The periodic launcher is directly confirmed in source;
this audit did not deliberately reproduce an expired-login popup on the desktop.

The reader now immediately returns unavailable with an explanation. It contains no
executable discovery, process launch or authentication work. The initial snapshot
and `--snapshot-usage` use the same passive reader. AGY's percentage is therefore
unavailable; installing or signing in does not silently re-enable launches.
Regression coverage exercises the real reader repeatedly and during cancellation,
and preflight rejects reintroduced launcher code in that reader.

### MenuBar responsiveness and provider handling

Menu clicks previously connected/wrote to MenuHost synchronously on the WinForms
thread, including a 120 ms connection timeout and process creation on failure.
They now enter a bounded queue with one background consumer, cancellable pipe
operations and ordered delivery through a cold-started resident host. Saturation
is logged instead of blocking the UI. A write with an ambiguous outcome is never
retried, preventing accidental double Show Desktop toggles.

Codex now finishes a completed allowance response without a supported weekly
window immediately, instead of waiting for the 12-second timeout. CLI stderr is
discarded as a stream rather than accumulated into a string. Provider hover text
reads the current snapshot, including stale/failure details, even when the painted
percentage did not change.

The initial telemetry scan also now runs immediately on the existing background
timer, retaining the 1500 ms cadence. It no longer holds up the UI message loop
and queued AppBar registration while reading tray/process/file metadata.

### Dock resource and window ownership

Reordering pins previously disposed and reloaded every icon on every monitor.
Unchanged pins now retain their Dock items, icons and cached executable identities.
Transient running items remain intact unless newly pinned; removed/replaced items
release their images. A failed replacement preserves the previously usable items.

An open context menu could outlive a disposed Dock owner and retain its mouse
hook. Menus now dispose with their owner; hooks start only when the menu opens.
The existing temporary outside-click hook behavior is otherwise preserved.
Shutdown also validates that remembered taskbar handles still belong to a native
Explorer taskbar in this session before restoring them, preventing stale HWNDs
from showing unrelated windows after Explorer restarts.

### MenuHost brightness ordering

Separate PowerShell brightness setters could finish out of order. One writer now
runs at a time, with only the latest pending value retained. A delayed initial
brightness probe no longer overwrites a slider the user has already adjusted.
Tests inject setters and failures; they do not change the actual display brightness.

### Recovery, build and validation

Supervisor no longer treats a briefly running child as healthy: a failure streak
resets after 30 seconds of continuous operation. Short-lived crashes therefore
retain the existing exponential retry delays, capped at 30 seconds.

Promotion runs staged preflight before stopping the live shell, treats a nonzero
preflight exit as failure, and does not run Explorer recovery when preparation
never touched the shell. Optional Store icon enrichment now warns on inaccessible
Appx inventory instead of aborting a completed build.

Missing performance counters no longer abort sampling: system metrics remain
explicitly null while process measurements continue at the proper cadence.
Profile and pin checks tolerate absent registry properties and report diagnostics
instead of throwing under strict mode.

Builds use an isolated GUID directory and clean only their own validated temporary
directory. Deployment manifests now include the three managed DLLs as well as
executables. Preflight, post-copy preparation and the live profile check validate
those DLL hashes; older manifests receive an explicit compatibility warning.
Fixtures verify tampered/missing assemblies and rejected sibling cleanup paths.

## Validation and installation

All five projects published successfully in Release. Eight requested regression
checks passed: Dock behavior, MenuBar self-tests, MenuHost decisions/brightness,
Supervisor, all 17 Awake schedule cases, operational fail-closed fixtures, real
Alt+Tab dismissal, and the missing-process performance sampler. Evidence:
`qa/audit-20261013/regression/20261013-051448-native-shell-regression.json`.

The final integrity/build changes passed their expanded operations fixtures and a
fresh full build and staged preflight. The four component hashes matched those
from the passed runtime regression. A later minimal MenuBar first-poll change
was separately published, self-tested and installed with an updated DLL hash.
The initial Dock regression attempt returned exit 8 from its unchanged live
Explorer activation check. The exact staged executable subsequently passed, as
did the integrated suite and final preflight; the first failure's cause is not
confirmed. Script parsing and `git diff --check` passed.

The fixes were installed on 13 October at 05:17 BST using the local, hash-verified
`qa/audit-20261013/Deploy-VerifiedFixes.ps1`. It checked task/session ownership and
unchanged companion executables/dependency manifests, disabled recovery during the
swap, and restarted through the existing interactive scheduled tasks. It replaced
MenuBar/MenuHost/Dock DLLs, the bundled Supervisor executable and the deployment
manifest. Explorer and Chrome were not restarted. Awake was unchanged.

Backup: `%LOCALAPPDATA%/MacMakeover/backups/audit-fixes-20261013-051737/`.
Per-file before/after SHA256 values and installation result:
`qa/audit-20261013/deployment-result.json`.

The first live check ran before UI startup completed and reported missing bar/Dock
reservations. MenuBar registered its AppBar about 58 seconds after process launch.
The settled installed profile subsequently passed, including DLL integrity, one
process per component and reserved work areas. Follow-up inspection confirmed the
first telemetry scan ran before the message loop could dispatch queued Shown
events. Its removal from the UI thread was installed at 05:26 BST; AppBar
registration was observed promptly afterward at 05:26:32. These are observations,
not controlled startup benchmarks or proof that all of the earlier delay came
from telemetry. Dock's initial icon loading remains synchronous.

Final MenuBar SHA256:
`DC1BEA9ED7A229A64D2773EBE5BA65964A3BF4CB742C7F135F8BFFB47DCBA288`.
The second backup is
`%LOCALAPPDATA%/MacMakeover/backups/audit-fixes-20261013-052623/`;
the original pre-audit files remain in the first backup. The MenuBar-only update
record is `qa/audit-20261013/menubar-startup-deployment-result.json`.
No forced-recovery stress test or live audio/brightness adjustment was performed.

The first passive AGY sample saw one process which exited before its parent could
be identified. Its origin is unconfirmed; the audit does not label it as a new
MenuBar launch. A subsequent 136-second observation at 300 ms polling found no AGY
processes, spanning a full former refresh cycle. Process-start event tracing was
denied by Windows, so this is polling evidence, not an exhaustive launch trace.
Records: `qa/audit-20261013/agy-observation.json` and
`qa/audit-20261013/agy-parent-observation.json`.

A 30-second post-update sample reported all expected processes present and
responsive, with median combined custom-shell CPU of 0.357%. The system had only
454 MB median available physical memory (127 MB minimum) during that sample.
This establishes memory pressure during verification, not its cause or a fair
before/after benchmark. The settled profile's Dock working set was 147.1 MB,
above the architecture's older 120 MB target during startup. The final installed
profile after the MenuBar follow-up passed: MenuBar 48.1 MB, MenuHost 6.1 MB, Dock
29 MB and Supervisor 15.6 MB (98.9 MB combined). Final staged preflight also passed.
Long-running memory acceptance is not claimed. Evidence is under
`qa/audit-20261013/performance/`.

## Remaining limits

- Initial/new Dock icon extraction still runs synchronously. A broader
  asynchronous icon pipeline needs separate lifecycle and
  visual acceptance work; this audit does not claim all latency is eliminated.
- Codex and Grok still launch their existing bounded background reader processes.
  This patch removes the confirmed AGY launch path, not all CLI-backed telemetry.
- Retired menu/hot-corner scripts remain available in the repository; production
  handlers use MenuHost. No legacy helper was re-enabled.
- No claim is made about long-term memory growth or physically disconnected
  monitors. Short samples taken during builds are not a fair speed benchmark.
