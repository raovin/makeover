[CmdletBinding()]
param(
  [switch]$SkipLiveAudioCheck
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'NativeShellTasks.ps1')

$failures = [System.Collections.Generic.List[string]]::new()
$warnings = [System.Collections.Generic.List[string]]::new()
$repoRoot = Split-Path -Parent $PSScriptRoot
$deploymentRoot = Join-Path $env:LOCALAPPDATA 'MacMakeover\bin'
$currentSessionId = [Diagnostics.Process]::GetCurrentProcess().SessionId
function Get-CurrentSessionProcess {
  param([Parameter(Mandatory)][string[]]$ProcessName)

  @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue |
    Where-Object {
      try { $_.SessionId -eq $currentSessionId } catch { $false }
    })
}
$modConfig = Get-Content -LiteralPath (Join-Path $repoRoot 'config\windhawk\native-dock.json') -Raw |
  ConvertFrom-Json -AsHashtable
$modRegistry = "HKLM:\Software\Windhawk\Engine\Mods\$($modConfig.modId)"
$modSettingsRegistry = Join-Path $modRegistry 'Settings'

$menuBar = @(Get-CurrentSessionProcess -ProcessName 'MacMakeover.MenuBar')
$menuHost = @(Get-CurrentSessionProcess -ProcessName 'MacMakeover.MenuHost')
$dock = @(Get-CurrentSessionProcess -ProcessName 'MacMakeover.Dock')
$supervisor = @(Get-CurrentSessionProcess -ProcessName 'MacMakeover.Supervisor')
$awake = @(Get-CurrentSessionProcess -ProcessName 'AwakeAndAvailable')
$seelen = @(Get-CurrentSessionProcess -ProcessName @('seelen-ui', 'slu-service'))
$yasb = @(Get-CurrentSessionProcess -ProcessName 'yasb')

if ($menuBar.Count -ne 1) { $failures.Add("Expected one MenuBar process; found $($menuBar.Count).") }
if ($menuHost.Count -ne 1) { $failures.Add("Expected one MenuHost process; found $($menuHost.Count).") }
if ($dock.Count -ne 1) { $failures.Add("Expected one Dock process; found $($dock.Count).") }
if ($supervisor.Count -ne 1) { $failures.Add("Expected one native-shell supervisor process; found $($supervisor.Count).") }
if ($awake.Count -ne 1) { $failures.Add("Expected one Awake & Available process; found $($awake.Count).") }

$dockMode = $null
$modeOutput = Join-Path ([IO.Path]::GetTempPath()) ("MacMakeover-DockStatus-{0}.json" -f [Guid]::NewGuid().ToString('N'))
$modeProbe = $null
try {
  $modeProbe = Start-Process -FilePath (Join-Path $deploymentRoot 'MacMakeover.Dock.exe') `
    -ArgumentList @('--status', '--output', ('"{0}"' -f $modeOutput)) -PassThru -WindowStyle Hidden
  if (-not $modeProbe.WaitForExit(10000)) {
    $modeProbe.Kill($true)
    throw 'Dock status query exceeded ten seconds.'
  }
  if (-not (Test-Path -LiteralPath $modeOutput)) {
    throw 'The installed Dock did not return mode status; this build may not support the mode-aware profile check.'
  }
  $modeStatus = Get-Content -LiteralPath $modeOutput -Raw | ConvertFrom-Json -AsHashtable
  if ($modeProbe.ExitCode -ne 0 -or $modeStatus.IsReachable -ne $true -or $modeStatus.Error) {
    throw "Dock mode could not be verified: $($modeStatus.Error)"
  }
  if ($modeStatus.Transitioning -ne $false -or $modeStatus.Mode -notin @('Dock', 'NativeTaskbar')) {
    throw 'Dock mode is unknown or a mode transition is still running.'
  }
  $dockMode = [string]$modeStatus.Mode
  Write-Host "Dock mode: $dockMode"
} catch {
  $failures.Add($_.Exception.Message)
} finally {
  if ($modeProbe) { $modeProbe.Dispose() }
  if (Test-Path -LiteralPath $modeOutput) { Remove-Item -LiteralPath $modeOutput -Force }
}

$manifestPath = Join-Path $deploymentRoot 'deployment-manifest.json'
$manifestExecutables = @(
  'MacMakeover.MenuBar.exe',
  'MacMakeover.MenuHost.exe',
  'MacMakeover.Dock.exe',
  'AwakeAndAvailable.exe',
  'MacMakeover.Supervisor.exe'
)
$manifestHashes = @{}
if (-not (Test-Path -LiteralPath $manifestPath)) {
  $failures.Add('Missing deployment manifest: deployment-manifest.json')
} else {
  try {
    $manifestData = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
    if ($manifestData.executables -isnot [System.Collections.IDictionary]) {
      $failures.Add('deployment-manifest.json is missing the executables hash object.')
    } else {
      $manifestHashes = $manifestData.executables
      foreach ($executable in $manifestExecutables) {
        if (-not $manifestHashes.Contains($executable) -or
            [string]::IsNullOrWhiteSpace([string]$manifestHashes[$executable])) {
          $failures.Add("deployment-manifest.json is missing a SHA256 hash for $executable.")
        }
      }
    }
    $assemblyCheck = Test-NativeShellManagedAssemblyHashes -DeploymentRoot $deploymentRoot -Manifest $manifestData
    foreach ($failure in $assemblyCheck.Failures) { $failures.Add($failure) }
    foreach ($warning in $assemblyCheck.Warnings) { $warnings.Add($warning) }
  } catch {
    $failures.Add("Failed to parse deployment manifest: $($_.Exception.Message)")
  }
}

foreach ($processDefinition in @(
    @{ Name = 'MenuBar'; Processes = $menuBar; Executable = 'MacMakeover.MenuBar.exe' }
    @{ Name = 'MenuHost'; Processes = $menuHost; Executable = 'MacMakeover.MenuHost.exe' }
    @{ Name = 'Dock'; Processes = $dock; Executable = 'MacMakeover.Dock.exe' }
    @{ Name = 'Supervisor'; Processes = $supervisor; Executable = 'MacMakeover.Supervisor.exe' }
    @{ Name = 'Awake & Available'; Processes = $awake; Executable = 'AwakeAndAvailable.exe' }
  )) {
  if ($processDefinition.Processes.Count -eq 1) {
    $procPath = $processDefinition.Processes[0].Path
    $expectedPath = Join-Path $deploymentRoot $processDefinition.Executable
    if ($procPath -ne $expectedPath) {
      $failures.Add("$($processDefinition.Name) is running outside the managed deployment: $procPath")
    } elseif ($manifestHashes.Contains($processDefinition.Executable)) {
      $runningHash = (Get-FileHash -LiteralPath $procPath -Algorithm SHA256).Hash
      $expectedExeHash = $manifestHashes[$processDefinition.Executable]
      if ($runningHash -ne $expectedExeHash) {
        $failures.Add("$($processDefinition.Name) running executable hash ($runningHash) does not match deployment manifest ($expectedExeHash).")
      }
    }
  }
}
if ($seelen.Count) { $failures.Add('Seelen is still running alongside the native shell.') }
if ($yasb.Count) { $failures.Add('YASB is still running alongside the native shell.') }
if (-not (Get-CurrentSessionProcess -ProcessName 'explorer')) { $failures.Add('Windows Explorer is not running.') }

foreach ($required in @(
    'MacMakeover.MenuBar.exe',
    'MacMakeover.MenuHost.exe',
    'MacMakeover.Dock.exe',
    'AwakeAndAvailable.exe',
    'MacMakeover.Supervisor.exe',
    'deployment-manifest.json',
    'native-taskbar-pins.json',
    'Assets\apple-mark.png',
    'Assets\Claude-Mark-32.png',
    'Assets\Grok-Mark-144.png',
    'Assets\OpenAI-Blossom.svg',
    'Assets\Fonts\Manrope-Regular.ttf',
    'Assets\Fonts\Manrope-SemiBold.ttf',
    'Assets\Fonts\JetBrainsMono-Medium.ttf',
    'Assets\Fonts\OFL-Manrope.txt',
    'Assets\Fonts\OFL-JetBrainsMono.txt'
  )) {
  $deployedFilePath = Join-Path $deploymentRoot $required
  if (-not (Test-Path -LiteralPath $deployedFilePath)) {
    $failures.Add("Missing deployed file: $required")
  } elseif ($manifestHashes.Contains($required)) {
    $actualDeployedHash = (Get-FileHash -LiteralPath $deployedFilePath -Algorithm SHA256).Hash
    $expectedHash = $manifestHashes[$required]
    if ($actualDeployedHash -ne $expectedHash) {
      $failures.Add("Deployed file hash mismatch for ${required}: expected ${expectedHash}, found ${actualDeployedHash}")
    }
  }
}

if ($SkipLiveAudioCheck) {
  Write-Host 'SKIP: live Core Audio volume test omitted by -SkipLiveAudioCheck.'
} else {
  $hostSelfTest = $null
  foreach ($attempt in 1..3) {
    $hostSelfTest = Start-Process -FilePath (Join-Path $deploymentRoot 'MacMakeover.MenuHost.exe') `
      -ArgumentList '--self-test' -Wait -PassThru -WindowStyle Hidden
    if ($hostSelfTest.ExitCode -eq 0) { break }
    Start-Sleep -Milliseconds 400
  }
  if ($hostSelfTest.ExitCode -ne 0) {
    $failures.Add("MenuHost Core Audio self-test failed after three attempts with exit code $($hostSelfTest.ExitCode).")
  }
}

$traySnapshotPath = Join-Path $env:TEMP "macmakeover-tray-apps-$PID.json"
try {
  $trayProcess = Start-Process -FilePath (Join-Path $deploymentRoot 'MacMakeover.MenuBar.exe') `
    -ArgumentList '--snapshot-tray', ('"{0}"' -f $traySnapshotPath) `
    -Wait -PassThru -WindowStyle Hidden
  if ($trayProcess.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $traySnapshotPath)) {
    $failures.Add("MenuBar tray-app snapshot failed with exit code $($trayProcess.ExitCode).")
  } else {
    $traySnapshot = @(Get-Content -LiteralPath $traySnapshotPath -Raw | ConvertFrom-Json)
    foreach ($app in $traySnapshot) {
      if ([string]::IsNullOrWhiteSpace($app.Name) -or
          [string]::IsNullOrWhiteSpace($app.ExecutablePath) -or
          -not (Test-Path -LiteralPath $app.ExecutablePath)) {
        $failures.Add('MenuBar tray-app snapshot contains an incomplete item.')
        break
      }
    }
    if (Get-CurrentSessionProcess -ProcessName 'AwakeAndAvailable') {
      if ($traySnapshot.Name -notcontains 'Awake & Available') {
        $failures.Add('Running Awake & Available is missing from the MenuBar tray-app snapshot.')
      }
    }
  }
} catch {
  $failures.Add("MenuBar tray-app snapshot threw: $($_.Exception.Message)")
} finally {
  Remove-Item -LiteralPath $traySnapshotPath -Force -ErrorAction SilentlyContinue
}

$dockExecutable = Join-Path $deploymentRoot 'MacMakeover.Dock.exe'
$runningSnapshotPath = Join-Path $env:TEMP "macmakeover-running-apps-$PID.json"
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class DockWindowProbe {
  [DllImport("user32.dll")]
  public static extern bool IsWindowVisible(IntPtr window);

  [DllImport("dwmapi.dll")]
  private static extern int DwmGetWindowAttribute(
    IntPtr window,
    int attribute,
    out int value,
    int valueSize);

  public static bool IsWindowCloaked(IntPtr window) {
    const int DwmwaCloaked = 14;
    int cloaked;
    return DwmGetWindowAttribute(window, DwmwaCloaked, out cloaked, sizeof(int)) == 0 &&
      cloaked != 0;
  }
}
'@
try {
  $snapshotProcess = Start-Process -FilePath $dockExecutable `
    -ArgumentList '--snapshot-running', ('"{0}"' -f $runningSnapshotPath) `
    -Wait -PassThru -WindowStyle Hidden
  if ($snapshotProcess.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $runningSnapshotPath)) {
    $failures.Add("Dock running-app snapshot failed with exit code $($snapshotProcess.ExitCode).")
  } else {
    $runningSnapshot = @(Get-Content -LiteralPath $runningSnapshotPath -Raw | ConvertFrom-Json)
    foreach ($app in $runningSnapshot) {
      if ([string]::IsNullOrWhiteSpace($app.Name) -or
          [string]::IsNullOrWhiteSpace($app.ProcessName) -or
          @($app.Windows).Count -eq 0) {
        $failures.Add('Dock running-app snapshot contains an incomplete item.')
        break
      }
    }
    $runningSnapshotNames = @($runningSnapshot | ForEach-Object { $_.Name })
    $knownDynamicApps = @(
      @{ Process = 'msedge'; Name = 'Microsoft Edge' }
      @{ Process = 'notepad'; Name = 'Notepad' }
      @{ Process = 'mspaint'; Name = 'Paint' }
      @{ Process = 'SnippingTool'; Name = 'Snipping Tool' }
      @{ Process = 'ApplicationFrameHost'; Name = 'Settings'; Title = 'Settings' }
    )
    foreach ($entry in $knownDynamicApps) {
      $visible = @(Get-CurrentSessionProcess -ProcessName $entry.Process |
        Where-Object {
          $_.MainWindowHandle -ne [IntPtr]::Zero -and
          [DockWindowProbe]::IsWindowVisible($_.MainWindowHandle) -and
          -not [DockWindowProbe]::IsWindowCloaked($_.MainWindowHandle) -and
          (-not $entry.ContainsKey('Title') -or $_.MainWindowTitle -eq $entry.Title)
        }).Count -gt 0
      if ($visible -and $runningSnapshotNames -notcontains $entry.Name) {
        $failures.Add("Visible unpinned app is missing from the dock snapshot: $($entry.Name)")
      }
    }
  }
} catch {
  $failures.Add("Dock running-app snapshot threw: $($_.Exception.Message)")
} finally {
  Remove-Item -LiteralPath $runningSnapshotPath -Force -ErrorAction SilentlyContinue
}

$seelenTask = Get-ScheduledTask -TaskPath '\Seelen\' -TaskName 'Seelen UI Service' -ErrorAction SilentlyContinue
if ($seelenTask -and $seelenTask.State -ne 'Disabled') {
  $failures.Add('Seelen is still enabled at logon.')
}

$taskDefinitions = @(
  @{ Name = 'MacMakeover Shell - MenuHost'; Executable = 'MacMakeover.MenuHost.exe' }
  @{ Name = 'MacMakeover Shell - MenuBar'; Executable = 'MacMakeover.MenuBar.exe' }
  @{ Name = 'MacMakeover Shell - Dock'; Executable = 'MacMakeover.Dock.exe' }
  @{ Name = 'MacMakeover Shell - Awake'; Executable = 'AwakeAndAvailable.exe' }
  @{ Name = 'MacMakeover Shell - Supervisor'; Executable = 'MacMakeover.Supervisor.exe' }
)
$currentIdentity = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$currentUserName = ($currentIdentity -split '\\')[-1]
$currentSessionId = [Diagnostics.Process]::GetCurrentProcess().SessionId
function Test-SameUserId([string]$Actual) {
  if ([string]::IsNullOrWhiteSpace($Actual)) { return $false }
  return $Actual -eq $currentIdentity -or ($Actual -split '\\')[-1] -eq $currentUserName
}
function Test-TaskDuration($Actual, [TimeSpan]$Expected) {
  if ($Actual -is [TimeSpan]) { return $Actual -eq $Expected }
  try {
    return [Xml.XmlConvert]::ToTimeSpan([string]$Actual) -eq $Expected
  } catch {
    return $false
  }
}
foreach ($definition in $taskDefinitions) {
  $task = Get-ScheduledTask -TaskName $definition.Name -ErrorAction SilentlyContinue
  if (-not $task) {
    $failures.Add("$($definition.Name) is not registered at logon.")
    continue
  }
  if ($task.State -ne 'Running') {
    $failures.Add("$($definition.Name) is not supervising its process; state is $($task.State).")
  }
  $action = @($task.Actions)[0]
  if (@($task.Actions).Count -ne 1 -or -not $action -or
      $action.Execute -ne (Join-Path $deploymentRoot $definition.Executable) -or
      -not [string]::IsNullOrWhiteSpace($action.Arguments)) {
    $failures.Add("$($definition.Name) does not launch the managed executable.")
  }
  if ($task.Principal.LogonType -ne 'Interactive' -or
      $task.Principal.RunLevel -ne 'Limited' -or
      -not (Test-SameUserId $task.Principal.UserId)) {
    $failures.Add("$($definition.Name) is not bound to the unelevated interactive user session.")
  }
  $triggers = @($task.Triggers)
  $logonTriggers = @($triggers | Where-Object { $_.CimClass.CimClassName -eq 'MSFT_TaskLogonTrigger' })
  $timeTriggers = @($triggers | Where-Object { $_.CimClass.CimClassName -eq 'MSFT_TaskTimeTrigger' })
  if ($logonTriggers.Count -ne 1 -or
      -not $logonTriggers[0].Enabled -or
      -not (Test-SameUserId $logonTriggers[0].UserId)) {
    $failures.Add("$($definition.Name) is missing its logon trigger.")
  }
  if ($definition.Name -eq 'MacMakeover Shell - Supervisor') {
    if ($timeTriggers.Count -ne 1 -or
        -not $timeTriggers[0].Enabled -or
        -not (Test-TaskDuration $timeTriggers[0].Repetition.Interval (New-TimeSpan -Minutes 1))) {
      $failures.Add("$($definition.Name) is missing its one-minute watchdog health trigger.")
    }
  } elseif ($triggers.Count -ne 1) {
    $failures.Add("$($definition.Name) has unexpected startup triggers.")
  }
  if ($task.Settings.MultipleInstances -ne 'IgnoreNew' -or
      $task.Settings.RestartCount -ne 3 -or
      -not (Test-TaskDuration $task.Settings.RestartInterval (New-TimeSpan -Minutes 1)) -or
      -not $task.Settings.Enabled -or
      -not $task.Settings.StartWhenAvailable -or
      $task.Settings.IdleSettings.StopOnIdleEnd -or
      -not (Test-TaskDuration $task.Settings.ExecutionTimeLimit ([TimeSpan]::Zero)) -or
      $task.Settings.DisallowStartIfOnBatteries -or
      $task.Settings.StopIfGoingOnBatteries) {
    $failures.Add("$($definition.Name) does not have the required resilience settings.")
  }
}
foreach ($processDefinition in @(
    @{ Name = 'MenuBar'; Processes = $menuBar }
    @{ Name = 'MenuHost'; Processes = $menuHost }
    @{ Name = 'Dock'; Processes = $dock }
    @{ Name = 'Supervisor'; Processes = $supervisor }
    @{ Name = 'Awake & Available'; Processes = $awake }
  )) {
  if ($processDefinition.Processes.Count -eq 1 -and
      $processDefinition.Processes[0].SessionId -ne $currentSessionId) {
    $failures.Add("$($processDefinition.Name) is not running in the current interactive session.")
  }
}
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runValues = Get-ItemProperty -LiteralPath $runKey -ErrorAction SilentlyContinue
foreach ($legacyRunValue in 'MacMakeoverMenuHost', 'MacMakeoverMenuBar', 'MacMakeoverDock', 'MacMakeoverAwakeAndAvailable') {
  if ($runValues -and $runValues.PSObject.Properties.Name -contains $legacyRunValue) {
    $failures.Add("Legacy startup entry remains and can race the persistent tasks: $legacyRunValue")
  }
}
$startupDelayProperty = Get-ItemProperty `
  'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize' `
  -Name StartupDelayInMSec -ErrorAction SilentlyContinue
$startupDelay = Get-NativeShellOptionalProperty $startupDelayProperty 'StartupDelayInMSec'
if ($startupDelay -ne 0) {
  $failures.Add('Explorer startup delay is enabled; the menu bar and dock may appear about a minute late after sign-in.')
}

$mod = Get-ItemProperty -LiteralPath $modRegistry -ErrorAction SilentlyContinue
if ($mod -and -not (Get-NativeShellOptionalProperty $mod 'Disabled')) {
  $failures.Add('Windows 11 Taskbar Styler must stay disabled while MacMakeover.Dock owns the production dock.')
}
$windhawkService = Get-Service -Name Windhawk -ErrorAction SilentlyContinue
if ($windhawkService -and ($windhawkService.Status -eq 'Running' -or $windhawkService.StartType -eq 'Automatic')) {
  $failures.Add('Windhawk service must remain stopped and non-automatic in the production profile.')
}
$windhawkUiTask = Get-ScheduledTask -TaskName 'WindhawkRunUITask' -ErrorAction SilentlyContinue
if ($windhawkUiTask -and $windhawkUiTask.State -ne 'Disabled') {
  $failures.Add('Windhawk UI recovery task must remain disabled in the production profile.')
}
$advancedSettings = Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -ErrorAction SilentlyContinue
$advancedSearch = Get-NativeShellOptionalProperty $advancedSettings 'SearchboxTaskbarMode'
$searchSettings = Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Search' -ErrorAction SilentlyContinue
$searchMode = Get-NativeShellOptionalProperty $searchSettings 'SearchboxTaskbarMode'
$searchModeCache = Get-NativeShellOptionalProperty $searchSettings 'SearchboxTaskbarModeCache'
if ($advancedSearch -ne 0 -or
    $searchMode -ne 0 -or
    $searchModeCache -ne 0) {
  $failures.Add('Windows Search settings are missing or not set to hidden in the Explorer Advanced/Search registry values.')
}

if (-not ('NativeShellProfileDpi' -as [type])) {
  Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class NativeShellProfileDpi {
  [DllImport("user32.dll")]
  public static extern IntPtr SetProcessDpiAwarenessContext(IntPtr value);
}
'@
}
[void][NativeShellProfileDpi]::SetProcessDpiAwarenessContext([IntPtr](-4))
Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class NativeShellProbe {
  [DllImport("user32.dll")]
  public static extern bool IsWindowVisible(IntPtr window);
  [DllImport("user32.dll")]
  public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)]
  public static extern int GetClassName(IntPtr window, System.Text.StringBuilder className, int maxCount);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)]
  public static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int maxCount);
  [DllImport("user32.dll")]
  public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
  [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
  public static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
  [DllImport("user32.dll")]
  public static extern bool GetWindowRect(IntPtr window, out Rect rectangle);
  [StructLayout(LayoutKind.Sequential)]
  public struct AppBarData { public int Size; public IntPtr Window; public uint Callback; public uint Edge; public Rect Bounds; public IntPtr Parameter; }
  [DllImport("shell32.dll")]
  public static extern UIntPtr SHAppBarMessage(uint message, ref AppBarData data);
  public struct Rect { public int Left; public int Top; public int Right; public int Bottom; }
  public delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);
}
'@
$taskbarWindows = [System.Collections.Generic.List[System.IntPtr]]::new()
$visibleDockWindows = [System.Collections.Generic.List[System.IntPtr]]::new()
$dockSurfaceWindows = [System.Collections.Generic.List[System.IntPtr]]::new()
$dockGapWindows = [System.Collections.Generic.List[System.IntPtr]]::new()
$explorerIds = @(Get-CurrentSessionProcess -ProcessName 'explorer' | ForEach-Object { $_.Id })
$enumTaskbars = [NativeShellProbe+EnumWindowsProc]{
  param([IntPtr]$window, [IntPtr]$parameter)
  $className = [Text.StringBuilder]::new(64)
  [void][NativeShellProbe]::GetClassName($window, $className, $className.Capacity)
  $processId = [uint32]0
  [void][NativeShellProbe]::GetWindowThreadProcessId($window, [ref]$processId)
  if ($className.ToString() -in @('Shell_TrayWnd', 'Shell_SecondaryTrayWnd') -and $processId -in $explorerIds) {
    $taskbarWindows.Add($window)
  }
  if ($dock.Count -eq 1 -and $processId -eq $dock[0].Id) {
    $title = [Text.StringBuilder]::new(128)
    [void][NativeShellProbe]::GetWindowText($window, $title, $title.Capacity)
    if ($title.ToString() -eq 'Vesper Dock Work Area') { $dockGapWindows.Add($window) }
    if ($title.ToString() -eq 'Vesper Dock') { $dockSurfaceWindows.Add($window) }
  }
  if ($dockSurfaceWindows.Contains($window) -and
      [NativeShellProbe]::IsWindowVisible($window) -and
      (([NativeShellProbe]::GetWindowLongPtr($window, -20).ToInt64() -band 8) -ne 0)) {
    $visibleDockWindows.Add($window)
  }
  return $true
}
[void][NativeShellProbe]::EnumWindows($enumTaskbars, [IntPtr]::Zero)
if ($taskbarWindows.Count -lt [Windows.Forms.Screen]::AllScreens.Count) {
  $failures.Add('The native taskbar work-area owner is missing.')
}
foreach ($taskbarWindow in $taskbarWindows) {
  if ($dockMode -eq 'Dock' -and [NativeShellProbe]::IsWindowVisible($taskbarWindow)) {
    $failures.Add('A duplicate primary or secondary native taskbar is visible behind MacMakeover.Dock.')
  } elseif ($dockMode -eq 'NativeTaskbar' -and -not [NativeShellProbe]::IsWindowVisible($taskbarWindow)) {
    $failures.Add('Native-tray mode has a hidden Explorer taskbar.')
  }
}
if ($dockMode -eq 'Dock' -and $visibleDockWindows.Count -ne [Windows.Forms.Screen]::AllScreens.Count) {
  $failures.Add("Expected one visible topmost dock per display; found $($visibleDockWindows.Count).")
}
if ($dockMode -eq 'Dock' -and $dockGapWindows.Count -ne [Windows.Forms.Screen]::AllScreens.Count) {
  $failures.Add("Expected one Dock work-area AppBar window per display; found $($dockGapWindows.Count).")
}
if ($dockMode -eq 'NativeTaskbar' -and ($dockSurfaceWindows.Count -ne 0 -or $dockGapWindows.Count -ne 0)) {
  $failures.Add("Native-tray mode retained $($dockSurfaceWindows.Count) Dock windows and $($dockGapWindows.Count) Dock work-area AppBar windows.")
}
$appBarState = New-Object NativeShellProbe+AppBarData
$appBarState.Size = [Runtime.InteropServices.Marshal]::SizeOf($appBarState)
$nativeAutoHide = ([NativeShellProbe]::SHAppBarMessage(4, [ref]$appBarState).ToUInt64() -band 1) -ne 0

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class DockProfileDpiProbe {
  [StructLayout(LayoutKind.Sequential)]
  public struct NativePoint { public int X; public int Y; }
  [DllImport("user32.dll")]
  public static extern IntPtr MonitorFromPoint(NativePoint pt, uint flags);
  [DllImport("shcore.dll")]
  public static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
  public static int GetDpi(int centerX, int centerY) {
    try {
      var pt = new NativePoint { X = centerX, Y = centerY };
      var mon = MonitorFromPoint(pt, 2);
      if (mon != IntPtr.Zero && GetDpiForMonitor(mon, 0, out var dpiX, out _) == 0 && dpiX >= 96) return (int)dpiX;
    } catch {}
    return 0;
  }
}
'@

foreach ($screen in [Windows.Forms.Screen]::AllScreens) {
  if ($screen.WorkingArea.Top -le $screen.Bounds.Top) {
    $failures.Add("$($screen.DeviceName) has no reserved top menu-bar work area.")
  }
  if ($dockMode -eq 'NativeTaskbar') {
    $screenTaskbars = @($taskbarWindows | Where-Object {
        [Windows.Forms.Screen]::FromHandle($_).DeviceName -eq $screen.DeviceName
      })
    if ($screenTaskbars.Count -ne 1) {
      $failures.Add("$($screen.DeviceName) has $($screenTaskbars.Count) Explorer taskbars in native-tray mode; expected one.")
      continue
    }
    $nativeBounds = New-Object NativeShellProbe+Rect
    [void][NativeShellProbe]::GetWindowRect($screenTaskbars[0], [ref]$nativeBounds)
    $nativeBottom = if ($nativeAutoHide) { $screen.Bounds.Bottom } else { $nativeBounds.Top }
    if ($screen.WorkingArea.Bottom -ne $nativeBottom) {
      $failures.Add("$($screen.DeviceName) retains an unexpected bottom work area in native-tray mode: $($screen.WorkingArea.Bottom); expected $nativeBottom from Explorer's taskbar.")
    }
    continue
  }
  if ($dockMode -ne 'Dock') { continue }
  if ($screen.WorkingArea.Bottom -ge $screen.Bounds.Bottom) {
    $failures.Add("$($screen.DeviceName) has no reserved bottom dock work area.")
  }
  $centerX = $screen.Bounds.Left + [int]($screen.Bounds.Width / 2)
  $centerY = $screen.Bounds.Top + [int]($screen.Bounds.Height / 2)
  $dpi = [DockProfileDpiProbe]::GetDpi($centerX, $centerY)
  if ($dpi -lt 96) {
    $failures.Add("Could not determine monitor DPI for $($screen.DeviceName); exact Dock reservation cannot be verified.")
    continue
  }
  $dpiScale = [Math]::Max(1.0, $dpi / 96.0)
  $screenFloor = if ($screen.Primary) { 1.0 } else { 1.5 }
  $visualScale = [Math]::Max($dpiScale, $screenFloor)
  $expectedReservation = [int][Math]::Round(48 * $visualScale) + [int][Math]::Round(8 * $visualScale)

  $bottomReservation = $screen.Bounds.Bottom - $screen.WorkingArea.Bottom
  if ($bottomReservation -ne $expectedReservation) {
    $failures.Add("$($screen.DeviceName) reserves $bottomReservation px at the bottom; exact expected reservation is $expectedReservation px based on Dock scaling policy.")
  }
}

$protocols = @(
  'macmakeover-apple-menu',
  'macmakeover-control-center',
  'macmakeover-network',
  'macmakeover-bluetooth',
  'macmakeover-notification-center'
)
foreach ($protocol in $protocols) {
  $commandProperty = Get-ItemProperty -LiteralPath "Registry::HKEY_CURRENT_USER\Software\Classes\$protocol\shell\open\command" -ErrorAction SilentlyContinue
  $command = Get-NativeShellOptionalProperty $commandProperty '(default)'
  if ([string]::IsNullOrWhiteSpace($command)) {
    $failures.Add("Protocol is not registered: $protocol")
  } elseif ($command -match 'wscript|powershell') {
    $failures.Add("Protocol uses a visible or slow launcher: $protocol")
  } elseif ($protocol -ne 'macmakeover-notification-center' -and
            $command -notmatch [regex]::Escape((Join-Path $deploymentRoot 'MacMakeover.MenuHost.exe'))) {
    $failures.Add("Protocol does not use the deployed resident MenuHost: $protocol")
  }
}

$wallpaperProperty = Get-ItemProperty 'HKCU:\Control Panel\Desktop' -Name Wallpaper -ErrorAction SilentlyContinue
$wallpaper = Get-NativeShellOptionalProperty $wallpaperProperty 'Wallpaper'
if ($wallpaper -notmatch 'MacMakeover\\wallpapers\\mac-wallpaper\.jpg$' -or -not (Test-Path -LiteralPath $wallpaper)) {
  $failures.Add('The Mac wallpaper is not applied from the managed local copy.')
} else {
  $wallpaperAsset = Join-Path $repoRoot 'assets\wallpapers\mac-wallpaper.jpg'
  if ((Get-FileHash -LiteralPath $wallpaper -Algorithm SHA256).Hash -ne
      (Get-FileHash -LiteralPath $wallpaperAsset -Algorithm SHA256).Hash) {
    $failures.Add('The applied wallpaper differs from the repository-managed Big Sur (Day) asset.')
  }
}
$wallpaperPolicy = $null
$wallpaperPolicyStyle = $null
$validWallpaperPaths = [System.Collections.Generic.List[string]]::new()
if ($wallpaper) { $validWallpaperPaths.Add([IO.Path]::GetFullPath($wallpaper)) }
$wallpaperPolicyProperty = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\System' `
  -Name Wallpaper, WallpaperStyle -ErrorAction SilentlyContinue
if ($wallpaperPolicyProperty) {
  $wallpaperPolicy = Get-NativeShellOptionalProperty $wallpaperPolicyProperty 'Wallpaper'
  $wallpaperPolicyStyle = Get-NativeShellOptionalProperty $wallpaperPolicyProperty 'WallpaperStyle'
}
if (-not [string]::IsNullOrWhiteSpace($wallpaperPolicy)) {
  $managedPolicyWallpaper = Join-Path $env:LOCALAPPDATA 'MacMakeover\wallpapers\mac-wallpaper-policy.png'
  if (-not (Test-Path -LiteralPath $wallpaperPolicy) -or
      -not (Test-Path -LiteralPath $managedPolicyWallpaper) -or
      (Get-FileHash -LiteralPath $wallpaperPolicy -Algorithm SHA256).Hash -ne
      (Get-FileHash -LiteralPath $managedPolicyWallpaper -Algorithm SHA256).Hash) {
    $failures.Add("The active MDM policy does not resolve to the managed Big Sur wallpaper: $wallpaperPolicy")
  } else {
    $validWallpaperPaths.Add([IO.Path]::GetFullPath($wallpaperPolicy))
  }
  if ($wallpaperPolicyStyle -ne '4') {
    $failures.Add("The active MDM wallpaper is not configured for edge-to-edge Fill: $wallpaperPolicyStyle")
  }

  $userSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
  $policyManagerCurrentPath = "Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\PolicyManager\current\$userSid\ADMX_Desktop"
  $policyManagerCurrent = Get-ItemProperty -LiteralPath $policyManagerCurrentPath -ErrorAction SilentlyContinue
  $instanceDataProperty = if ($policyManagerCurrent) {
    $policyManagerCurrent.PSObject.Properties['Wallpaper_ADMXInstanceData']
  } else { $null }
  if ($instanceDataProperty) {
    $providerPath = "Registry::HKEY_LOCAL_MACHINE\$($instanceDataProperty.Value)"
    $provider = Get-ItemProperty -LiteralPath $providerPath -ErrorAction SilentlyContinue
    $providerWallpaperProperty = if ($provider) { $provider.PSObject.Properties['Wallpaper'] } else { $null }
    if (-not $providerWallpaperProperty -or [string]$providerWallpaperProperty.Value -notmatch 'WallpaperStyle" value="4"') {
      $failures.Add('The MDM provider source can reapply a non-Fill wallpaper style.')
    }
  }
}
$virtualDesktopWallpapers = Get-ChildItem `
  'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops\Desktops' `
  -ErrorAction SilentlyContinue | ForEach-Object {
    $desktopWallpaperProperty = Get-ItemProperty -LiteralPath $_.PSPath -Name Wallpaper -ErrorAction SilentlyContinue
    Get-NativeShellOptionalProperty $desktopWallpaperProperty 'Wallpaper'
  }
if ($virtualDesktopWallpapers | Where-Object {
    $_ -and -not $validWallpaperPaths.Contains([IO.Path]::GetFullPath([string]$_))
  }) {
  $failures.Add('One or more virtual desktops still override the managed Big Sur wallpaper.')
}

$hotCornerProcesses = Get-CimInstance Win32_Process -Filter "Name='powershell.exe' OR Name='pwsh.exe'" |
  Where-Object {
    $_.SessionId -eq $currentSessionId -and
    $_.CommandLine -match '(?i)(?:^|\s)-File\s+["'']?[^"'']*start-hot-corners\.ps1(?:["'']|\s|$)'
  }
if ($hotCornerProcesses) {
  $failures.Add('The polling hot-corner helper is still running.')
}
$hotCornerStartupRoot = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Startup'
$hotCornerStartupArtifacts = @(
  Get-ChildItem -LiteralPath $hotCornerStartupRoot -File -Filter 'Mac Makeover Hot Corners.lnk*' -ErrorAction SilentlyContinue
)
if ($hotCornerStartupArtifacts.Count -gt 0) {
  $artifactNames = $hotCornerStartupArtifacts.Name -join ', '
  $failures.Add("Retired global hot-corner artifacts remain in the Startup folder: $artifactNames")
}
$wallpaperGuard = Get-ScheduledTask -TaskName 'MacMakeover Wallpaper Guard' -ErrorAction SilentlyContinue
$guardLaunchOk = $false
if ($wallpaperGuard -and $wallpaperGuard.Settings.Enabled) {
  $guardActions = @($wallpaperGuard.Actions)
  if ($guardActions.Count -eq 1) {
    $guardExecute = [string]$guardActions[0].Execute
    $guardArguments = [string]$guardActions[0].Arguments
    # One action only: joining every action let a conhost.exe entry borrow
    # --headless and the script name from a different action. -File must be its
    # own argument so a space in the user-profile path cannot split the script.
    $guardLaunchOk = $guardExecute -match '(?i)(?:^|[\\/])conhost\.exe$' -and
      $guardArguments -match '(?i)(?:^|\s)--headless(?:\s|$)' -and
      $guardArguments -match '(?i)(?:^|[\\/"])powershell\.exe(?:"|\s|$)' -and
      $guardArguments -match '(?i)(?:^|\s)-NoProfile(?:\s|$)' -and
      $guardArguments -match '(?i)(?:^|\s)-NonInteractive(?:\s|$)' -and
      $guardArguments -match '(?i)(?:^|\s)-ExecutionPolicy\s+Bypass(?:\s|$)' -and
      $guardArguments -match '(?i)(?:^|\s)-File\s+(?:"[^"]*Repair-NativeWallpaperPolicy\.ps1"|\S*Repair-NativeWallpaperPolicy\.ps1)(?:\s|$)'
  }
}
if (-not $guardLaunchOk) {
  $failures.Add('The MDM wallpaper repair guard is not installed, enabled, and headless.')
}

$pinManifest = Get-Content -LiteralPath (Join-Path $repoRoot 'config\native-taskbar-pins.json') -Raw |
  ConvertFrom-Json
$taskband = Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband' -ErrorAction SilentlyContinue
$taskbandText = ''
foreach ($valueName in @('Favorites', 'FavoritesResolve')) {
  $binaryPins = Get-NativeShellOptionalProperty $taskband $valueName
  if ($binaryPins -is [byte[]]) { $taskbandText += [Text.Encoding]::Unicode.GetString($binaryPins) }
  elseif ($null -ne $binaryPins) { $warnings.Add("Taskband $valueName is not binary; verifying pins through shortcuts instead.") }
}
$shortcutRoot = Join-Path $env:APPDATA 'Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar'
foreach ($pin in $pinManifest.pins) {
  $foundInTaskband = @($pin.taskbandPatterns | Where-Object {
      $taskbandText.IndexOf([string]$_, [StringComparison]::OrdinalIgnoreCase) -ge 0
    }).Count -gt 0
  $foundShortcut = Test-Path -LiteralPath (Join-Path $shortcutRoot "$($pin.name).lnk")
  if (-not $foundInTaskband -and -not $foundShortcut) {
    $failures.Add("Required native taskbar pin is missing: $($pin.name)")
  }
}

if ($menuBar.Count -eq 1 -and $menuBar[0].WorkingSet64 -gt 100MB) {
  $failures.Add("MenuBar memory exceeds 100 MB: $([math]::Round($menuBar[0].WorkingSet64 / 1MB, 1)) MB")
}
if ($menuHost.Count -eq 1 -and $menuHost[0].WorkingSet64 -gt 100MB) {
  $failures.Add("MenuHost memory exceeds 100 MB: $([math]::Round($menuHost[0].WorkingSet64 / 1MB, 1)) MB")
}
if ($dock.Count -eq 1 -and $dock[0].WorkingSet64 -gt 150MB) {
  $failures.Add("Dock memory exceeds 150 MB: $([math]::Round($dock[0].WorkingSet64 / 1MB, 1)) MB")
}
$shellWorkingSet = @($menuBar + $menuHost + $dock + $supervisor | ForEach-Object { $_.WorkingSet64 } |
    Measure-Object -Sum).Sum
if ($shellWorkingSet -gt 300MB) {
  $failures.Add("Native shell memory exceeds 300 MB: $([math]::Round($shellWorkingSet / 1MB, 1)) MB")
}

$menuBarLog = Join-Path $env:LOCALAPPDATA 'MacMakeover\menu-bar.log'
if (Test-Path -LiteralPath $menuBarLog) {
  $menuBarStartedAt = if ($menuBar.Count -eq 1) { $menuBar[0].StartTime.AddSeconds(-1) } else { Get-Date }
  $recentErrors = Get-Content -LiteralPath $menuBarLog -Tail 200 |
    Where-Object {
      if ($_ -notmatch 'exception|failed') { return $false }
      if ($_ -notmatch '^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2})') { return $true }
      [datetime]::ParseExact($Matches[1], 'yyyy-MM-ddTHH:mm:ss', $null) -ge $menuBarStartedAt
    }
  if ($recentErrors) {
    $warnings.Add('Recent MenuBar diagnostics contain an error; inspect menu-bar.log.')
  }
}

foreach ($warning in $warnings) { Write-Warning $warning }
if ($failures.Count) {
  foreach ($failure in $failures) { Write-Error $failure -ErrorAction Continue }
  exit 1
}

$barMb = [math]::Round($menuBar[0].WorkingSet64 / 1MB, 1)
$hostMb = [math]::Round($menuHost[0].WorkingSet64 / 1MB, 1)
$dockMb = [math]::Round($dock[0].WorkingSet64 / 1MB, 1)
$supervisorMb = [math]::Round($supervisor[0].WorkingSet64 / 1MB, 1)
$shellMb = [math]::Round($shellWorkingSet / 1MB, 1)
Write-Host ('PASS: native shell is coherent. MenuBar {0} MB; MenuHost {1} MB; Dock {2} MB; Supervisor {3} MB; total {4} MB.' -f $barMb, $hostMb, $dockMb, $supervisorMb, $shellMb)
exit 0
