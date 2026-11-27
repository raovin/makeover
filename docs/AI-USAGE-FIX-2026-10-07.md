# Top bar provider usage — 2026-10-07

The live bar showed dashes for Claude, Grok and AGY. The fixes are deployed locally;
source changes remain uncommitted, alongside the earlier Tailscale menu edits.

## Findings and changes

- Native CLI discovery omitted `~/.local/bin` and `~/.grok/bin`.
- Installed Claude Code 2.1.22 rejected `--ax-screen-reader`. The reader now uses
  the OAuth usage endpoint present in that installed client, reading `seven_day`
  utilization and its reset timestamp. It never logs tokens or changes credentials.
- Claude's saved access and refresh tokens were empty. The bar now explains that
  Claude Code needs sign-in; live authenticated Claude usage remains unverified.
- Grok's current billing response returned a valid weekly window while omitting
  `creditUsagePercent`. The parser accepts the numeric protobuf default of zero
  only with a valid, unexpired weekly period. Missing periods and explicit invalid
  values remain unavailable. Completed responses without a supported window return
  promptly instead of waiting for timeout.
- AGY polling was entirely disabled. Its installed CLI successfully returned quota
  JSON with `-p /usage --output-format json` and
  `AGY_CLI_NONINTERACTIVE_HEADLESS=1`, with zero model turns and tokens.
  AGY needs time to start its language server and restore keyring authentication;
  its reader has a 25-second bound, below the existing 30-second provider spacing.
- Provider hover text shows weekly usage/reset time or the reason for unavailability.
- `--snapshot-usage <path>` writes sanitized reader results for troubleshooting.

## Verification and deployment

Release publish and MenuBar self-tests passed. Installed shell profile verification
and all six requested regression checks passed. Live audio, Alt+Tab injection and
forced recovery were not requested. The final timeout adjustment passed the
MenuBar self-test and was verified on the actual desktop.

The desktop at 13:28 London time showed Codex 6%, Grok 0%, and AGY 1% of weekly
allowance used. Claude displayed a dash, pending sign-in. All provider icons fit
the 1920-pixel, 144-DPI bar. Local evidence is in ignored `qa/usage-fix/`.

Only `MacMakeover.MenuBar.dll` was replaced; the executable, dependency manifest
and runtime configuration matched their installed companions. MenuBar and
Supervisor tasks were briefly disabled/stopped, the assembly copied and verified,
then both tasks re-enabled and restarted. Both are Running.

The original installed DLL is backed up at
`%LOCALAPPDATA%/MacMakeover/backups/usage-fix-20261007-132534/MacMakeover.MenuBar.dll`.
The final deployed assembly SHA-256 is
`61BE7CAC8F4A8AED22C7073AFED6F342602DF14A7A23718C90ABEE3001159F28`.

Claude Code sign-in is the remaining user action. The normal two-minute polling
cycle will pick up its credentials after sign-in; an authenticated live request
still needs verification at that point.
