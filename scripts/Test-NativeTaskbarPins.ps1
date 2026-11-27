[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'NativeShellTasks.ps1')

$repoRoot = Split-Path -Parent $PSScriptRoot
$manifestPath = Join-Path $repoRoot 'config\native-taskbar-pins.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
$taskband = Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband' -ErrorAction SilentlyContinue
$taskbandText = ''
foreach ($valueName in @('Favorites', 'FavoritesResolve')) {
  $binaryPins = Get-NativeShellOptionalProperty $taskband $valueName
  if ($binaryPins -is [byte[]]) { $taskbandText += [Text.Encoding]::Unicode.GetString($binaryPins) }
  elseif ($null -ne $binaryPins) { Write-Warning "Taskband $valueName is not binary; verifying pins through shortcuts instead." }
}
$shortcutRoot = Join-Path $env:APPDATA 'Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar'
$results = foreach ($pin in $manifest.pins) {
  $foundInTaskband = @($pin.taskbandPatterns | Where-Object {
      $taskbandText.IndexOf([string]$_, [StringComparison]::OrdinalIgnoreCase) -ge 0
    }).Count -gt 0
  $foundShortcut = Test-Path -LiteralPath (Join-Path $shortcutRoot "$($pin.name).lnk")
  [pscustomobject]@{
    Name = [string]$pin.name
    Pinned = $foundInTaskband -or $foundShortcut
    Evidence = if ($foundInTaskband) { 'Taskband' } elseif ($foundShortcut) { 'Pinned shortcut' } else { 'Missing' }
  }
}

$results | Format-Table -AutoSize
$missing = @($results | Where-Object { -not $_.Pinned })
if ($missing.Count) {
  Write-Error ('Missing native taskbar pins: ' + (($missing.Name) -join ', '))
  exit 1
}
Write-Host "PASS: all $($results.Count) archived Seelen pins are present in the native taskbar."
exit 0
