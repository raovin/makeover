Set-StrictMode -Version Latest

function Get-NativeShellOptionalProperty {
  param(
    [AllowNull()][object]$InputObject,
    [Parameter(Mandatory)][string]$Name
  )

  if ($null -eq $InputObject) { return $null }
  $property = $InputObject.PSObject.Properties[$Name]
  if ($null -eq $property) { return $null }
  # Preserve registry byte arrays instead of enumerating them into object[].
  return ,$property.Value
}

function Test-NativeShellManagedAssemblyHashes {
  param(
    [Parameter(Mandatory)][string]$DeploymentRoot,
    [Parameter(Mandatory)][AllowEmptyCollection()][System.Collections.IDictionary]$Manifest
  )

  $assemblyFailures = [Collections.Generic.List[string]]::new()
  $assemblyWarnings = [Collections.Generic.List[string]]::new()
  if (-not $Manifest.Contains('assemblies')) {
    $assemblyWarnings.Add('Legacy deployment manifest has no managed-assembly hashes; MenuBar, MenuHost and Dock DLL integrity cannot be verified until a rebuilt release is deployed.')
  } elseif ($Manifest['assemblies'] -isnot [Collections.IDictionary]) {
    $assemblyFailures.Add('deployment-manifest.json has an invalid managed-assembly hashes object.')
  } else {
    $assemblyHashes = $Manifest['assemblies']
    foreach ($assembly in @('MacMakeover.MenuBar.dll', 'MacMakeover.MenuHost.dll', 'MacMakeover.Dock.dll')) {
      if (-not $assemblyHashes.Contains($assembly) -or
          [string]$assemblyHashes[$assembly] -notmatch '^[0-9a-fA-F]{64}$') {
        $assemblyFailures.Add("deployment-manifest.json is missing a valid SHA256 hash for $assembly.")
        continue
      }
      $assemblyPath = Join-Path $DeploymentRoot $assembly
      if (-not (Test-Path -LiteralPath $assemblyPath -PathType Leaf)) {
        $assemblyFailures.Add("Missing managed assembly: $assembly")
        continue
      }
      try {
        $actualHash = (Get-FileHash -LiteralPath $assemblyPath -Algorithm SHA256 -ErrorAction Stop).Hash
        if ($actualHash -ne [string]$assemblyHashes[$assembly]) {
          $assemblyFailures.Add("Managed assembly hash mismatch for ${assembly}: expected $($assemblyHashes[$assembly]), found $actualHash.")
        }
      } catch {
        $assemblyFailures.Add("Could not verify managed assembly ${assembly}: $($_.Exception.Message)")
      }
    }
  }
  [pscustomobject]@{ Failures = $assemblyFailures.ToArray(); Warnings = $assemblyWarnings.ToArray() }
}

function Test-NativeShellExecutableHashes {
  param(
    [Parameter(Mandatory)][string]$DeploymentRoot,
    [Parameter(Mandatory)][AllowEmptyCollection()][System.Collections.IDictionary]$Manifest
  )

  $failures = [Collections.Generic.List[string]]::new()
  if (-not $Manifest.Contains('executables') -or $Manifest['executables'] -isnot [Collections.IDictionary]) {
    $failures.Add('deployment-manifest.json is missing or has an invalid executables hash object.')
    return [pscustomobject]@{ Failures = $failures.ToArray() }
  }

  $executableHashes = $Manifest['executables']
  foreach ($executable in @(
      'MacMakeover.MenuBar.exe',
      'MacMakeover.MenuHost.exe',
      'MacMakeover.Dock.exe',
      'AwakeAndAvailable.exe',
      'MacMakeover.Supervisor.exe'
    )) {
    if (-not $executableHashes.Contains($executable) -or
        [string]$executableHashes[$executable] -notmatch '^[0-9a-fA-F]{64}$') {
      $failures.Add("deployment-manifest.json is missing a valid SHA256 hash for $executable.")
      continue
    }
    $executablePath = Join-Path $DeploymentRoot $executable
    if (-not (Test-Path -LiteralPath $executablePath -PathType Leaf)) {
      $failures.Add("Missing deployed executable: $executable")
      continue
    }
    try {
      $actualHash = (Get-FileHash -LiteralPath $executablePath -Algorithm SHA256 -ErrorAction Stop).Hash
      if ($actualHash -ne [string]$executableHashes[$executable]) {
        $failures.Add("Executable hash mismatch for ${executable}: expected $($executableHashes[$executable]), found $actualHash.")
      }
    } catch {
      $failures.Add("Could not verify executable ${executable}: $($_.Exception.Message)")
    }
  }
  [pscustomobject]@{ Failures = $failures.ToArray() }
}

function Invoke-NativeShellPreflight {
  param(
    [Parameter(Mandatory)]
    [string]$DeploymentRoot,
    [string]$PreflightScript = (Join-Path $PSScriptRoot 'Test-NativeShellPreflight.ps1')
  )

  # A script's exit statement updates the global automatic variable. A local
  # LASTEXITCODE would shadow it and incorrectly accept a failed script.
  $global:LASTEXITCODE = 0
  & $PreflightScript -DeploymentRoot $DeploymentRoot
  if ($global:LASTEXITCODE -ne 0) {
    throw "Native-shell staged preflight failed with exit code $global:LASTEXITCODE; the running shell has not been stopped."
  }
}

function Get-NativeShellCurrentSessionProcess {
  param(
    [Parameter(Mandatory)]
    [string[]]$ProcessName
  )

  $sessionId = [Diagnostics.Process]::GetCurrentProcess().SessionId
  @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue |
    Where-Object {
      try { $_.SessionId -eq $sessionId } catch { $false }
    })
}

function Get-NativeShellTaskDefinitions {
  param(
    [Parameter(Mandatory)]
    [string]$DeploymentRoot
  )

  @(
    [ordered]@{ TaskName = 'MacMakeover Shell - MenuHost'; ProcessName = 'MacMakeover.MenuHost'; FileName = 'MacMakeover.MenuHost.exe' }
    [ordered]@{ TaskName = 'MacMakeover Shell - MenuBar'; ProcessName = 'MacMakeover.MenuBar'; FileName = 'MacMakeover.MenuBar.exe' }
    [ordered]@{ TaskName = 'MacMakeover Shell - Dock'; ProcessName = 'MacMakeover.Dock'; FileName = 'MacMakeover.Dock.exe' }
    [ordered]@{ TaskName = 'MacMakeover Shell - Awake'; ProcessName = 'AwakeAndAvailable'; FileName = 'AwakeAndAvailable.exe' }
    [ordered]@{ TaskName = 'MacMakeover Shell - Supervisor'; ProcessName = 'MacMakeover.Supervisor'; FileName = 'MacMakeover.Supervisor.exe' }
  ) | ForEach-Object {
    [pscustomobject]@{
      TaskName = $_.TaskName
      ProcessName = $_.ProcessName
      Executable = Join-Path $DeploymentRoot $_.FileName
    }
  }
}

function Register-NativeShellTasks {
  param(
    [Parameter(Mandatory)]
    [string]$DeploymentRoot,
    [switch]$StartDisabled
  )

  $definitions = @(Get-NativeShellTaskDefinitions -DeploymentRoot $DeploymentRoot)
  foreach ($definition in $definitions) {
    if (-not (Test-Path -LiteralPath $definition.Executable)) {
      throw "Cannot register $($definition.TaskName); executable is missing: $($definition.Executable)"
    }
  }

  $identity = [Security.Principal.WindowsIdentity]::GetCurrent().Name
  $previousTasks = @{}
  foreach ($definition in $definitions) {
    $existing = Get-ScheduledTask -TaskName $definition.TaskName -ErrorAction SilentlyContinue
    $previousTasks[$definition.TaskName] = if ($existing) {
      Export-ScheduledTask -TaskName $definition.TaskName
    } else {
      $null
    }
  }

  $registered = [Collections.Generic.List[string]]::new()
  try {
    foreach ($definition in $definitions) {
      # Create fresh CIM objects for every task; Scheduler object reuse is not reliable.
      $logonTrigger = New-ScheduledTaskTrigger -AtLogOn -User $identity
      $triggers = @($logonTrigger)
      if ($definition.ProcessName -eq 'MacMakeover.Supervisor') {
        # IgnoreNew makes this a cheap health check while the watchdog is healthy.
        $triggers += New-ScheduledTaskTrigger -Once -At ([DateTime]::Now.AddMinutes(1)) `
          -RepetitionInterval (New-TimeSpan -Minutes 1) `
          -RepetitionDuration (New-TimeSpan -Days 3650)
      }
      $principal = New-ScheduledTaskPrincipal -UserId $identity -LogonType Interactive -RunLevel Limited
      $settings = New-ScheduledTaskSettingsSet -Hidden -StartWhenAvailable -DontStopOnIdleEnd `
        -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -MultipleInstances IgnoreNew -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) `
        -ExecutionTimeLimit ([TimeSpan]::Zero)
      if ($StartDisabled) { $settings.Enabled = $false }
      $action = New-ScheduledTaskAction -Execute $definition.Executable
      Register-ScheduledTask -TaskName $definition.TaskName -Action $action -Trigger $triggers `
        -Principal $principal -Settings $settings -Force | Out-Null
      $registered.Add($definition.TaskName)
    }
  } catch {
    foreach ($taskName in $registered) {
      $previousXml = $previousTasks[$taskName]
      if ($previousXml) {
        Register-ScheduledTask -TaskName $taskName -Xml $previousXml -Force | Out-Null
      } else {
        Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
      }
    }
    throw
  }
}

function Get-NativeShellTaskEnabledState {
  param([Parameter(Mandatory)][string]$DeploymentRoot)
  $states = [ordered]@{}
  foreach ($definition in Get-NativeShellTaskDefinitions -DeploymentRoot $DeploymentRoot) {
    $task = Get-ScheduledTask -TaskName $definition.TaskName -ErrorAction SilentlyContinue
    $states[$definition.TaskName] = if ($task) { [bool]$task.Settings.Enabled } else { $null }
  }
  return $states
}

function Suspend-NativeShellTasks {
  param([Parameter(Mandatory)][string]$DeploymentRoot)
  # Disable before stopping: Supervisor repeats every minute, and each component
  # also has Scheduler restart-on-failure. Stop alone does not suppress either.
  $definitions = @(Get-NativeShellTaskDefinitions -DeploymentRoot $DeploymentRoot)
  [array]::Reverse($definitions)
  foreach ($definition in $definitions) {
    $task = Get-ScheduledTask -TaskName $definition.TaskName -ErrorAction SilentlyContinue
    if (-not $task) { continue }
    Disable-ScheduledTask -TaskName $definition.TaskName -ErrorAction Stop | Out-Null
    $task = Get-ScheduledTask -TaskName $definition.TaskName -ErrorAction Stop
    if ($task.Settings.Enabled) { throw "Could not suspend $($definition.TaskName)." }
  }
}

function Restore-NativeShellTaskEnabledState {
  param(
    [Parameter(Mandatory)][string]$DeploymentRoot,
    [Parameter(Mandatory)][System.Collections.IDictionary]$States,
    [switch]$EnableAll
  )
  foreach ($definition in Get-NativeShellTaskDefinitions -DeploymentRoot $DeploymentRoot) {
    $task = Get-ScheduledTask -TaskName $definition.TaskName -ErrorAction SilentlyContinue
    if (-not $task) {
      if ($EnableAll -or ($States.Contains($definition.TaskName) -and $States[$definition.TaskName])) {
        throw "Cannot resume missing task $($definition.TaskName)."
      }
      continue
    }
    $enable = $EnableAll -or ($States.Contains($definition.TaskName) -and $States[$definition.TaskName] -eq $true)
    if ($enable) { Enable-ScheduledTask -TaskName $definition.TaskName -ErrorAction Stop | Out-Null }
    else { Disable-ScheduledTask -TaskName $definition.TaskName -ErrorAction Stop | Out-Null }
    $actual = Get-ScheduledTask -TaskName $definition.TaskName -ErrorAction Stop
    if ([bool]$actual.Settings.Enabled -ne [bool]$enable) { throw "Task enabled state did not settle: $($definition.TaskName)." }
  }
}

function Get-NativeShellDeploymentFiles {
  param([Parameter(Mandatory)][string]$DeploymentRoot)
  $hashes = [ordered]@{}
  if (Test-Path -LiteralPath $DeploymentRoot -PathType Container) {
    foreach ($file in Get-ChildItem -LiteralPath $DeploymentRoot -File -Recurse) {
      $relative = [IO.Path]::GetRelativePath($DeploymentRoot, $file.FullName)
      $hashes[$relative] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256 -ErrorAction Stop).Hash
    }
  }
  return $hashes
}

function Assert-NativeShellDeploymentFiles {
  param(
    [Parameter(Mandatory)][string]$DeploymentRoot,
    [Parameter(Mandatory)][System.Collections.IDictionary]$ExpectedFiles
  )
  if ($ExpectedFiles.Count -eq 0) { throw 'No verified deployment file set is available; native-shell tasks will remain disabled.' }
  $root = [IO.Path]::GetFullPath($DeploymentRoot).TrimEnd('\') + '\'
  foreach ($relative in $ExpectedFiles.Keys) {
    $path = [IO.Path]::GetFullPath((Join-Path $root ([string]$relative)))
    if (-not $path.StartsWith($root, [StringComparison]::OrdinalIgnoreCase) -or
        [string]$ExpectedFiles[$relative] -notmatch '^[a-fA-F0-9]{64}$' -or
        -not (Test-Path -LiteralPath $path -PathType Leaf) -or
        (Get-FileHash -LiteralPath $path -Algorithm SHA256 -ErrorAction Stop).Hash -ne $ExpectedFiles[$relative]) {
      throw "Deployment file set is incomplete or changed at $relative; native-shell tasks will remain disabled."
    }
  }
}

function Stop-NativeShellTasks {
  param(
    [Parameter(Mandatory)]
    [string]$DeploymentRoot
  )

  $definitions = @(Get-NativeShellTaskDefinitions -DeploymentRoot $DeploymentRoot)
  Suspend-NativeShellTasks -DeploymentRoot $DeploymentRoot
  foreach ($definition in $definitions) {
    Stop-ScheduledTask -TaskName $definition.TaskName -ErrorAction SilentlyContinue
  }
  $supervisorName = 'MacMakeover.Supervisor'
  $supervisor = @(Get-NativeShellCurrentSessionProcess -ProcessName $supervisorName)
  $supervisor | Stop-Process -Force -ErrorAction SilentlyContinue

  $processNames = $definitions.ProcessName
  $deadline = [DateTime]::UtcNow.AddSeconds(3)
  do {
    $processes = @(Get-NativeShellCurrentSessionProcess -ProcessName $processNames)
    if ($processes.Count -eq 0) { break }
    $processes | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 100
  } while ([DateTime]::UtcNow -lt $deadline)
  $remaining = @(Get-NativeShellCurrentSessionProcess -ProcessName $processNames)
  if ($remaining.Count -gt 0) {
    $sessionId = [Diagnostics.Process]::GetCurrentProcess().SessionId
    throw "Native-shell stop left $($remaining.Count) process(es) running in session $sessionId."
  }
}

function Start-NativeShellTasks {
  param(
    [Parameter(Mandatory)]
    [string]$DeploymentRoot,
    [switch]$OnlyEnabled
  )

  $definitions = @(Get-NativeShellTaskDefinitions -DeploymentRoot $DeploymentRoot)
  if ($OnlyEnabled) {
    $definitions = @($definitions | Where-Object {
        $task = Get-ScheduledTask -TaskName $_.TaskName -ErrorAction SilentlyContinue
        $task -and $task.Settings.Enabled
      })
  }
  foreach ($definition in $definitions) {
    $task = Get-ScheduledTask -TaskName $definition.TaskName -ErrorAction SilentlyContinue
    if (-not $task) {
      throw "Persistent native-shell task is missing: $($definition.TaskName)"
    }
    if ($task.State -eq 'Disabled') {
      throw "Persistent native-shell task is disabled: $($definition.TaskName)"
    }
  }

  $attemptedDefinitions = [Collections.Generic.List[object]]::new()
  try {
    foreach ($definition in $definitions) {
      $before = @(Get-NativeShellCurrentSessionProcess -ProcessName $definition.ProcessName)
      if ($before.Count -eq 0) { $attemptedDefinitions.Add($definition) }
      Start-ScheduledTask -TaskName $definition.TaskName
      $deadline = [DateTime]::UtcNow.AddSeconds(8)
      do {
        Start-Sleep -Milliseconds 200
        $process = @(Get-NativeShellCurrentSessionProcess -ProcessName $definition.ProcessName)
      } until ($process.Count -gt 0 -or [DateTime]::UtcNow -ge $deadline)
      if ($process.Count -eq 0) {
        throw "$($definition.TaskName) did not start its interactive process within 8 seconds."
      }
      if ($before.Count -eq 0) {
        $startedIds = @($process.Id)
        Start-Sleep -Milliseconds 500
        $stable = @(Get-NativeShellCurrentSessionProcess -ProcessName $definition.ProcessName |
          Where-Object { $_.Id -in $startedIds })
        if ($stable.Count -ne 1) {
          throw "$($definition.TaskName) did not retain one stable interactive process after startup."
        }
      }
    }
  } catch {
    foreach ($definition in $attemptedDefinitions) {
      Stop-ScheduledTask -TaskName $definition.TaskName -ErrorAction SilentlyContinue
      Get-NativeShellCurrentSessionProcess -ProcessName $definition.ProcessName |
        Stop-Process -Force -ErrorAction SilentlyContinue
    }
    throw
  }
}
