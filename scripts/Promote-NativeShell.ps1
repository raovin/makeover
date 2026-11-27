[CmdletBinding()]
param(
  [switch]$SkipBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
  throw 'Run Promote-NativeShell.ps1 from a normal PowerShell session, not an administrator window.'
}

if ($PSVersionTable.PSVersion.Major -lt 7) {
  $pwsh = Join-Path $env:ProgramFiles 'PowerShell\7\pwsh.exe'
  if (-not (Test-Path -LiteralPath $pwsh -PathType Leaf)) {
    throw 'PowerShell 7 is required. Install it, then run Promote-NativeShell.ps1 again.'
  }
  $hostArguments = @('-NoLogo', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath)
  if ($SkipBuild) { $hostArguments += '-SkipBuild' }
  Write-Host 'Continuing installation in PowerShell 7...'
  & $pwsh @hostArguments
  if ($LASTEXITCODE -ne 0) {
    throw "Native-shell promotion failed in PowerShell 7 (exit code $LASTEXITCODE)."
  }
  return
}

. (Join-Path $PSScriptRoot 'NativeShellTasks.ps1')

function Restore-InteractiveNativeShell {
  param([Parameter(Mandatory)][System.Collections.IDictionary]$PromotionState)
  $deploymentRoot = Join-Path $env:LOCALAPPDATA 'MacMakeover\bin'
  $stopped = $false
  try {
    Stop-NativeShellTasks -DeploymentRoot $deploymentRoot
    $stopped = $true
  } catch {
    Write-Warning "Could not fully suspend the custom shell: $($_.Exception.Message)"
  } finally {
    # Even a partially failed stop must reach Explorer recovery. Never invoke
    # a copied Dock executable here before the deployment file set is verified.
    try {
      Get-NativeShellCurrentSessionProcess -ProcessName @('MacMakeover.Supervisor', 'MacMakeover.MenuBar', 'MacMakeover.MenuHost', 'MacMakeover.Dock', 'AwakeAndAvailable') |
        Stop-Process -Force -ErrorAction SilentlyContinue
    } finally {
      Get-NativeShellCurrentSessionProcess -ProcessName 'explorer' | Stop-Process -Force -ErrorAction SilentlyContinue
      Start-Sleep -Seconds 2
      if (-not (Get-NativeShellCurrentSessionProcess -ProcessName 'explorer')) { Start-Process explorer.exe }
      Start-Sleep -Seconds 4
    }
  }

  if (-not $stopped) { return }
  try {
    Assert-NativeShellDeploymentFiles -DeploymentRoot $deploymentRoot -ExpectedFiles $PromotionState['ExpectedFiles']
    Restore-NativeShellTaskEnabledState -DeploymentRoot $deploymentRoot -States $PromotionState['TaskStates']
    Start-NativeShellTasks -DeploymentRoot $deploymentRoot -OnlyEnabled
  } catch {
    try { Suspend-NativeShellTasks -DeploymentRoot $deploymentRoot }
    catch { Write-Warning "Could not leave every native-shell task disabled: $($_.Exception.Message)" }
    Write-Warning "Explorer was restored, but the custom shell could not be restarted: $($_.Exception.Message)"
  }
  Start-Sleep -Seconds 5
}

$shellTouched = $false
$promotionState = @{}
try {
  & (Join-Path $PSScriptRoot 'Prepare-NativeShellUserProfile.ps1') -SkipBuild:$SkipBuild -ShellTouched ([ref]$shellTouched) -PromotionState $promotionState
  & (Join-Path $PSScriptRoot 'Request-NativeShellPromotion.ps1')
  & (Join-Path $PSScriptRoot 'Complete-NativeShellPromotion.ps1')
}
catch {
  $promotionError = $_
  if ($shellTouched) {
    Write-Warning 'Native-shell promotion failed; restoring the interactive shell before returning the error.'
    try { Restore-InteractiveNativeShell -PromotionState $promotionState }
    catch { Write-Warning "Interactive-shell recovery also failed: $($_.Exception.Message)" }
  }
  throw $promotionError
}
