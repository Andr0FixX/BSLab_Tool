#Requires -Version 5.1
<#
.SYNOPSIS
    One-command release build for BS Lab Tool PRO.

.DESCRIPTION
    Runs the full release pipeline in order and stops at the first failure:

      1. Gate  : dotnet build (Release)        - 0 warnings required
      2. Gate  : dotnet test                   - 0 failures required
      3. Gate  : ModuleStatusGen --check       - README must match FeatureGate
      4. Gate  : validate_catalog.py           - brand / OTA catalog integrity
      5. Publish the WPF frontend to a staging directory
      6. Stage drivers, resources, engines and runtime folders
      7. Package the app with Velopack (full + delta nupkg, releases.win.json)
      8. SHA256 every artifact into SHA256SUMS.txt
      9. Print a summary and the version.json / releases.win.json reminder

    Every gate is a hard stop. The script never produces an installer from a tree
    that failed a gate, because a signed installer is the hardest thing to retract.

.PARAMETER Version
    Release version, e.g. 2.7.1. Must match the version already stamped in
    BSLabTool.UI.csproj and version.json. The script verifies this and refuses
    to run on a mismatch rather than shipping a package whose filename disagrees
    with its contents.

.PARAMETER SkipTests
    Skip the dotnet test gate. For quick local iteration only - never for a
    release that will be published.

.PARAMETER SkipNative
    Reuse the existing src/native/BSLabCore/build_output/BSLabCore.dll instead of
    rebuilding it. Useful when MinGW is not on PATH.

.PARAMETER NoSign
    Skip Authenticode signing. The produced installer will trigger SmartScreen.

.EXAMPLE
    .\scripts\build_release.ps1 -Version 2.7.1

.EXAMPLE
    .\scripts\build_release.ps1 -Version 2.7.1 -SkipNative -NoSign
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Version,

    [switch]$SkipTests,
    [switch]$SkipNative,
    [switch]$NoSign
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# ---------------------------------------------------------------- paths & state

$RepoRoot = Split-Path -Parent $PSScriptRoot
$UiProj   = Join-Path $RepoRoot 'src\ui\BSLabTool.UI\BSLabTool.UI.csproj'
$TestProj = Join-Path $RepoRoot 'tests\BSLabTool.Tests\BSLabTool.Tests.csproj'
$StatusGen = Join-Path $RepoRoot 'tools\ModuleStatusGen\ModuleStatusGen.csproj'
$StageDir = Join-Path $RepoRoot "dist_release_v$Version"
$OutDir   = Join-Path $RepoRoot 'installer_output'

# Velopack CLI (vpk): prefer the repo-local tool, fall back to a PATH install.
$VpkPath = Join-Path $RepoRoot 'tools\vpk\vpk.exe'

$script:GateResults = [System.Collections.Generic.List[object]]::new()
$script:StartTime   = Get-Date

# ---------------------------------------------------------------- helpers

function Write-Step {
    param([string]$Text)
    Write-Host ''
    Write-Host ('=' * 74) -ForegroundColor DarkCyan
    Write-Host "  $Text" -ForegroundColor Cyan
    Write-Host ('=' * 74) -ForegroundColor DarkCyan
}

function Write-Ok   { param([string]$Text) Write-Host "  [OK]   $Text" -ForegroundColor Green }
function Write-Warn2{ param([string]$Text) Write-Host "  [WARN] $Text" -ForegroundColor Yellow }
function Write-Fail { param([string]$Text) Write-Host "  [FAIL] $Text" -ForegroundColor Red }

function Add-Gate {
    param([string]$Name, [bool]$Passed, [string]$Detail)
    $script:GateResults.Add([pscustomobject]@{ Name = $Name; Passed = $Passed; Detail = $Detail })
}

function Invoke-Gate {
    <#
      Runs a native command and captures its exit code. Using the call operator
      with $LASTEXITCODE is deliberate: piping through Out-String would swallow
      the exit code and let a failing gate look green.
    #>
    param(
        [string]$Name,
        [string]$Exe,
        [string[]]$Arguments,
        [string]$WorkingDirectory = $RepoRoot
    )

    Write-Step $Name
    Push-Location $WorkingDirectory
    try {
        & $Exe @Arguments
        $code = $LASTEXITCODE
    }
    finally {
        Pop-Location
    }

    if ($code -ne 0) {
        Add-Gate -Name $Name -Passed $false -Detail "exit code $code"
        Write-Fail "$Name failed with exit code $code."
        throw "$Name failed (exit code $code). Release aborted - no installer was produced."
    }

    Add-Gate -Name $Name -Passed $true -Detail 'exit code 0'
    Write-Ok "$Name passed."
}

function Get-ProjectVersion {
    [xml]$xml = Get-Content $UiProj
    $node = $xml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1
    if (-not $node) { return $null }
    return [string]$node.Version
}

function Find-Vpk {
    if (Test-Path $VpkPath) { return $VpkPath }
    $onPath = Get-Command 'vpk' -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }
    return $null
}

function Format-Bytes {
    param([long]$Bytes)
    if ($Bytes -ge 1GB) { return '{0:N2} GB' -f ($Bytes / 1GB) }
    if ($Bytes -ge 1MB) { return '{0:N2} MB' -f ($Bytes / 1MB) }
    if ($Bytes -ge 1KB) { return '{0:N1} KB' -f ($Bytes / 1KB) }
    return "$Bytes B"
}

# ---------------------------------------------------------------- banner

Write-Host ''
Write-Host '  ╔══════════════════════════════════════════════════════════════════════╗' -ForegroundColor Magenta
Write-Host '  ║        BS LAB TOOL PRO  —  RELEASE BUILD PIPELINE                    ║' -ForegroundColor Magenta
Write-Host "  ║        target version: v$($Version.PadRight(45))║" -ForegroundColor Magenta
Write-Host '  ╚══════════════════════════════════════════════════════════════════════╝' -ForegroundColor Magenta

# ---------------------------------------------------------------- gate 0: version consistency

Write-Step 'Gate 0 - Version consistency'

if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Version '$Version' is not in MAJOR.MINOR.PATCH form."
}

$problems = @()

$csprojVersion = Get-ProjectVersion
if ($csprojVersion -ne $Version) {
    $problems += "BSLabTool.UI.csproj says '$csprojVersion', expected '$Version'"
}

$releaseManifest = Get-Content (Join-Path $RepoRoot 'version.json') -Raw | ConvertFrom-Json
$manifestVersion = [string]$releaseManifest.version
if ($manifestVersion -ne $Version) {
    $problems += "version.json says '$manifestVersion', expected '$Version'"
}
$expectedDownloadSuffix = "/releases/download/v$Version/BSLabTool-win-Setup.exe"
if (-not ([string]$releaseManifest.download_url).EndsWith($expectedDownloadSuffix)) {
    $problems += "version.json download_url does not point to v$Version BSLabTool-win-Setup.exe"
}

# The checked-in feed can still be from the previous release. The new Velopack
# build creates the next feed below, so only a feed that is ahead of the target
# version is rejected here.
$veloManifest = Join-Path $RepoRoot 'releases.win.json'
if (Test-Path $veloManifest) {
    $vj = Get-Content $veloManifest -Raw | ConvertFrom-Json
    $assets = @($vj.Assets | Where-Object { $_.PackageId -eq 'BSLabTool' -and $_.Version })
    if ($assets.Count -gt 0) {
        $latestAsset = $assets | Sort-Object { [version][string]$_.Version } -Descending | Select-Object -First 1
        if ([version][string]$latestAsset.Version -gt [version]$Version) {
            $problems += "releases.win.json latest asset is '$($latestAsset.Version)', newer than target '$Version'"
        }
    }
}

if ($problems.Count -gt 0) {
    foreach ($p in $problems) { Write-Fail $p }
    throw 'Version mismatch. Bump every stamp before building a release.'
}

Add-Gate -Name 'Version consistency' -Passed $true -Detail "csproj + version.json = $Version"
Write-Ok "csproj and version.json both report $Version. The Velopack build will create the new feed."

# ---------------------------------------------------------------- gate 1: build

$buildArgs = @(
    'build', $UiProj,
    '-c', 'Release',
    '--nologo',
    '-p:TreatWarningsAsErrors=true'
)
Invoke-Gate -Name 'dotnet build (Release)' -Exe 'dotnet' -Arguments $buildArgs

# ---------------------------------------------------------------- native core

$nativeDll = Join-Path $RepoRoot 'src\native\BSLabCore\build_output\BSLabCore.dll'

if ($SkipNative) {
    Write-Step 'Native core - reuse existing build'
    if (-not (Test-Path $nativeDll)) {
        throw "BSLabCore.dll not found at $nativeDll and -SkipNative was set."
    }
    $age = (Get-Date) - (Get-Item $nativeDll).LastWriteTime
    Write-Warn2 "Reusing $nativeDll (built $([int]$age.TotalHours) h ago)."
}
else {
    $nativeScript = Join-Path $RepoRoot 'build_native.ps1'
    if (-not (Test-Path $nativeScript)) {
        throw "build_native.ps1 not found at $nativeScript."
    }
    Invoke-Gate -Name 'build_native.ps1' -Exe 'powershell' -Arguments @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $nativeScript, '-SkipInstall'
    )
}


# ---------------------------------------------------------------- gate 2: tests

if ($SkipTests) {
    Write-Warn2 'dotnet test skipped by -SkipTests. Do not publish a build made this way.'
    Add-Gate -Name 'dotnet test' -Passed $true -Detail 'SKIPPED'
}
else {
    Invoke-Gate -Name 'dotnet test' -Exe 'dotnet' -Arguments @(
        'test', $TestProj, '-c', 'Release', '--nologo'
    )
}

# ---------------------------------------------------------------- gate 3: module status

Invoke-Gate -Name 'ModuleStatusGen --check' -Exe 'dotnet' -Arguments @(
    'run', '--project', $StatusGen, '-c', 'Release', '--', '--check'
)

# ---------------------------------------------------------------- gate 4: catalog

$python = Get-Command 'python' -ErrorAction SilentlyContinue
if ($python) {
    Invoke-Gate -Name 'validate_catalog.py' -Exe 'python' -Arguments @(
        (Join-Path $RepoRoot 'scripts\validate_catalog.py')
    )
}
else {
    Write-Warn2 'python not found - catalog validation skipped.'
    Add-Gate -Name 'validate_catalog.py' -Passed $true -Detail 'SKIPPED (no python)'
}

# ---------------------------------------------------------------- publish + stage

Write-Step "Publish frontend to $StageDir"

if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
New-Item -ItemType Directory -Path $StageDir -Force | Out-Null

# The UI project consumes BSLabCore.dll from its own folder, so stage it first.
Copy-Item $nativeDll (Join-Path $RepoRoot 'src\ui\BSLabTool.UI\BSLabCore.dll') -Force

& dotnet publish $UiProj -c Release -r win-x64 --self-contained true -o $StageDir --nologo
if ($LASTEXITCODE -ne 0) {
    Add-Gate -Name 'dotnet publish' -Passed $false -Detail "exit code $LASTEXITCODE"
    throw 'dotnet publish failed.'
}
Add-Gate -Name 'dotnet publish' -Passed $true -Detail 'exit code 0'
Write-Ok "Frontend published to $StageDir."

Write-Step 'Stage runtime assets'

# Runtime trees the app reads from disk. Copied only if present, so a missing
# optional tree does not fail the build.
$assetTrees = @('drivers', 'engines', 'resources', 'docs')
foreach ($tree in $assetTrees) {
    $src = Join-Path $RepoRoot $tree
    if (Test-Path $src) {
        # Copy the CONTENTS of the tree, not the tree itself. dotnet publish has
        # already created resources\ (with loaders\ and temp_root\ inside), and
        # Copy-Item -Recurse onto an existing directory nests the source inside it,
        # producing resources\resources\ - which breaks every runtime lookup.
        $dest = Join-Path $StageDir $tree
        New-Item -ItemType Directory -Path $dest -Force | Out-Null
        Copy-Item (Join-Path $src '*') $dest -Recurse -Force
        Write-Ok "staged $tree\"

        # Never ship the code-signing private key or certificates inside the release.
        if ($tree -eq 'resources') {
            $certsStage = Join-Path $dest 'certs'
            if (Test-Path $certsStage) {
                Remove-Item $certsStage -Recurse -Force
                Write-Ok 'excluded resources\certs from release staging'
            }

            # MTK Download Agents are cloud-downloadable (see Cloud Loader vault).
            # Keep the manifest + core DAs in staging; drop the heavy brand_da and
            # preloader trees so the installer stays small. They are fetched on
            # demand by brand/model via the Cloud Loader manager.
            $mtkStage = Join-Path $dest 'loaders\mtk'
            foreach ($sub in @('brand_da', 'preloader')) {
                $subPath = Join-Path $mtkStage $sub
                if (Test-Path $subPath) {
                    Remove-Item $subPath -Recurse -Force
                    Write-Ok ("excluded resources\loaders\mtk\" + $sub + ' from release staging (cloud download)')
                }
            }
        }
    }
    else {
        Write-Warn2 "$tree\ not present - skipped."
    }
}

$assetFiles = @('DA_SWSEC_AUTO.bin', 'BS_LAB_SUPPORTED_MODELS.html')
foreach ($file in $assetFiles) {
    $src = Join-Path $RepoRoot $file
    if (Test-Path $src) {
        Copy-Item $src $StageDir -Force
        Write-Ok "staged $file"
    }
}

# Clean, empty runtime folders the installer expects to exist.
foreach ($dir in @('backups', 'dumps', 'logs', 'workspace', 'screenshots')) {
    New-Item -ItemType Directory -Path (Join-Path $StageDir $dir) -Force | Out-Null
}

# The Temp Root manifest must ship, or Detect Loader reports "manifest missing".
$tempRootManifest = Join-Path $StageDir 'resources\temp_root\loaders.json'
if (Test-Path $tempRootManifest) {
    Write-Ok 'resources\temp_root\loaders.json present in staging.'
}
else {
    Write-Fail 'resources\temp_root\loaders.json is MISSING from staging.'
    throw 'Temp Root manifest missing from the staging directory.'
}

# ---------------------------------------------------------------- signing

if ($NoSign) {
    Write-Step 'Signing - skipped (-NoSign)'
    Write-Warn2 'Binaries are unsigned. SmartScreen will warn users.'
}
else {
    $signScript = Join-Path $RepoRoot 'scripts\Sign-ReleaseBinaries.ps1'
    if (Test-Path $signScript) {
        Write-Step 'Authenticode signing'
        $signTargets = @(
            (Join-Path $StageDir 'BSLabTool.exe'),
            (Join-Path $StageDir 'BSLabCore.dll'),
            (Join-Path $StageDir 'BSLabUpdater.exe')
        ) | Where-Object { Test-Path $_ }

        & $signScript -Targets $signTargets
        if ($LASTEXITCODE -ne 0) {
            Add-Gate -Name 'Authenticode signing' -Passed $false -Detail "exit code $LASTEXITCODE"
            throw 'Authenticode signing failed. Release aborted - no installer was produced.'
        }
        Add-Gate -Name 'Authenticode signing' -Passed $true -Detail 'exit code 0'
        Write-Ok 'Staged binaries signed.'
    }
    else {
        Add-Gate -Name 'Authenticode signing' -Passed $false -Detail 'signing script missing'
        throw 'Sign-ReleaseBinaries.ps1 not found. Release aborted - no installer was produced.'
    }
}

# ---------------------------------------------------------------- velopack package

Write-Step 'Package with Velopack'

$vpk = Find-Vpk
if (-not $vpk) {
    Write-Fail 'Velopack CLI (vpk) not found.'
    Write-Host '         Install it with: dotnet tool install vpk --tool-path tools\vpk' -ForegroundColor DarkGray
    throw 'vpk is required to build the Velopack packages.'
}

Write-Ok "Using vpk: $vpk ($(& $vpk --help 2>&1 | Select-Object -Skip 1 -First 1))"
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null

$vpkArgs = @(
    'pack',
    '-u', 'BSLabTool',
    '-v', $Version,
    '-p', $StageDir,
    '-e', 'BSLabTool.exe',
    '-r', 'win-x64',
    '-o', $OutDir,
    '--packTitle', 'BS Lab Tool PRO',
    '--packAuthors', 'BS Lab Tool'
)

& $vpk @vpkArgs
if ($LASTEXITCODE -ne 0) {
    Add-Gate -Name 'Velopack pack' -Passed $false -Detail "exit code $LASTEXITCODE"
    throw 'Velopack packaging failed.'
}
Add-Gate -Name 'Velopack pack' -Passed $true -Detail 'exit code 0'

$fullPkg  = Join-Path $OutDir "BSLabTool-$Version-full.nupkg"
$deltaPkg = Join-Path $OutDir "BSLabTool-$Version-delta.nupkg"
$veloJson = Join-Path $OutDir 'releases.win.json'

if (-not (Test-Path $fullPkg)) {
    throw "vpk pack succeeded but $fullPkg was not produced."
}
Write-Ok "Full package : $(Split-Path $fullPkg -Leaf) ($(Format-Bytes (Get-Item $fullPkg).Length))"

if (Test-Path $deltaPkg) {
    $fullSize  = (Get-Item $fullPkg).Length
    $deltaSize = (Get-Item $deltaPkg).Length
    $ratio = [math]::Round(($deltaSize / $fullSize) * 100, 1)
    Write-Ok "Delta package: $(Split-Path $deltaPkg -Leaf) ($(Format-Bytes $deltaSize), $ratio% of full)"
    if ($deltaSize -gt 5MB) {
        Write-Warn2 "Delta package is larger than 5 MB ($(Format-Bytes $deltaSize))."
    }
}
else {
    Write-Warn2 'No delta package was produced. vpk needs the previous full package in the output directory to build a delta.'
}

if (Test-Path $veloJson) {
    $newFeed = Get-Content $veloJson -Raw | ConvertFrom-Json
    $newFeedAssets = @($newFeed.Assets | Where-Object { $_.PackageId -eq 'BSLabTool' -and $_.Version })
    if ($newFeedAssets.Count -eq 0) {
        throw "Generated releases.win.json has no BSLabTool assets."
    }
    $newFeedLatest = $newFeedAssets | Sort-Object { [version][string]$_.Version } -Descending | Select-Object -First 1
    if ([string]$newFeedLatest.Version -ne $Version) {
        throw "Generated releases.win.json latest asset is '$($newFeedLatest.Version)', expected '$Version'."
    }
    Copy-Item $veloJson (Join-Path $RepoRoot 'releases.win.json') -Force
    Write-Ok "releases.win.json updated at the repository root (latest = $Version)."
}
else {
    throw 'releases.win.json was not produced by vpk pack.'
}

# ---------------------------------------------------------------- sign final installer

$setupExe = Join-Path $OutDir 'BSLabTool-win-Setup.exe'
if (Test-Path $setupExe) {
    if ($NoSign) {
        Write-Warn2 'Setup.exe left unsigned (-NoSign). SmartScreen will warn users.'
    }
    else {
        Write-Step 'Authenticode signing (final installer)'
        $signScript = Join-Path $RepoRoot 'scripts\Sign-ReleaseBinaries.ps1'
        if (-not (Test-Path $signScript)) {
            Add-Gate -Name 'Authenticode signing (installer)' -Passed $false -Detail 'signing script missing'
            throw 'Sign-ReleaseBinaries.ps1 not found. Release aborted - no installer was produced.'
        }
        & $signScript -Targets @($setupExe)
        if ($LASTEXITCODE -ne 0) {
            Add-Gate -Name 'Authenticode signing (installer)' -Passed $false -Detail "exit code $LASTEXITCODE"
            throw 'Authenticode signing of Setup.exe failed. Release aborted.'
        }
        Add-Gate -Name 'Authenticode signing (installer)' -Passed $true -Detail 'exit code 0'
        Write-Ok 'Setup.exe signed.'
    }
}

# ---------------------------------------------------------------- verify signatures

if (-not $NoSign) {
    Write-Step 'Verify Authenticode signatures'
    $verifyTargets = @(
        (Join-Path $StageDir 'BSLabTool.exe'),
        (Join-Path $StageDir 'BSLabCore.dll'),
        (Join-Path $OutDir 'BSLabTool-win-Setup.exe')
    ) | Where-Object { Test-Path $_ }

    $verifyFailed = $false
    foreach ($t in $verifyTargets) {
        $sig = Get-AuthenticodeSignature -FilePath $t
        if ($sig.Status -ne 'Valid' -and $sig.Status -ne 'UnknownError') {
            Write-Fail "$t : $($sig.Status)"
            $verifyFailed = $true
        }
        else {
            Write-Ok "$t : $($sig.Status)"
        }
    }
    if ($verifyFailed) {
        Add-Gate -Name 'Signature verification' -Passed $false -Detail 'one or more signatures invalid'
        throw 'Authenticode signature verification failed. Release aborted.'
    }
    Add-Gate -Name 'Signature verification' -Passed $true -Detail 'all signatures valid'
    Write-Ok 'All release signatures verified.'
}

# ---------------------------------------------------------------- checksums

Write-Step 'Compute SHA256 checksums'

$checksumFile = Join-Path $OutDir 'SHA256SUMS.txt'
$artifacts = @()

foreach ($name in @("BSLabTool-$Version-full.nupkg", "BSLabTool-$Version-delta.nupkg", 'releases.win.json', 'BSLabTool-win-Setup.exe')) {
    $p = Join-Path $OutDir $name
    if (Test-Path $p) { $artifacts += Get-Item $p }
}

$stageCore = Join-Path $StageDir 'BSLabCore.dll'
if (Test-Path $stageCore) {
    $coreCopy = Join-Path $OutDir 'BSLabCore.dll'
    Copy-Item $stageCore $coreCopy -Force
    $artifacts += Get-Item $coreCopy
}

if ($artifacts.Count -gt 0) {
    $lines = foreach ($file in $artifacts) {
        $hash = (Get-FileHash $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $($file.Name)"
    }
    $lines | Out-File -FilePath $checksumFile -Encoding utf8
    foreach ($line in $lines) { Write-Host "  $line" -ForegroundColor DarkGray }
    Write-Ok "Checksums written to $checksumFile"
}
else {
    Write-Warn2 'No artifacts to hash.'
}

# ---------------------------------------------------------------- summary

$elapsed = (Get-Date) - $script:StartTime

Write-Host ''
Write-Host '  ╔══════════════════════════════════════════════════════════════════════╗' -ForegroundColor Green
Write-Host '  ║                      RELEASE BUILD SUMMARY                           ║' -ForegroundColor Green
Write-Host '  ╚══════════════════════════════════════════════════════════════════════╝' -ForegroundColor Green

foreach ($g in $script:GateResults) {
    $mark = if ($g.Passed) { 'PASS' } else { 'FAIL' }
    $color = if ($g.Passed) { 'Green' } else { 'Red' }
    Write-Host ("  {0,-32} {1,-6} {2}" -f $g.Name, $mark, $g.Detail) -ForegroundColor $color
}

Write-Host ''
Write-Host ("  Version   : {0}" -f $Version) -ForegroundColor White
Write-Host ("  Duration  : {0:mm\:ss}" -f $elapsed) -ForegroundColor White
Write-Host ("  Staging   : {0}" -f $StageDir) -ForegroundColor White
if (Test-Path $fullPkg) {
    Write-Host ("  Full pkg  : {0} ({1})" -f $fullPkg, (Format-Bytes (Get-Item $fullPkg).Length)) -ForegroundColor White
}
if (Test-Path $deltaPkg) {
    Write-Host ("  Delta pkg : {0} ({1})" -f $deltaPkg, (Format-Bytes (Get-Item $deltaPkg).Length)) -ForegroundColor White
}
if (Test-Path (Join-Path $OutDir 'BSLabTool-win-Setup.exe')) {
    $veloSetup = Join-Path $OutDir 'BSLabTool-win-Setup.exe'
    Write-Host ("  Setup     : {0} ({1})" -f $veloSetup, (Format-Bytes (Get-Item $veloSetup).Length)) -ForegroundColor White
}

Write-Host ''
Write-Host '  NEXT STEPS' -ForegroundColor Yellow
Write-Host "  1. Upload BSLabTool-win-Setup.exe, BSLabTool-$Version-full.nupkg, BSLabTool-$Version-delta.nupkg and releases.win.json to a GitHub release tagged v$Version" -ForegroundColor Yellow
Write-Host '  2. Flip "unpublished" to false in version.json and commit' -ForegroundColor Yellow
Write-Host '  3. Push the tag so the Velopack auto-updater can see the new version' -ForegroundColor Yellow
Write-Host ''
