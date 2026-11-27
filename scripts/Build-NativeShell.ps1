[CmdletBinding()]
param(
  [string]$Configuration = 'Release',
  [string]$Destination = (Join-Path $env:TEMP 'MacMakeover\native-shell-build')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$liveDeploymentRoot = [System.IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'MacMakeover\bin'))
$resolvedDestination = [System.IO.Path]::GetFullPath($Destination)
if ($resolvedDestination.Equals($liveDeploymentRoot, [StringComparison]::OrdinalIgnoreCase)) {
  throw 'Build-NativeShell.ps1 refuses to publish directly over the running shell. Build to staging, then use the controlled deployment workflow so every component is restarted.'
}
$projects = @(
  (Join-Path $repoRoot 'tools\MacMakeover.MenuHost\MacMakeover.MenuHost.csproj'),
  (Join-Path $repoRoot 'tools\MacMakeover.MenuBar\MacMakeover.MenuBar.csproj'),
  (Join-Path $repoRoot 'tools\MacMakeover.Dock\MacMakeover.Dock.csproj'),
  (Join-Path $repoRoot 'tools\MacMakeover.Supervisor\MacMakeover.Supervisor.csproj'),
  (Join-Path $repoRoot 'tools\AwakeAndAvailable\AwakeAndAvailable.csproj')
)
$publishParent = [IO.Path]::GetFullPath((Join-Path $env:TEMP 'MacMakeover\native-shell-publish'))
$publishRunId = [guid]::NewGuid().ToString('N')
$publishRoot = Join-Path $publishParent $publishRunId

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
  throw 'The .NET 10 SDK is required to build the native shell.'
}

try {
  New-Item -ItemType Directory -Force -Path $publishRoot, $Destination | Out-Null

  foreach ($project in $projects) {
    $name = [System.IO.Path]::GetFileNameWithoutExtension($project)
    $projectOutput = Join-Path $publishRoot $name
    $publishArgs = @(
      'publish', $project,
      '--configuration', $Configuration,
      '--runtime', 'win-x64',
      '--self-contained', 'false',
      '--output', $projectOutput,
      '-p:DebugType=None',
      '-p:DebugSymbols=false'
    )
    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) {
      throw "dotnet publish failed for $name."
    }

    Copy-Item -Path (Join-Path $projectOutput '*') -Destination $Destination -Recurse -Force
  }

  try {
    $claudePackage = Get-AppxPackage -Name Claude -ErrorAction Stop |
      Sort-Object Version -Descending |
      Select-Object -First 1
    if ($claudePackage) {
      $claudeLogo = Join-Path $claudePackage.InstallLocation 'assets\Square150x150Logo.png'
      if (Test-Path -LiteralPath $claudeLogo) {
        $dockAssets = Join-Path $Destination 'Assets\Dock'
        New-Item -ItemType Directory -Force -Path $dockAssets | Out-Null
        Copy-Item -LiteralPath $claudeLogo -Destination (Join-Path $dockAssets 'Claude.png') -Force
      }
    }
  } catch {
    # Store package inventory can be denied in restricted build sessions. This
    # optional icon enrichment must not invalidate otherwise complete binaries.
    Write-Warning "Optional Claude Store icon could not be copied; using the Dock's normal icon fallback. $($_.Exception.Message)"
  }

  $executables = @(
    'MacMakeover.MenuBar.exe',
    'MacMakeover.MenuHost.exe',
    'MacMakeover.Dock.exe',
    'AwakeAndAvailable.exe',
    'MacMakeover.Supervisor.exe'
  )
  $manifestExecutables = [ordered]@{}
  foreach ($exe in $executables) {
    $exePath = Join-Path $Destination $exe
    if (Test-Path -LiteralPath $exePath) {
      $manifestExecutables[$exe] = (Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash
    }
  }
  foreach ($exe in $executables) {
    if (-not $manifestExecutables.Contains($exe)) {
      throw "Native-shell publish is incomplete; cannot create deployment manifest without $exe."
    }
  }
  $manifestAssemblies = [ordered]@{}
  foreach ($assembly in @('MacMakeover.MenuBar.dll', 'MacMakeover.MenuHost.dll', 'MacMakeover.Dock.dll')) {
    $assemblyPath = Join-Path $Destination $assembly
    if (-not (Test-Path -LiteralPath $assemblyPath -PathType Leaf)) {
      throw "Native-shell publish is incomplete; cannot create deployment manifest without $assembly."
    }
    $manifestAssemblies[$assembly] = (Get-FileHash -LiteralPath $assemblyPath -Algorithm SHA256).Hash
  }
  $manifestObj = [ordered]@{
    generatedAt = (Get-Date).ToString('o')
    executables = $manifestExecutables
    assemblies = $manifestAssemblies
  }
  $manifestPath = Join-Path $Destination 'deployment-manifest.json'
  [System.IO.File]::WriteAllText($manifestPath, ($manifestObj | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding($false)))

  $required = @(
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
  )
  foreach ($item in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $Destination $item))) {
      throw "Native-shell publish is incomplete: $item"
    }
  }

  Write-Host "Native shell published to $Destination"
} finally {
  # Each build owns one GUID child. Never remove the shared parent, a sibling
  # build's files, or a destination supplied by the caller.
  $resolvedPublishRoot = [IO.Path]::GetFullPath($publishRoot)
  if (-not [IO.Path]::GetDirectoryName($resolvedPublishRoot).Equals($publishParent, [StringComparison]::OrdinalIgnoreCase) -or
      [IO.Path]::GetFileName($resolvedPublishRoot) -ne $publishRunId -or
      $publishRunId -notmatch '^[0-9a-f]{32}$') {
    throw "Refusing cleanup outside this build's temporary publish directory: $resolvedPublishRoot"
  }
  if (Test-Path -LiteralPath $resolvedPublishRoot) {
    try { Remove-Item -LiteralPath $resolvedPublishRoot -Recurse -Force -ErrorAction Stop }
    catch { Write-Warning "Could not clean this build's temporary publish directory: $($_.Exception.Message)" }
  }
}
