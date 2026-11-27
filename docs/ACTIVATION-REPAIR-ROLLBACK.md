# Restore the previous native shell

Use **Windows tray** for temporary access to Explorer's taskbar. This keeps the new
release running; it does not undo a release. **Back to Dock** retries the Dock
reservation. The supervisor restarts a stopped Dock, so `--shutdown` alone is not
a lasting fallback.

The previous native release is saved at
`%LOCALAPPDATA%\MacMakeover\backups\before-activation-repair-20261023-152313`.
Its executable and managed-assembly hashes were checked against its manifest.
The backup includes pin configuration, but the procedure below leaves current
pin preferences in place.

For a binary rollback, save work and close Explorer file transfers. Run this
block in a **normal interactive PowerShell 7 window**. It uses the same task
helpers and Explorer restart as the promotion workflow. It restores the native
shell backup; it does not enable Seelen. This procedure has been reviewed and
parsed, but has not been executed against the live desktop.

```powershell
Set-Location 'C:\Users\VineethRao\source\repos\mac-makeover'
$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
  throw 'Use a normal PowerShell window, not an administrator window.'
}
. .\scripts\NativeShellTasks.ps1
$restoreSource = Join-Path $env:LOCALAPPDATA 'MacMakeover\backups\before-activation-repair-20261023-152313\bin'
$restoreTarget = Join-Path $env:LOCALAPPDATA 'MacMakeover\bin'
$restoreManifest = Get-Content -LiteralPath (Join-Path $restoreSource 'deployment-manifest.json') -Raw |
  ConvertFrom-Json -AsHashtable
function Test-RestoreFiles([string]$Root) {
  foreach ($group in @('executables', 'assemblies')) {
    if (-not $restoreManifest[$group] -or $restoreManifest[$group].Count -eq 0) {
      throw "Backup has no $group hashes."
    }
    foreach ($entry in $restoreManifest[$group].GetEnumerator()) {
      if ([IO.Path]::GetFileName($entry.Key) -ne $entry.Key) { throw 'Invalid manifest filename.' }
      if ((Get-FileHash -LiteralPath (Join-Path $Root $entry.Key) -Algorithm SHA256).Hash -ne $entry.Value) {
        throw "Backup verification failed: $($entry.Key)"
      }
    }
  }
}
Test-RestoreFiles $restoreSource
# Check the restored version can start with the installed runtime before stopping the shell.
$runtimeProbe = Start-Process -FilePath (Join-Path $restoreSource 'MacMakeover.MenuBar.exe') `
  -ArgumentList '--self-test' -WindowStyle Hidden -PassThru
if (-not $runtimeProbe.WaitForExit(30000)) {
  $runtimeProbe.Kill($true)
  throw 'Backup self-test timed out. The installed shell was not stopped.'
}
if ($runtimeProbe.ExitCode -ne 0) { throw 'Backup self-test failed. The installed shell was not stopped.' }

$taskStatePath = Join-Path (Split-Path $restoreSource -Parent) 'restore-task-state.json'
$restoreTasks = @(Get-NativeShellTaskDefinitions -DeploymentRoot $restoreTarget)
if (-not (Test-Path -LiteralPath $taskStatePath)) {
  $previousTaskState = @{}
  foreach ($definition in $restoreTasks) {
    $task = Get-ScheduledTask -TaskName $definition.TaskName -ErrorAction Stop
    $previousTaskState[$definition.TaskName] = [bool]$task.Settings.Enabled
  }
  $previousTaskState | ConvertTo-Json | Set-Content -LiteralPath $taskStatePath
}
$previousTaskState = Get-Content -LiteralPath $taskStatePath -Raw | ConvertFrom-Json -AsHashtable
# Stopping alone does not suppress the Supervisor's once-per-minute scheduled trigger.
foreach ($definition in $restoreTasks) {
  Disable-ScheduledTask -TaskName $definition.TaskName -ErrorAction Stop | Out-Null
}
foreach ($definition in $restoreTasks) {
  if ((Get-ScheduledTask -TaskName $definition.TaskName).Settings.Enabled) {
    throw "Task is not disabled: $($definition.TaskName)"
  }
}
$restoreReady = $false
try {
  Stop-NativeShellTasks -DeploymentRoot $restoreTarget
  Copy-Item -Path (Join-Path $restoreSource '*') -Destination $restoreTarget -Recurse -Force
  Test-RestoreFiles $restoreTarget
  $restoreReady = $true
} finally {
  # Explorer owns AppBar state. Restart it even after a failed copy to restore usable work areas.
  Get-NativeShellCurrentSessionProcess -ProcessName 'explorer' |
    Stop-Process -Force -ErrorAction SilentlyContinue
  Start-Sleep -Seconds 2
  if (-not (Get-NativeShellCurrentSessionProcess -ProcessName 'explorer')) {
    Start-Process explorer.exe -WindowStyle Hidden
  }
  Start-Sleep -Seconds 4
}
if ($restoreReady) {
  foreach ($definition in $restoreTasks) {
    if ($previousTaskState[$definition.TaskName]) {
      Enable-ScheduledTask -TaskName $definition.TaskName -ErrorAction Stop | Out-Null
    }
  }
  foreach ($definition in $restoreTasks) {
    if ($previousTaskState[$definition.TaskName]) {
      Start-ScheduledTask -TaskName $definition.TaskName
    }
  }
  Start-Sleep -Seconds 6
  foreach ($definition in $restoreTasks) {
    if ($previousTaskState[$definition.TaskName] -and
        @(Get-NativeShellCurrentSessionProcess -ProcessName $definition.ProcessName).Count -ne 1) {
      throw "Restored task did not start one process: $($definition.TaskName)"
    }
  }
}
```

Task enabled states are saved alongside the backup before disabling them. A retry
uses that same saved state. After a failed stop or copy, tasks stay disabled; do
not re-enable them until the full backup verifies. If a process could not be
stopped, resolve that reported failure before retrying.

Check that the top bar and Dock return, a maximized window fits between them, and
Alt+Tab works. If copying or verification fails, leave the custom shell stopped
and use Explorer until the backup can be restored successfully. Do not start a
partially restored set of components.

The previous Dock does not implement the new mode-status protocol. The new
mode-aware profile script therefore cannot certify that older release. Verify
the restored manifest, stable task processes, and the desktop checks above;
the original missed-click behavior may return with the previous version.
