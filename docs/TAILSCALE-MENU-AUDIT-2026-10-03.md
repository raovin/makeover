# Tailscale menu follow-up — 2026-10-03

## Scope and findings

Re-audited the installed MacMakeover/Vesper tray integration and its current source
at `3252dfd`. This was not another app-removal or whole-PC cleanup pass.

The earlier missing-tooltip defect was already fixed and deployed. Before and
after snapshots each discovered nine applications, including Tailscale with a
live icon GUID. Tailscale was ninth in the ordered snapshot; with a maximum of six
inline icons it belongs in the `+N` overflow menu.

The remaining usability defect was the primary action: left-clicking the inline
icon, or choosing overflow `Open`, only attempted to activate/relaunch the tray-only
executable. Native-menu support existed but required a different action.

## Implemented and deployed

- Known tray-only clients (Tailscale and Awake) now use their existing native-menu
  adapters for primary clicks. Other apps keep their launch/activate behaviour.
- Overflow calls this same action, labelled `Open menu`, after dismissing its own
  popup. This avoids racing ToolStrip focus cleanup with the external popup.
- A failed adapter request reports that the menu is unavailable instead of
  silently launching another process. No connection/settings changes are made.
- Added injected-callback regression tests for Tailscale, Awake, unknown apps,
  anchor forwarding, and missing-GUID failure without relaunch.

Published only MenuBar to `qa/tailscale-audit-20261003/staged`. Its executable,
dependency manifest and runtime configuration exactly matched the installed
companions; only `MacMakeover.MenuBar.dll` changed. Its installed SHA-256 is
`802AA112F91795AA793D1F21A3300D24DBB2ED95A65DA9371474AD639BAF77D9`.

The prior DLL is recoverable at
`%LOCALAPPDATA%/MacMakeover/backups/tailscale-menu-20261003-194918/MacMakeover.MenuBar.dll`.
Backup SHA-256: `B8228F95AB59943321CA769644CECA82347F34AFBBEC26D5D05E255CC578D1DD`.

The existing MenuBar and Supervisor tasks were briefly disabled to prevent a
restart race, their exact current-session processes stopped, the assembly copied
and hash-verified, and both tasks re-enabled and started. Both are Running.
No Explorer, Dock, MenuHost, Awake, or Tailscale restart was performed. No task
definitions, VPN settings, firewall rules or Defender settings were changed.

## Verification

- Release publish, staged `--self-test`, and `git diff --check`: passed.
- Installed `Test-NativeShellRegression.ps1 -SkipBuild`: all six checks passed.
  Interactive Alt+Tab and forced recovery switches were not used.
- `Test-NativeShellProfile.ps1 -SkipLiveAudioCheck`: passed before and after.
- Installed `--snapshot-tray`: Tailscale present, nine discovered apps both times.
- Tailscale: `Running`, `SelfOnline=true`, no health warnings. Selected exit-node
  identity and GUI PID (8652) were unchanged across deployment.
- Defender: AntivirusEnabled, AMServiceEnabled, RealTimeProtectionEnabled all
  true; WinDefend Running. Defender was preserved, not removed or weakened.

Two 30-samples/approximately-30-second resource checks (first five samples excluded)
showed custom-component median CPU of 0.187% before and 0.186% after across 16
logical processors. p95 was 0.378% and 0.655%. Private memory median was 137.1 and
132.6 MB; resident working set increased from 82.8 to 176.9 MB after restart.
All five components remained present and responsive. These are short, uncontrolled
desktop samples, not evidence of reduced fan noise or long-term leak absence.

Evidence, regression results, hashes, health summaries and resource samples are
under ignored `qa/tailscale-audit-20261003/`. Source edits remain uncommitted;
no push or PR was made.

## Remaining verification boundary

The computer-use skill's required desktop API failed twice before window discovery:
`windows sandbox failed: permission path cannot be represented losslessly`.
No substitute UI injection or synthetic click was used. A real click-through and
visual popup check remain unverified; callback tests cannot prove that another
process rendered its menu after accepting a posted message.

On the desktop, open `+N` → `Tailscale` → `Open menu`, then inspect exit-node and
preferences entries without changing the current selection. This patch retains
the existing bounded Tailscale/Awake adapters; it does not implement a universal
native context-menu protocol for every third-party tray app.
