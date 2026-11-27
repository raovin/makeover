[CmdletBinding()]
param(
  [string]$DeploymentRoot = (Join-Path $env:LOCALAPPDATA 'MacMakeover\bin'),
  # Retained for caller compatibility; preflight no longer performs network downloads.
  [switch]$SkipDownloadCheck,
  [switch]$SkipLiveAudioCheck
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'NativeShellTasks.ps1')

$failures = [System.Collections.Generic.List[string]]::new()
$warnings = [System.Collections.Generic.List[string]]::new()
$repoRoot = Split-Path -Parent $PSScriptRoot
foreach ($required in @(
    (Join-Path $DeploymentRoot 'MacMakeover.MenuBar.exe'),
    (Join-Path $DeploymentRoot 'MacMakeover.MenuHost.exe'),
    (Join-Path $DeploymentRoot 'MacMakeover.Dock.exe'),
    (Join-Path $DeploymentRoot 'AwakeAndAvailable.exe'),
    (Join-Path $DeploymentRoot 'MacMakeover.Supervisor.exe'),
    (Join-Path $DeploymentRoot 'deployment-manifest.json'),
    (Join-Path $DeploymentRoot 'native-taskbar-pins.json'),
    (Join-Path $DeploymentRoot 'Assets\apple-mark.png'),
    (Join-Path $DeploymentRoot 'Assets\Claude-Mark-32.png'),
    (Join-Path $DeploymentRoot 'Assets\Grok-Mark-144.png'),
    (Join-Path $DeploymentRoot 'Assets\OpenAI-Blossom.svg'),
    (Join-Path $DeploymentRoot 'Assets\Fonts\Manrope-Regular.ttf'),
    (Join-Path $DeploymentRoot 'Assets\Fonts\Manrope-SemiBold.ttf'),
    (Join-Path $DeploymentRoot 'Assets\Fonts\JetBrainsMono-Medium.ttf'),
    (Join-Path $DeploymentRoot 'Assets\Fonts\OFL-Manrope.txt'),
    (Join-Path $DeploymentRoot 'Assets\Fonts\OFL-JetBrainsMono.txt'),
    (Join-Path $repoRoot 'assets\wallpapers\mac-wallpaper.jpg')
  )) {
  if (-not (Test-Path -LiteralPath $required)) {
    $failures.Add("Missing preflight dependency: $required")
  }
}

$manifestPath = Join-Path $DeploymentRoot 'deployment-manifest.json'
if (Test-Path -LiteralPath $manifestPath) {
  try {
    $manifestData = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
    $executableCheck = Test-NativeShellExecutableHashes -DeploymentRoot $DeploymentRoot -Manifest $manifestData
    foreach ($failure in $executableCheck.Failures) { $failures.Add($failure) }
    $assemblyCheck = Test-NativeShellManagedAssemblyHashes -DeploymentRoot $DeploymentRoot -Manifest $manifestData
    foreach ($failure in $assemblyCheck.Failures) { $failures.Add($failure) }
    foreach ($warning in $assemblyCheck.Warnings) { $warnings.Add($warning) }
  } catch {
    $failures.Add("Could not verify managed-assembly manifest: $($_.Exception.Message)")
  }
}

$wallpaperAsset = Join-Path $repoRoot 'assets\wallpapers\mac-wallpaper.jpg'
$wallpaperHash = 'D228004F1A1DD90FA49EF04C7799AD80D98E6B19CC1C7CF28C7D484B86A8759D'
if ((Test-Path -LiteralPath $wallpaperAsset) -and
    (Get-FileHash -LiteralPath $wallpaperAsset -Algorithm SHA256).Hash -ne $wallpaperHash) {
  $failures.Add('The managed wallpaper is not the archived Seelen Big Sur (Day) asset.')
}

$archiveScriptsRoot = Join-Path $repoRoot 'archive\seelen-ui\scripts'
$scriptPaths = @(
  Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.ps1' -File | Select-Object -ExpandProperty FullName
  if (Test-Path -LiteralPath $archiveScriptsRoot) {
    Get-ChildItem -LiteralPath $archiveScriptsRoot -Filter '*.ps1' -File | Select-Object -ExpandProperty FullName
  }
)
foreach ($scriptPath in $scriptPaths) {
  $scriptName = [IO.Path]::GetRelativePath($repoRoot, $scriptPath)
  $tokens = $null
  $parseErrors = $null
  [void][System.Management.Automation.Language.Parser]::ParseFile(
    $scriptPath,
    [ref]$tokens,
    [ref]$parseErrors)
  foreach ($parseError in $parseErrors) {
    $failures.Add("PowerShell parse error in ${scriptName}: $($parseError.Message)")
  }
}

foreach ($elevatedScript in @('Switch-To-NativeShell.ps1', 'Invoke-NativeShellPromotion.ps1')) {
  $firstLine = Get-Content -LiteralPath (Join-Path $PSScriptRoot $elevatedScript) -TotalCount 1
  if ($firstLine -ne '#Requires -RunAsAdministrator') {
    $failures.Add("$elevatedScript is missing its elevation guard.")
  }
}

foreach ($userScript in @('Prepare-NativeShellUserProfile.ps1', 'Complete-NativeShellPromotion.ps1')) {
  $firstLine = Get-Content -LiteralPath (Join-Path $PSScriptRoot $userScript) -TotalCount 1
  if ($firstLine -eq '#Requires -RunAsAdministrator') {
    $failures.Add("$userScript must run in the unelevated user token.")
  }
}

$menuBarSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\MacMakeover.MenuBar\MenuBarForm.cs') -Raw
$menuBarProgramSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\MacMakeover.MenuBar\Program.cs') -Raw
$systemStateSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\MacMakeover.MenuBar\SystemState.cs') -Raw
$switchSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Switch-To-NativeShell.ps1') -Raw
$menuHostSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\MacMakeover.MenuHost\Program.cs') -Raw
$dockSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\MacMakeover.Dock\Program.cs') -Raw
$dockContextSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\MacMakeover.Dock\DockContext.cs') -Raw
$dockModeSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\MacMakeover.Dock\DockModeController.cs') -Raw
$dockModeProtocolSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\Shared\DockModeProtocol.cs') -Raw
$activationSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\Shared\AppWindowActivation.cs') -Raw
$dockIconSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\MacMakeover.Dock\DockIconLoader.cs') -Raw
$buildSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Build-NativeShell.ps1') -Raw
$promoteSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Promote-NativeShell.ps1') -Raw
$prepareSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Prepare-NativeShellUserProfile.ps1') -Raw
$installSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Install-NativeShell.ps1') -Raw
$requestSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Request-NativeShellPromotion.ps1') -Raw
$invokeSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Invoke-NativeShellPromotion.ps1') -Raw
$completeSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Complete-NativeShellPromotion.ps1') -Raw
$taskSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'NativeShellTasks.ps1') -Raw
$profileSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Test-NativeShellProfile.ps1') -Raw
$pinTestSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Test-NativeTaskbarPins.ps1') -Raw
$nativeSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\MacMakeover.MenuBar\NativeMethods.cs') -Raw
$trayAppsSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\MacMakeover.MenuBar\TrayApps.cs') -Raw
$awakeProgramSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\AwakeAndAvailable\Program.cs') -Raw
$awakeContextSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\AwakeAndAvailable\TrayApplicationContext.cs') -Raw
$seelenRestoreSource = Get-Content -LiteralPath (Join-Path $repoRoot 'archive\seelen-ui\scripts\Restore-SeelenProfile.ps1') -Raw
$performanceSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Measure-ShellPerformance.ps1') -Raw
$regressionSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Test-NativeShellRegression.ps1') -Raw
$supervisorSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\MacMakeover.Supervisor\Program.cs') -Raw
$aiProviderUsageSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\MacMakeover.MenuBar\AiProviderUsage.cs') -Raw
$geminiReaderSource = [regex]::Match(
  $aiProviderUsageSource,
  'internal sealed class GeminiUsageReader[\s\S]*?(?=internal sealed class AiProviderUsageCoordinator)'
).Value
if ([string]::IsNullOrWhiteSpace($geminiReaderSource) -or
    $geminiReaderSource -match '\bProcess\b|ProviderExecutableLocator|BuildStartInfo' -or
    $geminiReaderSource -notmatch 'UnavailableReason') {
  $failures.Add('Automatic Gemini usage refresh must remain passive and must never launch AGY or a browser sign-in flow.')
}
$stagedPreflight = $prepareSource.IndexOf('Invoke-NativeShellPreflight -DeploymentRoot $artifactRoot', [StringComparison]::Ordinal)
$firstShellStop = $prepareSource.IndexOf('Stop-NativeShellTasks -DeploymentRoot $deploymentRoot', [StringComparison]::Ordinal)
if ($stagedPreflight -lt 0 -or $firstShellStop -le $stagedPreflight -or
    $taskSource -notmatch '\$global:LASTEXITCODE -ne 0' -or
    $promoteSource -notmatch 'if \(\$shellTouched\)' -or
    $prepareSource -notmatch '\$ShellTouched\.Value = \$true') {
  $failures.Add('Promotion must reject a failing staged preflight before stopping the shell, and avoid recovery restarts when preparation never touched it.')
}
$prepareSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Prepare-NativeShellUserProfile.ps1') -Raw
if ($buildSource -notmatch 'MacMakeover\\native-shell-build') {
  $failures.Add('The standalone build must default to staging and must not overwrite the running shell.')
}
if ($taskSource -notmatch 'Register-ScheduledTask' -or
    $taskSource -notmatch 'LogonType Interactive' -or
    $taskSource -notmatch 'Persistent native-shell task is disabled' -or
    $taskSource -notmatch 'Export-ScheduledTask' -or
    $taskSource -notmatch 'DontStopOnIdleEnd' -or
    $taskSource -notmatch 'RepetitionInterval \(New-TimeSpan -Minutes 1\)' -or
    $taskSource -notmatch 'did not start its interactive process within 8 seconds' -or
    $taskSource -notmatch 'Stop-Process -Force' -or
    $taskSource -notmatch 'Start-ScheduledTask' -or
    $completeSource -notmatch 'Start-NativeShellTasks' -or
    $promoteSource -notmatch 'Start-NativeShellTasks') {
  $failures.Add('Native-shell lifetime is not detached from the invoking terminal through interactive scheduled tasks.')
}
if ($prepareSource -notmatch "MacMakeoverMenuHost', 'MacMakeoverMenuBar', 'MacMakeoverDock', 'MacMakeoverAwakeAndAvailable" -or
    $prepareSource -notmatch 'Remove-ItemProperty' -or
    $prepareSource -notmatch 'Register-NativeShellTasks') {
  $failures.Add('Legacy Run-key startup entries can race the persistent native-shell tasks.')
}
if ($installSource -notmatch 'Promote-NativeShell\.ps1' -or
    $installSource -notmatch 'InstallLegacyIntegrations' -or
    $installSource -notmatch 'Native-only installation' -or
    $installSource -match 'Optional dock skin') {
  $failures.Add('The primary native-shell installer must be native-only by default and must not advertise the retired Windhawk dock path.')
}
if ($prepareSource -notmatch 'promotionRunId' -or
    $requestSource -notmatch 'STATE=REQUESTED' -or
    $requestSource -notmatch '\[regex\]::IsMatch' -or
    $requestSource -notmatch '\{32\}' -or
    $requestSource -notmatch '-PromotionRunId' -or
    $invokeSource -notmatch 'STATE=RUNNING' -or
    $invokeSource -notmatch 'STATE=SUCCEEDED' -or
    $invokeSource -notmatch 'STATE=FAILED' -or
    $switchSource -notmatch 'preparedRunId' -or
    $completeSource -notmatch 'STATE=SUCCEEDED') {
  $failures.Add('Promotion completion must correlate a fresh prepared/run/system state instead of trusting a historical EXIT=0 marker.')
}
if ($seelenRestoreSource -notmatch 'MacMakeover Shell - MenuHost' -or
    $seelenRestoreSource -notmatch 'Unregister-ScheduledTask' -or
    $seelenRestoreSource -notmatch 'Native-shell startup tasks remain after rollback' -or
    $seelenRestoreSource -notmatch 'Native-shell processes remain after rollback' -or
    $seelenRestoreSource.IndexOf('Unregister-ScheduledTask') -gt $seelenRestoreSource.IndexOf('Stop-Process -Force')) {
  $failures.Add('Seelen rollback does not unregister the persistent native-shell tasks.')
}
if ($dockSource -notmatch 'process\.SessionId == currentSessionId' -or
    $dockSource -notmatch 'CabinetWClass.*ExploreWClass' -or
    $dockSource -notmatch 'PostMessage\(window, NativeMethods\.WmClose') {
  $failures.Add('Dock window closure is not restricted to safe current-session taskbar windows.')
}
if ($dockSource -notmatch 'IsExplorerFolderClass' -or
    $dockSource -notmatch 'IsExplorerFolderWindow' -or
    $dockSource -notmatch 'FileExplorerExecutablePath' -or
    $dockSource -notmatch 'CreateLaunchStartInfo' -or
    $dockSource -notmatch 'AppWindowActivation\.ActivateAsync' -or
    $activationSource -notmatch 'ExplorerFoldersOnly.*CabinetWClass.*ExploreWClass' -or
    $activationSource -notmatch 'identity\.SessionId != CurrentSession' -or
    $dockSource -notmatch 'TestFileExplorerActivationPolicy' -or
    $dockSource -notmatch 'SpecialFolder\.Windows\), "explorer\.exe"' -or
    $dockSource -match 'shell:AppsFolder\\Microsoft\.Windows\.Explorer') {
  $failures.Add('File Explorer dock clicks must activate CabinetWClass/ExploreWClass windows or launch %WINDIR%\explorer.exe, never the shell desktop MainWindowHandle or shell:AppsFolder AppId.')
}
if ($buildSource -notmatch 'AwakeAndAvailable\\AwakeAndAvailable\.csproj' -or
    $buildSource -notmatch 'MacMakeover\.Supervisor\\MacMakeover\.Supervisor\.csproj' -or
    $taskSource -notmatch "TaskName = 'MacMakeover Shell - Awake'" -or
    $taskSource -notmatch "TaskName = 'MacMakeover Shell - Supervisor'" -or
    $taskSource -notmatch "FileName = 'AwakeAndAvailable\.exe'" -or
    $profileSource -notmatch 'Expected one Awake & Available process' -or
    $profileSource -notmatch 'Expected one native-shell supervisor process') {
  $failures.Add('Native-shell components and watchdog are not fully integrated into build, startup, promotion, and live verification.')
}
if ($trayAppsSource -notmatch 'NotifyIconSettings' -or
    $trayAppsSource -notmatch 'IconSnapshot' -or
    $menuBarSource -notmatch 'DrawTrayItem' -or
    $menuBarProgramSource -notmatch '--snapshot-tray') {
  $failures.Add('MenuBar no longer discovers and renders live notification-area applications.')
}
if ($menuBarSource -notmatch 'ComputeTrayLayout' -or
    $menuBarSource -notmatch 'snapshot\.TrayApps\.Take\(layout\.VisibleCount\)' -or
    $menuBarSource -notmatch 'snapshot\.TrayApps\.Skip\(layout\.VisibleCount\)' -or
    $menuBarSource -notmatch 'DrawTrayOverflow' -or
    $menuBarSource -notmatch 'ShowTrayOverflowMenu' -or
    $menuBarSource -notmatch '_trayOverflowApps') {
  $failures.Add('MenuBar must render the reachable tray apps inline and expose bounded overflow for compact/high-DPI bars.')
}
$awakeDirectMenuShow = $awakeContextSource -match 'menu\.Show\(Cursor\.Position\)'
$awakeAnchorMenuShow = $awakeContextSource -match 'menu\.Show\(\s*_menuAnchor\s*,\s*Point\.Empty\s*\)' -and
    $awakeContextSource -match '_menuAnchor\.Show\(\)' -and
    $awakeContextSource -match '_menuAnchor\.Activate\(\)'
if ($awakeProgramSource -notmatch 'EventWaitHandle' -or
    $awakeProgramSource -notmatch 'showEvent\.Set\(\)' -or
    $awakeContextSource -notmatch 'ToggleMenuAtCursor\(\)' -or
    (-not ($awakeDirectMenuShow -or $awakeAnchorMenuShow)) -or
    $awakeContextSource -notmatch '_lastMenuClosedUtc' -or
    $awakeContextSource -notmatch 'TimeSpan\.FromMilliseconds\(600\)') {
  $failures.Add('Awake & Available no longer activates its existing tray menu through the guarded cursor toggle.')
}
if ($menuBarSource -match 'EnsureNativeDockZOrder|MonitorNativeDockAsync' -or
    $nativeSource -match 'IsBorderlessFullscreen|FindTaskbarFor') {
  $failures.Add('A taskbar z-order monitor is present; Explorer must own dock z-order.')
}
if ($menuBarSource -notmatch '_screen\.Primary \? 1F : 1\.5F' -or
    $menuBarSource -notmatch 'opticalScale = ComputeTypographyOpticalScale\(VisualScale, DpiScale\)' -or
    $menuBarProgramSource -notmatch '--preview-all') {
  $failures.Add('MenuBar no longer keeps external-monitor geometry and typography at physical parity with the laptop.')
}
if ($nativeSource -notmatch 'PowerGetUserConfiguredACPowerMode' -or
    $nativeSource -notmatch 'PowerGetUserConfiguredDCPowerMode' -or
    $systemStateSource -notmatch 'BatteryChargeStatus\.Charging' -or
    $menuBarSource -notmatch 'High performance' -or
    $menuBarProgramSource -notmatch '--preview-power=') {
  $failures.Add('MenuBar no longer distinguishes power source, charging state, and Windows power mode.')
}
if ($menuBarSource -match '\\u26A1' -or
    $menuBarSource -notmatch 'ShowsExternalPowerIndicator\(snapshot\)' -or
    $menuBarSource -notmatch 'ShowsExternalPowerIndicator\(SystemSnapshot snapshot\) => snapshot\.OnAcPower' -or
    $menuBarSource -notmatch 'DrawExternalPowerBolt') {
  $failures.Add('MenuBar no longer shows a separate vector power indicator whenever AC is connected.')
}
if ($menuBarSource -notmatch 'LogicalCornerHitSize = 8' -or
    $menuBarSource -notmatch 'IsShowDesktopCorner\(e\.Location') {
  $failures.Add('MenuBar no longer preserves the Seelen-sized Show Desktop corner hit target.')
}
if ($menuBarSource -notmatch 'ReassertAppBarAfterStartupAsync' -or
    $menuBarSource -notmatch 'foreach \(var delay in new\[\] \{ 1000, 4000 \}\)' -or
    $menuBarSource -notmatch 'IsAppBarRegistrationAccepted' -or
    $menuBarSource -notmatch 'SHAppBarMessage\(NativeMethods\.AbmNew, ref data\)' -or
    $menuBarSource -notmatch 'if \(!IsAppBarRegistrationAccepted\(result\)\)' -or
    $menuBarSource -notmatch 'AppBar registration failed' -or
    $menuBarSource -notmatch 'if \(_appBarRegistered\) RemoveAppBar\(\)' -or
    $menuBarSource -notmatch 'DecideStartupReassertFollowUp' -or
    $menuBarSource -notmatch 'ApplyVisibleTopBarBounds' -or
    $menuBarSource -notmatch 'ComputeTopBarBounds' -or
    $menuBarSource -notmatch 'var wasRegistered = _appBarRegistered' -or
    $menuBarSource -notmatch 'Startup reassert could not register appbar' -or
    $menuBarSource -notmatch 'Applied visible top-bar bounds without reservation' -or
    $menuBarSource -match 'AppBarRecoveryPolicy' -or
    $menuBarSource -match '_recoveryTimer') {
  $failures.Add('MenuBar AppBar registration no longer checks ABM_NEW, re-registers cleanly on TaskbarCreated, or bounds startup reassert without a resident recovery loop.')
}
if ($menuBarProgramSource -notmatch 'AppBarRegistrationSelfTest' -or
    $menuBarProgramSource -notmatch 'IsAppBarRegistrationAccepted\(UIntPtr\.Zero\)' -or
    $menuBarProgramSource -notmatch 'DecideStartupReassertFollowUp\(wasRegistered: false, isRegistered: true\)' -or
    $menuBarProgramSource -notmatch 'StartupReassertFollowUp\.None' -or
    $menuBarProgramSource -notmatch 'StartupReassertFollowUp\.ApplyVisibleBoundsOnly' -or
    $menuBarProgramSource -notmatch 'ComputeTopBarBounds') {
  $failures.Add('MenuBar no longer self-tests ABM_NEW acceptance, single-position reassert follow-up, or visible top-bar bounds fallback.')
}
if ($menuBarProgramSource -notmatch 'DisplayRebuildPolicy' -or
    $menuBarProgramSource -notmatch 'DebounceMilliseconds' -or
    $menuBarProgramSource -notmatch 'DisposeBarsForRebuild' -or
    $menuBarProgramSource -notmatch 'bar\.Close\(\)' -or
    $menuBarProgramSource -notmatch 'bar\.Dispose\(\)' -or
    $menuBarProgramSource -notmatch 'RebuildAfterDisplayChange' -or
    $menuBarSource -notmatch 'ReleaseAppBarForDisplayRebuild') {
  $failures.Add('MenuBar display changes are not debounced and synchronously torn down before replacement AppBars are created.')
}
if ($trayAppsSource -notmatch 'IconSnapshotIdentity' -or
    $trayAppsSource -notmatch 'SHA256\.HashData' -or
    $trayAppsSource -notmatch 'TryLoadIconSnapshot' -or
    $trayAppsSource -notmatch 'BuildSourceIdentity' -or
    $trayAppsSource -notmatch 'new Bitmap\(source\)') {
  $failures.Add('MenuBar tray cache does not use NotifyIconSettings IconSnapshot content identity with detached image fallback.')
}
if ($systemStateSource -notmatch 'BuildRenderedNotificationToken' -or
    $systemStateSource -notmatch 'FormatNetworkRate' -or
    $systemStateSource -notmatch '_lastNotificationToken' -or
    $systemStateSource -notmatch 'if \(raiseChanged && !_disposed\) Changed\?\.Invoke' -or
    $systemStateSource -notmatch 'yyyy-MM-dd HH:mm' -or
    $systemStateSource -notmatch '_cachedForegroundPid' -or
    $systemStateSource -notmatch 'ApplicationFrameHost' -or
    $systemStateSource -notmatch 'ClearActiveAppCache' -or
    $menuBarProgramSource -notmatch 'RenderedNotificationTokenSelfTest' -or
    $menuBarProgramSource -notmatch 'NotificationTokenChanged') {
  $failures.Add('MenuBar idle-CPU suppression no longer gates Changed on a rendered notification token with minute clock, network buckets, and PID-cached active-app metadata.')
}
if ($systemStateSource -notmatch '"notepad" => "Notepad"' -or
    $systemStateSource -notmatch '"mspaint" => "Paint"' -or
    $systemStateSource -notmatch '_ => executableDescription' -or
    $systemStateSource -notmatch 'ReadExecutableDescription\(process\)') {
  $failures.Add('MenuBar active-app identity has regressed to document-window titles instead of executable application names.')
}
if ($prepareSource -match '\$savedState(?:\.run)?\.ContainsKey\(') {
  $failures.Add('Profile preparation uses Hashtable-only ContainsKey on ConvertFrom-Json ordered dictionaries.')
}
if ($completeSource -notmatch 'foreach \(\$attempt in 1\.\.4\)' -or
    $completeSource -notmatch '\$profileScript 2>&1' -or
    $completeSource -notmatch '\$profilePassed') {
  $failures.Add('Native-shell completion can report acceptance after a failed live-profile check.')
}
$dockSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\MacMakeover.Dock\Program.cs') -Raw
$dockNativeSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\MacMakeover.Dock\NativeMethods.cs') -Raw
if ($dockSource -notmatch 'public bool CanClose' -or
    $dockSource -notmatch '_pinnedApp is not null \? _pinnedApp\.Close\(\)' -or
    $dockSource -notmatch 'menu\.Closed[\s\S]*?menu\.Dispose' -or
    $dockSource -notmatch 'Close All Windows' -or
    $dockSource -notmatch 'PostMessage\(window, NativeMethods\.WmClose' -or
    $dockNativeSource -notmatch 'PostMessage') {
  $failures.Add('Dock Quit is not safe and complete for both pinned and dynamic applications.')
}
if ($menuBarSource -notmatch 'screenCenteredX' -or
    $menuBarSource -notmatch 'availableSpaceCenteredX' -or
    $menuBarSource -notmatch '\(screenCenteredX \* 2 \+ availableSpaceCenteredX\) / 3' -or
    $menuBarSource -notmatch 'TelemetryKind\.Cpu' -or
    $menuBarSource -notmatch 'TelemetryKind\.Memory' -or
    $menuBarSource -notmatch 'TelemetryKind\.Network') {
  $failures.Add('MenuBar telemetry no longer uses the requested left-biased adaptive position and symbolic readouts.')
}
if ($dockSource -notmatch 'Pin to Dock' -or
    $dockSource -notmatch 'Remove from Dock' -or
    $dockSource -notmatch 'dock-pins\.json' -or
    $dockSource -notmatch 'DockPinStore\.Changed' -or
    $dockSource -notmatch 'File\.Move\(temporaryPath, StatePath, true\)') {
  $failures.Add('Dock pin and unpin persistence is incomplete or cannot refresh live across displays.')
}
if ($performanceSource -notmatch "'MacMakeover\.Supervisor'" -or
    $performanceSource -notmatch 'function Get-CpuDelta' -or
    $performanceSource -notmatch 'Previous\.ContainsKey' -or
    $performanceSource -notmatch 'MissingCustomProcesses' -or
    $performanceSource -notmatch 'CustomProcessCount' -or
    $performanceSource -notmatch 'ShellOnlyCpuPercent') {
  $failures.Add('The performance sampler no longer handles missing/restarted processes safely or measure the Supervisor.')
}
if ($dockSource -notmatch '--regression-test' -or
    $dockSource -notmatch '--probe-window' -or
    $dockSource -notmatch 'BuildContextMenu' -or
    $menuBarProgramSource -notmatch 'TelemetryLayoutSelfTest' -or
    $menuBarSource -notmatch 'CalculateTelemetryX' -or
    $menuHostSource -notmatch '--alt-tab-regression-test' -or
    $menuHostSource -notmatch 'ShouldDismissSystemSwitcher' -or
    $supervisorSource -notmatch '--self-test' -or
    $regressionSource -notmatch 'IncludeInteractiveAltTab' -or
    $regressionSource -notmatch 'IncludeLiveRecovery' -or
    $regressionSource -notmatch 'Wait-ForReplacement' -or
    $regressionSource -notmatch "MacMakeover Shell - MenuBar" -or
    $regressionSource -notmatch "MacMakeover Shell - Dock" -or
    $regressionSource -notmatch '--verify-schedule' -or
    $regressionSource -notmatch 'Passed \(\\d\+\) schedule tests' -or
    $regressionSource -notmatch 'Test-NativeShellProfile\.ps1' -or
    $regressionSource -notmatch 'Supervisor recovers crashed MacMakeover\.MenuBar' -or
    $regressionSource -notmatch 'Supervisor recovers crashed MacMakeover\.Dock') {
  $failures.Add('Repeatable Dock, mixed-DPI, Alt+Tab, and watchdog regression coverage is incomplete.')
}
if ($profileSource -match '\.Verbs\(' -or $pinTestSource -match '\.Verbs\(' -or
    $profileSource -notmatch 'User Pinned\\TaskBar' -or $pinTestSource -notmatch 'User Pinned\\TaskBar') {
  $failures.Add('Pin verification can block on Shell verb enumeration instead of using Taskband and pinned shortcuts.')
}
if ($profileSource -notmatch "Write-Host \('PASS: native shell is coherent[\s\S]*?exit 0") {
  $failures.Add('A passing live-profile check does not explicitly return exit code zero.')
}
foreach ($projectFile in @(
    'tools\MacMakeover.Dock\MacMakeover.Dock.csproj',
    'tools\MacMakeover.MenuBar\MacMakeover.MenuBar.csproj',
    'tools\MacMakeover.MenuHost\MacMakeover.MenuHost.csproj',
    'tools\MacMakeover.Supervisor\MacMakeover.Supervisor.csproj'
  )) {
  $projContent = Get-Content -LiteralPath (Join-Path $repoRoot $projectFile) -Raw
  if ($projContent -notmatch '<Product>Vesper Shell</Product>' -or
      $projContent -notmatch '<AssemblyTitle>' -or
      $projContent -notmatch '<Description>') {
    $failures.Add("$projectFile is missing Vesper Shell assembly metadata.")
  }
}
if ($dockSource -notmatch '_refreshInFlight' -or
    $dockSource -notmatch '_refreshQueued' -or
    $dockSource -notmatch '_refreshGeneration') {
  $failures.Add('Dock no longer implements async single-flight refresh state.')
}
if ($buildSource -notmatch 'deployment-manifest\.json' -or
    $prepareSource -notmatch 'deployment-manifest\.json' -or
    $profileSource -notmatch 'deployment-manifest\.json' -or
    $buildSource -notmatch 'Get-FileHash' -or
    $buildSource -notmatch 'SHA256' -or
    $profileSource -notmatch 'Get-FileHash' -or
    $profileSource -notmatch 'manifestHashes\.Contains') {
  $failures.Add('Deployment SHA256 manifest generation or profile verification is missing.')
}
foreach ($manifestExecutable in @(
    'MacMakeover.MenuBar.exe',
    'MacMakeover.MenuHost.exe',
    'MacMakeover.Dock.exe',
    'AwakeAndAvailable.exe',
    'MacMakeover.Supervisor.exe'
  )) {
  if ($buildSource -notmatch [regex]::Escape($manifestExecutable) -or
      $profileSource -notmatch [regex]::Escape($manifestExecutable)) {
    $failures.Add("Deployment integrity checks no longer cover $manifestExecutable.")
  }
}
if ($profileSource -notmatch 'Round\(48 \* \$visualScale\)' -or
    $profileSource -notmatch 'Round\(8 \* \$visualScale\)' -or
    $profileSource -notmatch '\$screen\.Primary\) \{ 1\.0 \} else \{ 1\.5 \}') {
  $failures.Add('Profile verifier does not assert exact expected bottom reservation based on Dock scaling policy.')
}
if ($promoteSource -notmatch 'Restore-InteractiveNativeShell' -or
    (($promoteSource -notmatch 'Get-Process explorer.*Stop-Process') -and
     ($promoteSource -notmatch 'Get-NativeShellCurrentSessionProcess.*explorer')) -or
    $promoteSource -notmatch 'Explorer was restored, but the custom shell could not be restarted' -or
    $promoteSource -notmatch 'Native-shell promotion failed; restoring the interactive shell') {
  $failures.Add('Promotion no longer restores Explorer and the native shell after cancellation or failure.')
}
if ($switchSource -notmatch 'policyWallpaperManagedHash' -or
    $switchSource -notmatch 'WallpaperStyle.*value=.*4' -or
    $switchSource -notmatch 'policyManagerProviderPath' -or
    $switchSource -notmatch 'MacMakeover Wallpaper Guard' -or
    $switchSource -notmatch 'hot-corners-startup\.lnk' -or
    $prepareSource -notmatch 'mac-wallpaper-policy\.png' -or
    $prepareSource -notmatch 'virtualDesktopsPath') {
  $failures.Add('Wallpaper deployment no longer reconciles the MDM target/provider or updates virtual desktops.')
}
$guardArgumentTemplate = '--headless "{0}" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{1}"'
if ($switchSource -notmatch [regex]::Escape($guardArgumentTemplate) -or
    $switchSource -notmatch [regex]::Escape('-Execute $guardConhost') -or
    $switchSource -notmatch [regex]::Escape('System32\conhost.exe') -or
    $switchSource -notmatch [regex]::Escape('System32\WindowsPowerShell\v1.0\powershell.exe')) {
  $failures.Add('Wallpaper guard must run quoted noninteractive Windows PowerShell -File through conhost.exe --headless.')
}
$wallpaperRepairSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Repair-NativeWallpaperPolicy.ps1') -Raw
if ($wallpaperRepairSource -notmatch 'public static class NativeWallpaperRefresh' -or
    $wallpaperRepairSource -notmatch 'public static extern bool SystemParametersInfo' -or
    $wallpaperRepairSource -notmatch 'WallpaperStyle" value="4"') {
  $failures.Add('Wallpaper repair no longer exposes its Win32 refresh type or preserves ADMX Fill mode.')
}
if ($switchSource -notmatch 'windhawkUiTaskWasEnabled') {
  $failures.Add('Privileged promotion no longer preserves the Windhawk UI task rollback state.')
}
$displaySubscription = $menuBarProgramSource.IndexOf('SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;', [StringComparison]::Ordinal)
$initialBarBuild = $menuBarProgramSource.IndexOf('RebuildBars();', [StringComparison]::Ordinal)
if ($displaySubscription -lt 0 -or $initialBarBuild -lt 0 -or $displaySubscription -gt $initialBarBuild) {
  $failures.Add('MenuBar must subscribe to display changes before its initial screen enumeration.')
}
if ($menuHostSource -notmatch 'PowerLineStatus\.Online && pct < 100') {
  $failures.Add('MenuHost charging state can disagree with the menu-bar battery state at 100 percent.')
}
if ($regressionSource -notmatch [regex]::Escape("-Destination `$testDeploymentRoot") -or
    $regressionSource -match 'Resolve-ReleaseExecutable|bin\\Release|net10\.0-windows' -or
    $regressionSource -notmatch [regex]::Escape("Join-Path `$testDeploymentRoot 'MacMakeover.Dock.exe'") -or
    $regressionSource -notmatch [regex]::Escape("Join-Path `$testDeploymentRoot 'MacMakeover.MenuHost.exe'") -or
    $regressionSource -notmatch [regex]::Escape("Join-Path `$testDeploymentRoot 'MacMakeover.MenuBar.exe'") -or
    $regressionSource -notmatch [regex]::Escape("Join-Path `$testDeploymentRoot 'MacMakeover.Supervisor.exe'") -or
    $regressionSource -notmatch [regex]::Escape("Join-Path `$testDeploymentRoot 'AwakeAndAvailable.exe'")) {
  $failures.Add('Native-shell regression checks must use the exact executables from their selected staging/deployment root without falling back to repository Release binaries.')
}
if ($menuHostSource -notmatch 'PipeNameForSession' -or
    $menuHostSource -notmatch 'CurrentSessionPipeName' -or
    $menuHostSource -notmatch 'SessionPipeNameSelfTest' -or
    $menuBarSource -notmatch 'PipeNameForSession' -or
    $menuBarSource -notmatch 'CurrentSessionPipeName' -or
    $menuBarSource -notmatch 'SessionPipeNameSelfTest') {
  $failures.Add('MenuHost and MenuBar pipe clients must address the host in their own Windows session.')
}
$legacyMenuHostPipe = [regex]::Escape('\\.\pipe\MacMakeover.MenuHost')
foreach ($handlerName in @(
    'Install-AppleMenuHandler.ps1',
    'Install-MacControlCenterHandler.ps1',
    'Install-MacNetworkHandler.ps1',
    'Install-MacBluetoothHandler.ps1'
  )) {
  $handlerSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot $handlerName) -Raw
  if ($handlerSource -match $legacyMenuHostPipe -or
      $handlerSource -notmatch '--show (apple|control|network|bluetooth)') {
    $failures.Add("$handlerName must preserve its command while routing through the session-aware MenuHost entry point.")
  }
}
if ($prepareSource -notmatch [regex]::Escape("Get-RegistryValueSnapshot([string]`$Path, [string]`$Name, [scriptblock]`$GetItem = `$null)") -or
    $prepareSource -notmatch [regex]::Escape("`$value = `$key.GetValue(`$Name)") -or
    $prepareSource -notmatch [regex]::Escape("Get-TaskbarAutoHideFromSnapshot `$stuckRectsSnapshot") -or
    $prepareSource -notmatch [regex]::Escape("Get-RegistrySnapshotValue `$wallpaperSnapshot") -or
    $prepareSource -notmatch 'function Test-ProfileSnapshotFixtures' -or
    $prepareSource -notmatch '\$enabledSnapshot\.value -is \[byte\[\]\]' -or
    $prepareSource -notmatch '\$disabledSnapshot\.value -is \[byte\[\]\]' -or
    $prepareSource -match '\)\.(Settings|Wallpaper)') {
  $failures.Add('Initial user-profile state capture must tolerate missing and malformed registry values under strict mode.')
}
if ($menuHostSource -notmatch 'RunVolumeSelfTest' -or
    $menuHostSource -notmatch 'VolumeRestoreFailureSelfTest') {
  $failures.Add('MenuHost Core Audio self-test must restore the original volume after failed probes.')
}

$dockSource = Get-Content -LiteralPath (Join-Path $repoRoot 'tools\MacMakeover.Dock\Program.cs') -Raw
$workAreaSource = [regex]::Match(
  $dockSource,
  'internal sealed class WorkAreaGapForm[\s\S]*?(?=internal sealed class DockForm)'
).Value
if ($dockSource -notmatch 'WsExNoActivate' -or $dockSource -notmatch 'WsExToolWindow') {
  $failures.Add('Dock must remain a non-activating tool window and stay out of Alt+Tab.')
}
if ($dockSource -notmatch '"OpenWith"') {
  $failures.Add('Dock must exclude the Windows Open With dialog from transient application items.')
}
if ($dockContextSource -notmatch 'MaintainShellSurfaces' -or
    $dockContextSource -notmatch 'form\.EnsureVisible\(\)' -or
    $dockContextSource -notmatch 'Mode: DockMode\.Dock, Transitioning: false' -or
    $dockSource -notmatch 'NativeMethods\.HwndTopMost') {
  $failures.Add('Dock guard no longer repairs a hidden or fullscreen-occluded dock surface.')
}
if ($dockSource -notmatch 'SlotWidth = 44' -or $dockSource -notmatch 'IconSize = 28') {
  $failures.Add('Dock no longer uses the approved icon and slot geometry.')
}
if ($dockSource -notmatch 'screen\.Primary \? 1F : 1\.5F' -or
    $dockSource -notmatch 'app\.LoadIcon\(iconSize \* 3\)' -or
    $dockSource -notmatch 'if \(AppId is not null\)' -or
    $dockSource -notmatch 'CopyShellBitmap' -or
    $dockSource -notmatch 'Format32bppPArgb' -or
    $dockSource -notmatch '--preview-all') {
  $failures.Add('Dock no longer keeps both displays at physical parity with high-resolution packaged icons.')
}
if ($dockSource -match 'FillPath\(hover' -or $dockSource -match 'new SolidBrush\(Color\.FromArgb\(32, 255, 255, 255\)\)') {
  $failures.Add('Dock hover styling reintroduced an opaque-looking rectangular tile.')
}
if ($dockSource -match 'FlowLayoutPanel' -or $dockSource -match 'class DockButton : Control') {
  $failures.Add('Dock icons are child controls again; WinForms transparency creates black slot backgrounds.')
}
if ($dockSource -match 'AutoScaleMode = AutoScaleMode\.Dpi') {
  $failures.Add('Dock manually scaled forms must not be scaled a second time by WinForms DPI autoscaling.')
}
if ($dockSource -notmatch 'displayEdge = Screen\.AllScreens' -or
    $dockSource -notmatch 'Math\.Min\(1d, displayEdge') {
  $failures.Add('Dock wallpaper loading must retain a display-sized copy instead of decoding the full source image.')
}
if ($dockSource -notmatch 'NativeMethods\.HwndBottom' -or
    $dockSource -notmatch 'TopMost = false') {
  $failures.Add('The work-area reservation window can cover the enlarged external dock instead of staying behind it.')
}
if ($dockSource -notmatch '--export-icons' -or $dockSource -notmatch '--preview-hover') {
  $failures.Add('Dock no longer exposes the icon-export and hover-preview paths used by visual release QA.')
}
if ($dockSource -notmatch 'LogicalGap = 8' -or
    $dockSource -notmatch 'ExpectedReservation' -or
    $dockSource -notmatch 'SHAppBarMessage\(NativeMethods\.AbmNew' -or
    $dockSource -notmatch 'SHAppBarMessage\(NativeMethods\.AbmRemove' -or
    $dockSource -notmatch 'NativeMethods\.AbnPosChanged' -or
    $dockSource -notmatch 'RegisterWindowMessage\("TaskbarCreated"\)' -or
    $dockSource -notmatch 'LogicalGap \* visualScale' -or
    $dockContextSource -notmatch 'gap\.EnsureReserved\(\)') {
  $failures.Add('Dock no longer owns the approved reversible 8 px work-area gap reservation.')
}
if ($dockContextSource -notmatch '_dispatcher\.BeginInvoke' -or
    $dockContextSource -notmatch 'ShellDispatcher : Form' -or
    $dockContextSource -notmatch 'DockDisplayRebuildPolicy\.DebounceMilliseconds' -or
    $dockContextSource -notmatch 'RebuildAfterDisplayChangeAsync' -or
    $dockContextSource -notmatch 'ReleaseAppBarForDisplayRebuild' -or
    $dockContextSource -notmatch 'Cleanup\(gap\.Dispose\)' -or
    $dockContextSource -notmatch 'Cleanup\(form\.Dispose\)' -or
    $dockModeSource -notmatch 'surfaces\.RemoveDock\(\)' -or
    $dockModeSource -notmatch 'surfaces\.ShowNativeTaskbars\(\)') {
  $failures.Add('Dock display changes are no longer marshalled, debounced, and synchronously torn down before replacement AppBars are created.')
}
if ($dockModeProtocolSource -notmatch 'PipeOptions\.CurrentUserOnly' -or
    $dockModeProtocolSource -notmatch 'process\.SessionId' -or
    $dockModeSource -notmatch 'TimeSpan\.FromSeconds\(5\)' -or
    $dockModeSource -notmatch 'surfaces\.ReservationsReady' -or
    $dockContextSource -notmatch 'NativeTaskbarIdentity\.IsCurrentExplorerTaskbar' -or
    $profileSource -notmatch 'NativeTaskbar' -or
    $profileSource -notmatch '--status') {
  $failures.Add('Dock mode control must validate current-user/session ownership and verify reservations before committing; the live profile must recognise native-tray mode.')
}
if ($dockIconSource -notmatch 'Enumerable\.Range\(0, 2\)' -or
    $dockIconSource -notmatch 'ApartmentState\.STA' -or
    $dockIconSource -notmatch '_queue\.Count >= _queueLimit' -or
    $dockSource -notmatch 'RequestArtwork' -or
    $dockSource -notmatch 'owner\.BeginInvoke') {
  $failures.Add('Dock artwork must use bounded background STA loading and marshal completed images onto the owning UI.')
}
if ($dockSource -match 'class DockBackdropForm' -or
    $workAreaSource -notmatch 'Opacity = 0' -or
    $workAreaSource -match 'WallpaperSlice\.Draw' -or
    $dockSource -notmatch 'WsExLayered' -or
    $dockSource -notmatch 'WsExTransparent' -or
    $dockSource -notmatch 'Region = new Region\(path\)' -or
    $dockSource -notmatch '_frame\.Width <= 0') {
  $failures.Add('Dock reservation must use a nonpainting 1 px anchor and leave the real desktop visible around the rounded frame.')
}
if ($dockSource -match 'RegisterHotKey|SetWindowsHookEx') {
  $failures.Add('Dock must not own global keyboard hooks.')
}
if ($supervisorSource -notmatch 'SupervisorRetryPolicy' -or
    $supervisorSource -notmatch 'StableRunningPeriodMs' -or
    $supervisorSource -notmatch 'RunCrashLoopSelfTest' -or
    $supervisorSource -notmatch 'NextBackoffMs' -or
    $supervisorSource -notmatch 'MaxBackoffMs' -or
    $supervisorSource -notmatch 'IsExplorerRunningInCurrentSession' -or
    $supervisorSource -notmatch 'ProcessLifetimeObserver' -or
    $supervisorSource -notmatch 'WaitForRunning' -or
    $supervisorSource -notmatch 'LauncherFailure' -or
    $supervisorSource -notmatch 'ChildStillAbsent' -or
    $supervisorSource -notmatch '0xC0000142' -or
    $supervisorSource -notmatch 'ExplorerProbeDelayMs') {
  $failures.Add('Supervisor does not classify launcher versus child failures with bounded retry/backoff and interactive Explorer readiness.')
}
if ($menuHostSource -notmatch 'PipeServerCapacity = 8' -or
    $menuHostSource -notmatch 'HandlePipeClientAsync' -or
    $menuHostSource -notmatch 'DrainCommands' -or
    $menuHostSource -notmatch 'return altPressed' -or
    $menuHostSource -notmatch 'SetSuspendState' -or
    $menuHostSource -notmatch 'hibernate: false' -or
    $menuHostSource -notmatch 'forceCritical: false' -or
    $menuHostSource -notmatch 'disableWakeEvent: false' -or
    $menuHostSource -match 'powrprof\.dll,SetSuspendState') {
  $failures.Add('MenuHost pipe serialization, Alt+Tab classification, or confirmation-gated native Sleep contract is incomplete.')
}

$altKeyCheckSource = [regex]::Match($menuHostSource, 'internal static bool IsAltKeyDown[\s\S]*?public static bool IsAltPressed\(\)[\s\S]*?\}').Value
if ([string]::IsNullOrWhiteSpace($altKeyCheckSource) -or $altKeyCheckSource -match '0x0001' -or $altKeyCheckSource -notmatch '0x8000') {
  $failures.Add('MenuHost IsAltPressed must not use sticky GetAsyncKeyState bit 0x0001.')
}
if ($menuBarSource -match 'WmAppCommand' -or $menuBarSource -notmatch 'VolumeSteps') {
  $failures.Add('MenuBar volume scroll must use queued Core Audio rather than foreground SendMessage.')
}
if ($dockSource -notmatch 'previousRegion\?\.Dispose\(\)' -or $profileSource -notmatch 'SetProcessDpiAwarenessContext') {
  $failures.Add('Dock Region disposal or DPI-aware profile measurement invariant is missing.')
}

$hostPath = Join-Path $DeploymentRoot 'MacMakeover.MenuHost.exe'
if ($SkipLiveAudioCheck) {
  Write-Host 'SKIP: live Core Audio volume test omitted by -SkipLiveAudioCheck.'
} elseif (Test-Path -LiteralPath $hostPath) {
  $hostSelfTest = $null
  foreach ($attempt in 1..3) {
    $hostSelfTest = Start-Process -FilePath $hostPath -ArgumentList '--self-test' `
      -Wait -PassThru -WindowStyle Hidden
    if ($hostSelfTest.ExitCode -eq 0) { break }
    Start-Sleep -Milliseconds 400
  }
  if ($hostSelfTest.ExitCode -ne 0) {
    $failures.Add("MenuHost Core Audio self-test failed after three attempts with exit code $($hostSelfTest.ExitCode).")
  }
}

$menuBarPath = Join-Path $DeploymentRoot 'MacMakeover.MenuBar.exe'
if (Test-Path -LiteralPath $menuBarPath) {
  $menuBarSelfTest = Start-Process -FilePath $menuBarPath -ArgumentList '--self-test' `
    -Wait -PassThru -WindowStyle Hidden
  if ($menuBarSelfTest.ExitCode -ne 0) {
    $failures.Add("MenuBar power-state self-test failed with exit code $($menuBarSelfTest.ExitCode).")
  }
}

$dockPath = Join-Path $DeploymentRoot 'MacMakeover.Dock.exe'
if (Test-Path -LiteralPath $dockPath) {
  foreach ($testArgument in '--regression-test', '--activation-test', '--mode-test', '--responsiveness-test', '--lifecycle-test') {
    $dockSelfTest = $null
    try {
      $dockSelfTest = Start-Process -FilePath $dockPath -ArgumentList $testArgument -PassThru -WindowStyle Hidden
      if (-not $dockSelfTest.WaitForExit(30000)) {
        $dockSelfTest.Kill($true)
        $failures.Add("Dock $testArgument timed out after 30 seconds.")
      } elseif ($dockSelfTest.ExitCode -ne 0) {
        $failures.Add("Dock $testArgument failed with exit code $($dockSelfTest.ExitCode).")
      }
    } finally {
      if ($dockSelfTest) { $dockSelfTest.Dispose() }
    }
  }
}

$nativePins = @(Get-ChildItem -LiteralPath "$env:APPDATA\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar" `
  -Filter '*.lnk' -ErrorAction SilentlyContinue)
if ($nativePins.Count -lt 10) {
  $warnings.Add("Only $($nativePins.Count) native taskbar shortcuts were found.")
}

if (-not ('NativeShellPreflightDpi' -as [type])) {
  Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class NativeShellPreflightDpi {
  [DllImport("user32.dll")]
  public static extern IntPtr SetProcessDpiAwarenessContext(IntPtr value);
}
'@
}
[void][NativeShellPreflightDpi]::SetProcessDpiAwarenessContext([IntPtr](-4))
Add-Type -AssemblyName System.Windows.Forms
$screens = [Windows.Forms.Screen]::AllScreens
foreach ($screen in $screens) {
  Write-Host ("Display {0}: {1}x{2} at {3},{4}; work area {5}x{6}" -f `
      $screen.DeviceName,
      $screen.Bounds.Width,
      $screen.Bounds.Height,
      $screen.Bounds.Left,
      $screen.Bounds.Top,
      $screen.WorkingArea.Width,
      $screen.WorkingArea.Height)
}

foreach ($warning in $warnings) { Write-Warning $warning }
if ($failures.Count) {
  foreach ($failure in $failures) { Write-Error $failure -ErrorAction Continue }
  exit 1
}

Write-Host ("PASS: native-shell static/staged preflight is ready. {0} display(s); {1} native pinned shortcuts." -f `
    $screens.Count,
    $nativePins.Count)
exit 0
