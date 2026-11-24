# Top bar provider usage incident

24 November 2026

The top bar showed dashes for Claude, Grok and Antigravity (AGY) while Codex
continued to show usage. Each provider had a separate cause.

## Causes

| Provider | Finding |
| --- | --- |
| Claude | The saved Claude Code OAuth access token had expired. The reader sent it to the usage endpoint without asking Claude Code to refresh it. `claude auth status` refreshed the login and the usage endpoint then returned a valid weekly reading. |
| Grok | An earlier failure came from Grok omitting `creditUsagePercent` for a valid weekly window at 0%. The old parser required the field and showed a dash. The installed reader already included the fix. The first check on 24 November returned and displayed 0%, so the reported Grok dash did not recur during this incident. Its immediate trigger remains unconfirmed. |
| AGY | Background quota collection had been disabled intentionally. The AGY usage command could open the browser to sign in even in headless mode. The bar had no passive quota source and always showed a dash. |

## Fix

- Claude reads the token expiry and asks Claude Code to refresh an expired login
  through `auth status`. It rereads the credentials before requesting usage.
  Run `claude auth login` if Claude Code needs a new sign-in.
- Grok accepts an omitted percentage as 0% only when the reply contains a valid,
  unexpired weekly window.
- AGY's status-line command saves the weekly Gemini quota from a user-opened CLI
  session. The bar reads that local sample, marks it stale after five minutes and
  expires it at the quota reset. Set up the command as shown in the
  [README](../README.md) and run `/usage` in Antigravity CLI for the first reading.
  The menu bar never starts AGY. [Antigravity status-line docs](https://antigravity.google/docs/cli/statusline/)

## Verification

The updated bar showed Claude at 16% and Grok at 1% after deployment. The Release
build, staged preflight and installed shell profile passed. A test with expired
Claude credentials verified that the reader invokes the CLI and rereads the
credentials. A sample AGY payload passed through the Windows command and produced
a 25% reading. Live AGY quota verification awaits the first interactive
`/usage` run.
