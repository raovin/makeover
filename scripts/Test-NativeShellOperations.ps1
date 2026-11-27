[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'NativeShellTasks.ps1')

$registryFixture = [pscustomobject]@{ Zero = 0; Text = 'fixture'; Binary = [byte[]](1, 2, 3) }
if ($null -ne (Get-NativeShellOptionalProperty $null 'Missing') -or
    $null -ne (Get-NativeShellOptionalProperty $registryFixture 'Missing') -or
    (Get-NativeShellOptionalProperty $registryFixture 'Zero') -ne 0 -or
    (Get-NativeShellOptionalProperty $registryFixture 'Text') -ne 'fixture' -or
    (Get-NativeShellOptionalProperty $registryFixture 'Binary') -isnot [byte[]]) {
  throw 'Optional registry property handling failed its absent, zero, string or binary fixture.'
}

# These fixtures never start or stop a shell process or change a scheduled task.
$fixtureRoot = Join-Path ([IO.Path]::GetTempPath()) ('MacMakeover-preflight-fixtures-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixtureRoot | Out-Null
try {
  # Run the real entry script in Windows PowerShell with only harmless phase scripts.
  # This checks the handoff without reaching the installed shell or elevation request.
  $legacyPowerShell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
  foreach ($launcherCase in @('default', 'skip-build', 'failure', 'missing-host')) {
    $launcherRoot = Join-Path $fixtureRoot ("launcher's test path " + $launcherCase)
    New-Item -ItemType Directory -Path $launcherRoot | Out-Null
    $launcherScript = Join-Path $launcherRoot 'Promote-NativeShell.ps1'
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Promote-NativeShell.ps1') -Destination $launcherScript
    Set-Content -LiteralPath (Join-Path $launcherRoot 'NativeShellTasks.ps1') -Value '# Isolated test helpers'
    Set-Content -LiteralPath (Join-Path $launcherRoot 'Prepare-NativeShellUserProfile.ps1') -Value @'
param([switch]$SkipBuild, [ref]$ShellTouched, [System.Collections.IDictionary]$PromotionState)
[pscustomobject]@{ Stage = 'prepare'; Major = $PSVersionTable.PSVersion.Major; SkipBuild = [bool]$SkipBuild } |
  ConvertTo-Json -Compress | Add-Content -LiteralPath (Join-Path $PSScriptRoot 'entry.jsonl')
if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'fail-prepare')) { throw 'Injected launcher phase failure' }
'@
    Set-Content -LiteralPath (Join-Path $launcherRoot 'Request-NativeShellPromotion.ps1') -Value @'
Add-Content -LiteralPath (Join-Path $PSScriptRoot 'entry.jsonl') -Value '{"Stage":"request"}'
'@
    Set-Content -LiteralPath (Join-Path $launcherRoot 'Complete-NativeShellPromotion.ps1') -Value @'
Add-Content -LiteralPath (Join-Path $PSScriptRoot 'entry.jsonl') -Value '{"Stage":"complete"}'
'@
    if ($launcherCase -eq 'failure') {
      Set-Content -LiteralPath (Join-Path $launcherRoot 'fail-prepare') -Value 'Injected failure'
    }
    if ($launcherCase -eq 'missing-host') {
      $launcherScript = Join-Path $launcherRoot 'Missing-PowerShell.ps1'
      Set-Content -LiteralPath $launcherScript -Value @'
$env:ProgramFiles = Join-Path $PSScriptRoot 'missing-host'
& (Join-Path $PSScriptRoot 'Promote-NativeShell.ps1')
'@
    }
    $launcherArguments = @('-NoLogo', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass',
      '-File', ('"{0}"' -f $launcherScript))
    if ($launcherCase -eq 'skip-build') { $launcherArguments += '-SkipBuild' }
    $launcherError = Join-Path $launcherRoot 'stderr.txt'
    $launcherProcess = Start-Process -FilePath $legacyPowerShell -ArgumentList $launcherArguments `
      -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $launcherRoot 'stdout.txt') `
      -RedirectStandardError $launcherError
    try {
      if (-not $launcherProcess.WaitForExit(15000)) {
        $launcherProcess.Kill($true)
        throw "PowerShell host handoff timed out: $launcherCase"
      }
      $launcherExit = $launcherProcess.ExitCode
    } finally { $launcherProcess.Dispose() }
    $launcherTrace = Join-Path $launcherRoot 'entry.jsonl'
    $launcherEntries = @(if (Test-Path -LiteralPath $launcherTrace) {
      Get-Content -LiteralPath $launcherTrace | ForEach-Object { $_ | ConvertFrom-Json }
    })
    if ($launcherCase -eq 'missing-host') {
      if ($launcherExit -eq 0 -or $launcherEntries.Count -ne 0 -or
          (Get-Content -LiteralPath $launcherError -Raw) -notmatch 'PowerShell 7 is required') {
        throw 'Missing PowerShell 7 did not stop before preparation with a useful error.'
      }
    } elseif ($launcherCase -eq 'failure') {
      if ($launcherExit -eq 0 -or $launcherEntries.Count -ne 1 -or
          (Get-Content -LiteralPath $launcherError -Raw) -notmatch 'promotion failed in PowerShell 7') {
        throw 'PowerShell 7 child failure was swallowed or later phases ran.'
      }
    } elseif ($launcherExit -ne 0 -or
        ($launcherEntries.Stage -join ',') -ne 'prepare,request,complete' -or
        $launcherEntries[0].Major -lt 7 -or
        $launcherEntries[0].SkipBuild -ne ($launcherCase -eq 'skip-build')) {
      throw "Windows PowerShell did not hand off the original path and switches once: $launcherCase"
    }
  }
  Write-Host 'PASS: Windows PowerShell hands promotion to PowerShell 7, preserves switches, and reports host/child failures.'

  $assemblyManifest = @{ executables = @{}; assemblies = @{} }
  foreach ($assembly in @('MacMakeover.MenuBar.dll', 'MacMakeover.MenuHost.dll', 'MacMakeover.Dock.dll')) {
    $assemblyPath = Join-Path $fixtureRoot $assembly
    Set-Content -LiteralPath $assemblyPath -Value "Fixture $assembly"
    $assemblyManifest.assemblies[$assembly] = (Get-FileHash -LiteralPath $assemblyPath -Algorithm SHA256).Hash
  }
  $validAssemblies = Test-NativeShellManagedAssemblyHashes -DeploymentRoot $fixtureRoot -Manifest $assemblyManifest
  if ($validAssemblies.Failures.Count -ne 0 -or $validAssemblies.Warnings.Count -ne 0) {
    throw 'Managed-assembly verification rejected matching fixture hashes.'
  }
  $legacyAssemblies = Test-NativeShellManagedAssemblyHashes -DeploymentRoot $fixtureRoot -Manifest @{ executables = @{} }
  if ($legacyAssemblies.Failures.Count -ne 0 -or $legacyAssemblies.Warnings.Count -ne 1) {
    throw 'A legacy executable-only manifest must produce one explicit integrity warning.'
  }
  $invalidAssemblies = Test-NativeShellManagedAssemblyHashes -DeploymentRoot $fixtureRoot -Manifest @{ assemblies = 'invalid' }
  if ($invalidAssemblies.Failures.Count -ne 1) { throw 'Malformed assembly hash object was accepted.' }
  $changedAssembly = Join-Path $fixtureRoot 'MacMakeover.MenuBar.dll'
  Add-Content -LiteralPath $changedAssembly -Value 'Changed code'
  $changedAssemblies = Test-NativeShellManagedAssemblyHashes -DeploymentRoot $fixtureRoot -Manifest $assemblyManifest
  if ($changedAssemblies.Failures.Count -ne 1 -or $changedAssemblies.Failures[0] -notmatch 'hash mismatch') {
    throw 'Managed-assembly content drift was not detected.'
  }
  Remove-Item -LiteralPath $changedAssembly
  $missingAssembly = Test-NativeShellManagedAssemblyHashes -DeploymentRoot $fixtureRoot -Manifest $assemblyManifest
  if ($missingAssembly.Failures.Count -ne 1 -or $missingAssembly.Failures[0] -notmatch 'Missing managed assembly') {
    throw 'Missing managed assembly was not detected.'
  }
  $assemblyManifest.assemblies.Remove('MacMakeover.MenuBar.dll')
  $missingAssemblyHash = Test-NativeShellManagedAssemblyHashes -DeploymentRoot $fixtureRoot -Manifest $assemblyManifest
  if ($missingAssemblyHash.Failures.Count -ne 1 -or $missingAssemblyHash.Failures[0] -notmatch 'missing a valid SHA256 hash') {
    throw 'An incomplete managed-assembly hash set was accepted.'
  }

  $exeManifest = @{ executables = @{}; assemblies = @{} }
  foreach ($exe in @('MacMakeover.MenuBar.exe', 'MacMakeover.MenuHost.exe', 'MacMakeover.Dock.exe', 'AwakeAndAvailable.exe', 'MacMakeover.Supervisor.exe')) {
    $exePath = Join-Path $fixtureRoot $exe
    Set-Content -LiteralPath $exePath -Value "Fixture $exe"
    $exeManifest.executables[$exe] = (Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash
  }
  if ((Test-NativeShellExecutableHashes -DeploymentRoot $fixtureRoot -Manifest $exeManifest).Failures.Count -ne 0) {
    throw 'Executable manifest verification rejected matching fixture hashes.'
  }
  $tamperedExe = Join-Path $fixtureRoot 'MacMakeover.Dock.exe'
  Add-Content -LiteralPath $tamperedExe -Value 'tampered'
  if ((Test-NativeShellExecutableHashes -DeploymentRoot $fixtureRoot -Manifest $exeManifest).Failures.Count -ne 1) {
    throw 'Executable content drift was not detected.'
  }
  Remove-Item -LiteralPath $tamperedExe
  if ((Test-NativeShellExecutableHashes -DeploymentRoot $fixtureRoot -Manifest $exeManifest).Failures.Count -ne 1) {
    throw 'Missing deployed executable was not detected.'
  }
  if ((Test-NativeShellExecutableHashes -DeploymentRoot $fixtureRoot -Manifest @{ executables = 'invalid' }).Failures.Count -ne 1) {
    throw 'Malformed executables hash object was accepted.'
  }

  # Exercise the build's actual finally block with two independent publish runs.
  $tokens = $null
  $parseErrors = $null
  $buildAst = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $PSScriptRoot 'Build-NativeShell.ps1'), [ref]$tokens, [ref]$parseErrors)
  $publishTry = @($buildAst.EndBlock.Statements | Where-Object {
      $_ -is [Management.Automation.Language.TryStatementAst] -and $null -ne $_.Finally
    })
  if ($parseErrors.Count -ne 0 -or $publishTry.Count -ne 1) { throw 'Build cleanup block is missing or invalid.' }
  $cleanupSource = $publishTry[0].Finally.Extent.Text
  $cleanup = [scriptblock]::Create($cleanupSource.Substring(1, $cleanupSource.Length - 2))
  $publishParent = Join-Path $fixtureRoot 'publish'
  $publishRunId = [guid]::NewGuid().ToString('N')
  $publishRoot = Join-Path $publishParent $publishRunId
  $siblingRoot = Join-Path $publishParent ([guid]::NewGuid().ToString('N'))
  New-Item -ItemType Directory -Path $publishRoot, $siblingRoot | Out-Null
  $siblingSentinel = Join-Path $siblingRoot 'keep.txt'
  Set-Content -LiteralPath (Join-Path $publishRoot 'remove.txt') -Value 'Owned by this build'
  Set-Content -LiteralPath $siblingSentinel -Value 'Owned by another build'
  & $cleanup
  if ((Test-Path -LiteralPath $publishRoot) -or -not (Test-Path -LiteralPath $siblingSentinel)) {
    throw 'Build cleanup removed a sibling or retained its own directory.'
  }
  $publishRoot = $siblingRoot
  $cleanupRejected = $false
  try { & $cleanup } catch { $cleanupRejected = $true }
  if (-not $cleanupRejected -or -not (Test-Path -LiteralPath $siblingSentinel)) {
    throw 'Build cleanup did not reject another run directory.'
  }

  $passing = Join-Path $fixtureRoot 'pass.ps1'
  $failing = Join-Path $fixtureRoot 'fail.ps1'
  $throwing = Join-Path $fixtureRoot 'throw.ps1'
  Set-Content -LiteralPath $passing -Value 'param([string]$DeploymentRoot) if ($DeploymentRoot -ne ''fixture-stage'') { exit 9 }; exit 0'
  Set-Content -LiteralPath $failing -Value 'param([string]$DeploymentRoot) exit 7'
  Set-Content -LiteralPath $throwing -Value 'param([string]$DeploymentRoot) throw ''Injected preflight failure'''

  Invoke-NativeShellPreflight -DeploymentRoot 'fixture-stage' -PreflightScript $passing
  foreach ($script in @($failing, $throwing)) {
    $rejected = $false
    try { Invoke-NativeShellPreflight -DeploymentRoot 'fixture-stage' -PreflightScript $script }
    catch { $rejected = $true }
    if (-not $rejected) { throw "Preflight gate incorrectly accepted $script" }
  }
  # A prior nonzero native exit must not make a later passing check fail.
  $LASTEXITCODE = 7
  Invoke-NativeShellPreflight -DeploymentRoot 'fixture-stage' -PreflightScript $passing

  $fileSetRoot = Join-Path $fixtureRoot 'deployment'
  New-Item -ItemType Directory -Path $fileSetRoot | Out-Null
  Set-Content -LiteralPath (Join-Path $fileSetRoot 'component.exe') -Value 'Complete apphost'
  Set-Content -LiteralPath (Join-Path $fileSetRoot 'component.dll') -Value 'Complete assembly'
  $expectedFiles = Get-NativeShellDeploymentFiles -DeploymentRoot $fileSetRoot
  Assert-NativeShellDeploymentFiles -DeploymentRoot $fileSetRoot -ExpectedFiles $expectedFiles
  Set-Content -LiteralPath (Join-Path $fileSetRoot 'component.dll') -Value 'Partial copy'
  $rejected = $false
  try { Assert-NativeShellDeploymentFiles -DeploymentRoot $fileSetRoot -ExpectedFiles $expectedFiles } catch { $rejected = $true }
  if (-not $rejected) { throw 'A mixed apphost/assembly deployment was allowed to resume.' }
  $rejected = $false
  try { Assert-NativeShellDeploymentFiles -DeploymentRoot $fileSetRoot -ExpectedFiles @{} } catch { $rejected = $true }
  if (-not $rejected) { throw 'Recovery accepted an empty deployment baseline.' }

  & {
    $events = [Collections.Generic.List[string]]::new()
    $enabled = @{}
    $definitions = @(Get-NativeShellTaskDefinitions -DeploymentRoot $fileSetRoot)
    foreach ($definition in $definitions) { $enabled[$definition.TaskName] = $true }
    $enabled['MacMakeover Shell - Awake'] = $false
    function Get-ScheduledTask { param($TaskName, $ErrorAction)
      if ($enabled.ContainsKey($TaskName)) {
        [pscustomobject]@{ Settings = [pscustomobject]@{ Enabled = $enabled[$TaskName] }; State = $(if ($enabled[$TaskName]) { 'Ready' } else { 'Disabled' }) }
      }
    }
    function Disable-ScheduledTask { param($TaskName, $ErrorAction)
      $events.Add("disable:$TaskName"); $enabled[$TaskName] = $false
    }
    function Enable-ScheduledTask { param($TaskName, $ErrorAction)
      $events.Add("enable:$TaskName"); $enabled[$TaskName] = $true
    }
    function Stop-ScheduledTask { param($TaskName, $ErrorAction)
      if (@($enabled.Values | Where-Object { $_ }).Count -ne 0) { throw 'A task was stopped while recovery remained enabled.' }
      $events.Add("stop:$TaskName")
    }
    function Get-NativeShellCurrentSessionProcess { param($ProcessName) return @() }
    $before = Get-NativeShellTaskEnabledState -DeploymentRoot $fileSetRoot
    Stop-NativeShellTasks -DeploymentRoot $fileSetRoot
    if ($events[0] -ne 'disable:MacMakeover Shell - Supervisor' -or
        @($events | Where-Object { $_ -like 'stop:*' }).Count -ne 5) { throw 'Task suspension order failed.' }
    Restore-NativeShellTaskEnabledState -DeploymentRoot $fileSetRoot -States $before
    if ($enabled['MacMakeover Shell - Awake'] -or -not $enabled['MacMakeover Shell - Supervisor']) {
      throw 'Recovery failed to preserve the original enabled states.'
    }
    Restore-NativeShellTaskEnabledState -DeploymentRoot $fileSetRoot -States @{} -EnableAll
    if (@($enabled.Values | Where-Object { -not $_ }).Count -ne 0) { throw 'Successful release did not enable every required task.' }

    $events.Clear()
    function Disable-ScheduledTask { param($TaskName, $ErrorAction)
      if ($TaskName -eq 'MacMakeover Shell - Dock') { throw 'Injected task-disable failure' }
      $events.Add("disable:$TaskName"); $enabled[$TaskName] = $false
    }
    $rejected = $false
    try { Stop-NativeShellTasks -DeploymentRoot $fileSetRoot } catch { $rejected = $true }
    if (-not $rejected -or @($events | Where-Object { $_ -like 'stop:*' }).Count -ne 0) {
      throw 'A failed suspension proceeded to stop/copy.'
    }
  }

  # Execute the actual recovery function with fake process/task operations.
  # No scheduler or desktop command in this test reaches Windows.
  $tokens = $null; $parseErrors = $null
  $promoteAst = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $PSScriptRoot 'Promote-NativeShell.ps1'), [ref]$tokens, [ref]$parseErrors)
  $recoveryAst = $promoteAst.Find({ param($node)
      $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Restore-InteractiveNativeShell'
    }, $true)
  if ($parseErrors.Count -ne 0 -or $null -eq $recoveryAst) { throw 'Promotion recovery function missing or invalid.' }
  & {
    . ([scriptblock]::Create($recoveryAst.Extent.Text))
    $events = [Collections.Generic.List[string]]::new()
    function Stop-NativeShellTasks { param($DeploymentRoot) throw 'Injected partial stop failure' }
    function Get-NativeShellCurrentSessionProcess { param($ProcessName) return @() }
    function Stop-Process { param([switch]$Force, $ErrorAction) }
    function Start-Process { param($FilePath) $events.Add("start:$FilePath") }
    function Start-Sleep { param($Seconds, $Milliseconds) }
    function Start-NativeShellTasks { param($DeploymentRoot, [switch]$OnlyEnabled) $events.Add('start-shell') }
    function Assert-NativeShellDeploymentFiles { param($DeploymentRoot, $ExpectedFiles) $events.Add('verify-files') }
    function Restore-NativeShellTaskEnabledState { param($DeploymentRoot, $States) $events.Add('resume-tasks') }
    function Suspend-NativeShellTasks { param($DeploymentRoot) $events.Add('suspend-tasks') }
    Restore-InteractiveNativeShell -PromotionState @{ ExpectedFiles = @{}; TaskStates = @{} } -WarningAction SilentlyContinue
    if (-not $events.Contains('start:explorer.exe') -or $events.Contains('start-shell') -or $events.Contains('resume-tasks')) {
      throw 'Partial stop failure bypassed Explorer recovery or resumed the shell.'
    }
    $events.Clear()
    function Stop-NativeShellTasks { param($DeploymentRoot) $events.Add('stopped') }
    function Assert-NativeShellDeploymentFiles { param($DeploymentRoot, $ExpectedFiles) throw 'Injected incomplete copy' }
    Restore-InteractiveNativeShell -PromotionState @{ ExpectedFiles = @{}; TaskStates = @{} } -WarningAction SilentlyContinue
    if (-not $events.Contains('start:explorer.exe') -or -not $events.Contains('suspend-tasks') -or
        $events.Contains('start-shell') -or $events.Contains('resume-tasks')) {
      throw 'Incomplete copy recovery resumed a mixed deployment.'
    }
    $events.Clear()
    function Assert-NativeShellDeploymentFiles { param($DeploymentRoot, $ExpectedFiles) $events.Add('verify-files') }
    Restore-InteractiveNativeShell -PromotionState @{ ExpectedFiles = @{}; TaskStates = @{} }
    if ($events.IndexOf('verify-files') -gt $events.IndexOf('resume-tasks') -or -not $events.Contains('start-shell')) {
      throw 'Valid recovery did not verify files before resuming tasks.'
    }
  }

  $prepareSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Prepare-NativeShellUserProfile.ps1') -Raw
  $completeSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Complete-NativeShellPromotion.ps1') -Raw
  $taskSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'NativeShellTasks.ps1') -Raw
  if ($prepareSource -notmatch 'Register-NativeShellTasks -DeploymentRoot \$deploymentRoot -StartDisabled' -or
      $taskSource -notmatch 'if \(\$StartDisabled\) \{ \$settings.Enabled = \$false \}' -or
      $completeSource.IndexOf('Assert-NativeShellDeploymentFiles') -gt $completeSource.IndexOf('Restore-NativeShellTaskEnabledState')) {
    throw 'Promotion can register enabled recurring recovery or resume before file verification.'
  }
  Write-Host 'PASS: deployment integrity, task suspension/restoration, partial-copy and partial-stop recovery, isolated build cleanup, optional registry reads and fail-closed staged preflight tests passed.'
} finally {
  $resolvedFixtureRoot = [IO.Path]::GetFullPath($fixtureRoot)
  $resolvedTempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
  if ($resolvedFixtureRoot.StartsWith($resolvedTempRoot, [StringComparison]::OrdinalIgnoreCase) -and
      [IO.Path]::GetFileName($resolvedFixtureRoot) -like 'MacMakeover-preflight-fixtures-*') {
    Remove-Item -LiteralPath $resolvedFixtureRoot -Recurse -Force
  }
}
