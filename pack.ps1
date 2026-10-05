<#
.SYNOPSIS
    Packages ReproStudio into a portable folder and zip.

.DESCRIPTION
    Runs the normal solution build, then copies its runnable output from
    out\<configuration>\<platform>\ into
    out\packages\ReproStudio-<platform>\:

        ReproStudio-x64\
            ReproStudio.exe               <- run this
            runner-base\                  <- the prebuilt runner, copied per WASDK version
            samples\                      <- example repro files
            probes\                       <- one-question platform checks, re-runnable
            investigations\               <- per-bug harnesses
            ...

    Repro files come from the source tree, not locally edited build-output copies.

    The console host has no Windows App SDK dependency, which keeps the bundle small
    and means the tool still runs (and can still tell you why) when the WASDK build
    under test will not start.

    Both executables are self-contained for .NET, and the runner is additionally
    self-contained for the Windows App SDK, so the target machine needs no SDK, no .NET
    runtime, and no Windows App SDK runtime installed. The floor is Windows 10 1809
    (17763), the minimum for both .NET 10 and every Windows App SDK version this tool
    provisions.

    Nothing in the bundle is written to at run time. Downloaded packages and provisioned
    per-version runners go to %LOCALAPPDATA%\winui-repro-app on the machine it runs on,
    so the folder can live on read-only media.

.PARAMETER Platform
    x64 (default), x86, or ARM64. This is the architecture of the *target* machine.

.PARAMETER Configuration
    Release (default) or Debug.

.PARAMETER OutputRoot
    Parent directory for package folders. Defaults to out\packages next to this
    script. Relative paths are resolved from the current working directory.

.PARAMETER PackageName
    Name of the directly copyable package folder and zip. Defaults to
    ReproStudio-<platform>. An existing folder is replaced only when it contains
    the ownership marker written by this script.

.PARAMETER LocalWinUi
    Path to a built Microsoft.WindowsAppSDK.WinUI .nupkg with dependency and managed
    API metadata. Stages it into local-winui\, preprovisions its declared dependencies,
    and writes run-fixed.cmd. No Windows App SDK version is required.
    Add -Preprovision only to select an explicit Windows App SDK baseline as well.

.PARAMETER Preprovision
    Windows App SDK versions to bake into a cache\ folder inside the bundle, so the
    target machine needs no internet. Slow and large, but the only way to run on a
    machine that is offline or firewalled off from NuGet.

.PARAMETER NoZip
    Prepare the distribution folder but skip the zip. For local development,
    use dotnet build instead.

.EXAMPLE
    .\pack.ps1
    .\pack.ps1 -Platform ARM64

.EXAMPLE
    # Creates out\packages\issue-1234, ready to copy to another machine.
    .\pack.ps1 -PackageName issue-1234 -NoZip

.EXAMPLE
    # Offline bundle for testing a private WinUI build on a machine with no network.
    .\pack.ps1 -PackageName issue-1234 -LocalWinUi D:\winui\PackageStore\Microsoft.WindowsAppSDK.WinUI.3.0.0-dev.nupkg
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'x86', 'ARM64')]
    [string] $Platform = 'x64',

    [ValidateSet('Release', 'Debug')]
    [string] $Configuration = 'Release',

    [string] $OutputRoot,

    [string] $PackageName,

    [string] $LocalWinUi,

    [string[]] $Preprovision,

    [switch] $NoZip
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $repoRoot 'out\packages'
}
$OutputRoot = [System.IO.Path]::GetFullPath($OutputRoot)

if ([string]::IsNullOrWhiteSpace($PackageName)) {
    $PackageName = 'ReproStudio-' + $Platform
}
if ([System.IO.Path]::IsPathRooted($PackageName) -or
    $PackageName.IndexOfAny([System.IO.Path]::GetInvalidFileNameChars()) -ge 0 -or
    $PackageName -in @('.', '..') -or
    $PackageName.TrimEnd([char[]]@(' ', '.')) -ne $PackageName) {
    throw '-PackageName must be a valid directory name, not a path.'
}

if ($LocalWinUi) {
    if (-not (Test-Path -LiteralPath $LocalWinUi -PathType Leaf)) {
        throw "No such WinUI package: $LocalWinUi. Pass a complete .nupkg from the WinUI repo's PackageStore."
    }
    $LocalWinUi = (Resolve-Path -LiteralPath $LocalWinUi).Path
}

$stage = Join-Path $OutputRoot $PackageName
$packageMarkerName = '.reprostudio-package'
$packageMarker = Join-Path $stage $packageMarkerName
$replacingExistingPackage = Test-Path -LiteralPath $stage
if ($replacingExistingPackage -and
    -not (Test-Path -LiteralPath $packageMarker -PathType Leaf)) {
    throw "Refusing to replace $stage because it was not created by pack.ps1. Choose another -PackageName or remove the directory yourself."
}

$zip = $stage + '.zip'
if (-not $NoZip -and
    (Test-Path -LiteralPath $zip) -and
    -not $replacingExistingPackage) {
    throw "Refusing to replace $zip without its pack.ps1-owned package folder. Choose another -PackageName or remove the file yourself."
}

$solution = Join-Path $repoRoot 'ReproStudio.slnx'
$cliProject = Join-Path $repoRoot 'ReproStudio.csproj'
$runnerProject = Join-Path $repoRoot 'src\ReproStudio.Runner\ReproStudio.Runner.csproj'

$buildArgs = @(
    '-c', $Configuration
    '-p:Platform=' + $Platform
)

function Get-OutputDirectory([string] $project) {
    $output = & dotnet msbuild $project @(
        '-p:Configuration=' + $Configuration
        '-p:Platform=' + $Platform
        '-getProperty:OutDir'
    ) | Select-Object -Last 1

    if ($LASTEXITCODE -ne 0 -or -not $output) { throw "Could not read OutDir for $project." }
    $output = $output.Trim()
    if (-not [System.IO.Path]::IsPathRooted($output)) {
        $output = Join-Path (Split-Path -Parent $project) $output
    }
    return [System.IO.Path]::GetFullPath($output)
}

function Copy-Tree([string] $source, [string] $destination, [string[]] $excludeDirectories = @()) {
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    $copyArgs = @($source, $destination, '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:2', '/W:1')
    if ($excludeDirectories.Count -gt 0) {
        $copyArgs += @('/XD') + $excludeDirectories
    }
    $null = robocopy @copyArgs
    # Robocopy uses exit codes 0-7 for success.
    if ($LASTEXITCODE -ge 8) { throw "Copy failed ($source -> $destination), robocopy exit $LASTEXITCODE." }
}

function Measure-Tree([string] $path) {
    $files = Get-ChildItem -Path $path -Recurse -File
    $bytes = ($files | Measure-Object -Property Length -Sum).Sum
    return '{0:N0} files, {1:N0} MB' -f $files.Count, ($bytes / 1MB)
}

function Write-CmdLauncher([string] $path, [string] $version, [string] $extra, [string] $what) {
    $name = Split-Path -Leaf $path
    $wasdkArgument = if ($version) { " --wasdk $version" } else { '' }

    # %~dp0 keeps every path relative to the bundle, so it runs from any folder, and
    # REPROSTUDIO_CACHE points at the cache staged beside it - no download, no network.
    $body = @"
@echo off
rem Runs a repro against $what.
rem   $name [file.cs] [options]
setlocal
set "REPROSTUDIO_CACHE=%~dp0cache"
"%~dp0ReproStudio.exe" %* --sdk match$wasdkArgument$extra
"@
    Set-Content -Path $path -Value $body -Encoding ascii
}

Write-Host "Building $Configuration $Platform..." -ForegroundColor Cyan

# dotnet build, not dotnet publish: publish drops ReproStudio.Runner.pri, and without it the
# runner cannot resolve ms-appx:///Microsoft.UI.Xaml/Themes/themeresources.xaml and crashes.
& dotnet build $solution @buildArgs
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

$cliOut = Get-OutputDirectory $cliProject
$runnerOut = Get-OutputDirectory $runnerProject

foreach ($required in @(
        (Join-Path $cliOut 'ReproStudio.exe')
        (Join-Path $runnerOut 'ReproStudio.Runner.exe')
        # Proof both halves really are self-contained. Without these the bundle would
        # need a matching .NET runtime installed on the target machine.
        (Join-Path $cliOut 'System.Private.CoreLib.dll')
        (Join-Path $runnerOut 'System.Private.CoreLib.dll')
        # See the dotnet build comment above.
        (Join-Path $runnerOut 'ReproStudio.Runner.pri')
        # Needed for "// packaged: yes"; easy to lose, and it only fails at launch time.
        (Join-Path $cliOut 'RunnerIdentity\Package.appxmanifest')
        (Join-Path $repoRoot 'samples\hello.cs')
    )) {
    if (-not (Test-Path $required)) { throw "Build output is missing $required." }
}

# A resources.pri in the runner output shadows ReproStudio.Runner.pri and makes every
# launch die on themeresources.xaml. The build deletes it, but output is not cleaned between
# builds and MSIX tooling has written one there before, so refuse to ship one.
$strayPri = Join-Path $runnerOut 'resources.pri'
if (Test-Path $strayPri) {
    throw "Stale $strayPri would break the runner at startup. Delete it and rebuild."
}

$sourceRoot = $cliOut.TrimEnd('\')
$stageRoot = [System.IO.Path]::GetFullPath($stage).TrimEnd('\')
if ($sourceRoot.Equals($stageRoot, [StringComparison]::OrdinalIgnoreCase) -or
    $stageRoot.StartsWith($sourceRoot + '\', [StringComparison]::OrdinalIgnoreCase) -or
    $sourceRoot.StartsWith($stageRoot + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The distribution folder must not overlap the build output. Choose a different -OutputRoot.'
}
Write-Host "Staging $stage..." -ForegroundColor Cyan

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
$contentFolders = @('samples', 'probes', 'investigations', 'docs')
$excludeDirectories = @('payload') + $contentFolders | ForEach-Object { Join-Path $cliOut $_ }
Copy-Tree $cliOut $stage -ExcludeDirectories $excludeDirectories
Set-Content -LiteralPath $packageMarker -Value 'Created by pack.ps1. This directory may be replaced by a later pack.' -Encoding ascii

# Build-output repros and docs can be stale. Ship current source files.
foreach ($folder in $contentFolders) {
    $source = Join-Path $repoRoot $folder
    if (Test-Path -LiteralPath $source -PathType Container) {
        Copy-Tree $source (Join-Path $stage $folder)
    }
}

foreach ($file in @('README.md', 'LICENSE')) {
    Copy-Item -LiteralPath (Join-Path $repoRoot $file) -Destination (Join-Path $stage $file) -Force
}

# An empty drop folder, always. ReproStudio.exe looks for "payload" next to itself,
# so shipping the folder pre-made turns "test a private build on this machine" into
# copying a DLL in - nothing to read, nothing to configure. The README is what the
# person who unzips this actually finds, so it has to stand on its own. .txt is
# ignored when the payload is read, so this file never counts as content.
$payloadDir = Join-Path $stage 'payload'
New-Item -ItemType Directory -Path $payloadDir -Force | Out-Null
Set-Content -Path (Join-Path $payloadDir 'README.txt') -Encoding ascii -Value @'
Drop files here to test a private build.

Anything in this folder is copied over the Windows App SDK runtime, after the
version is laid down, so a file here beats the stock file of the same name.
The usual case is one DLL:

    payload\Microsoft.ui.xaml.dll

Then run a repro as normal:

    ReproStudio.exe

The console prints which files it picked up. Subfolders work too and keep their
relative paths, so payload\Microsoft.UI.Xaml\ overlays the themes directory.

To run stock while files are sitting here, pass --payload none:

    ReproStudio.exe --payload none

Always take a stock reading before you trust a payload reading. If the harness
was broken, both readings are worthless, and only the stock one tells you that.

Nothing here is validated. A binary that does not load makes the runner fail to
start, and it will say so. .txt and .md files (like this one) are ignored.
'@


# --- optional: a local WinUI build, and a cache that makes the bundle run offline ---

$stagedWinUi = $null
$stagedWinUiFull = $null
if ($LocalWinUi) {
    $winuiDir = Join-Path $stage 'local-winui'
    New-Item -ItemType Directory -Path $winuiDir -Force | Out-Null
    Copy-Item -LiteralPath $LocalWinUi -Destination $winuiDir -Force
    # Relative, because the bundle gets copied somewhere else and an absolute path
    # baked into run-fixed.cmd would point at this machine.
    $stagedWinUi = 'local-winui\' + (Split-Path -Leaf $LocalWinUi)
    $stagedWinUiFull = Join-Path $winuiDir (Split-Path -Leaf $LocalWinUi)
    Write-Host "  local WinUI: $stagedWinUi" -ForegroundColor DarkGray
}

if ($Preprovision -or $LocalWinUi) {
    $cacheDir = Join-Path $stage 'cache'
    $stagedExe = Join-Path $stage 'ReproStudio.exe'
    # Any repro will do: provisioning only depends on the version, not the content.
    $seed = Join-Path $stage 'samples\hello.cs'
    if (-not (Test-Path $seed)) { throw "Cannot pre-provision: $seed is missing." }

    $versions = if ($Preprovision) { $Preprovision } else { @('') }
    foreach ($version in $versions) {
        # An explicit WASDK baseline gets both stock and private variants. With only
        # a local package, let its metadata choose the stack rather than guessing one.
        # Absolute path here: a relative --winui resolves against the repro file, not
        # the working directory, and the seed repro lives one folder down in samples\.
        $variants = New-Object System.Collections.ArrayList
        if ($version) { $null = $variants.Add(@()) }
        if ($stagedWinUiFull) { $null = $variants.Add(@('--winui', $stagedWinUiFull)) }

        foreach ($variant in $variants) {
            $label = if (-not $version) { 'local WinUI and its declared dependencies' }
                elseif ($variant.Count -gt 0) { "$version + local WinUI" }
                else { $version }
            Write-Host "  Pre-provisioning $label..." -ForegroundColor DarkGray

            $runArgs = @($seed, '--sdk', 'match', '--payload', 'none', '--provision-only') + $variant
            if ($version) { $runArgs += @('--wasdk', $version) }
            # REPROSTUDIO_CACHE only for this child process, so packing never disturbs
            # the packer's own cache.
            $previous = $env:REPROSTUDIO_CACHE
            $env:REPROSTUDIO_CACHE = $cacheDir
            try { & $stagedExe @runArgs | ForEach-Object { Write-Host "    $_" -ForegroundColor DarkGray } }
            finally { $env:REPROSTUDIO_CACHE = $previous }

            if ($LASTEXITCODE -ne 0) { throw "Pre-provisioning $label failed." }
        }
    }

    # nupkgs\ is the download staging area and local-winui\ holds unpacked overrides.
    # Both are inputs that have already been consumed; versions\ is the payload.
    foreach ($intermediate in @('nupkgs', 'local-winui')) {
        $path = Join-Path $cacheDir $intermediate
        if (Test-Path $path) { Remove-Item $path -Recurse -Force }
    }

    Write-Host ("  cache: " + (Measure-Tree $cacheDir)) -ForegroundColor DarkGray

    # --payload none matters here. Without it, a DLL dropped into payload\ would be
    # picked up by the stock launcher too, and the "stock" half of the comparison
    # would quietly be the private build. A stock reading that is not stock is worse
    # than no reading, because nothing about it looks wrong.
    $launcherVersion = if ($Preprovision) { $Preprovision[0] } else { '' }
    if ($Preprovision) {
        Write-CmdLauncher (Join-Path $stage 'run-stock.cmd') $launcherVersion `
            ' --payload none' ('stock Windows App SDK ' + $launcherVersion)
    }

    if ($stagedWinUi) {
        Write-CmdLauncher (Join-Path $stage 'run-fixed.cmd') $launcherVersion `
            " --winui `"%~dp0$stagedWinUi`" --payload none" 'the local WinUI build'
    }

    # Runs whatever is in payload\, on top of the same pinned version, so a dropped
    # DLL is directly comparable with run-stock.cmd.
    if ($Preprovision) {
        Write-CmdLauncher (Join-Path $stage 'run-payload.cmd') $launcherVersion `
            " --payload `"%~dp0payload`"" 'the files in payload\'
    }
}

# The bundle root is ~200 loose DLLs. Leave a note so whoever unzips it on a test
# machine isn't left guessing which file to run. An offline bundle is a different
# thing to explain than a plain one, so the variable parts are built up first.
if ($Preprovision -or $LocalWinUi) {
    $runLines = if (-not $Preprovision) {
        @('    run-fixed.cmd     <- local WinUI package and its declared dependencies')
    } else { @(
        '    run-stock.cmd     <- stock Windows App SDK ' + $Preprovision[0]
        '    run-payload.cmd   <- the same, plus whatever is in payload\'
    ) }
    if ($stagedWinUi -and $Preprovision) {
        $runLines = @(
            '    run-stock.cmd     <- stock Windows App SDK ' + $Preprovision[0]
            '    run-fixed.cmd     <- the same, with the local WinUI build'
            '    run-payload.cmd   <- the same, plus whatever is in payload\'
        )
    }

    $howToRun = ($runLines -join "`n") + @"


Use those rather than ReproStudio.exe directly. They point the cache at the copy
of it in this folder, which is what lets this run with no internet.
"@

    $needs = if ($Preprovision) { @"
  - Nothing else. Windows App SDK $($Preprovision -join ', ') is already unpacked in
    cache\, so there is nothing to download.
"@
    } else { @'
  - Nothing else. The local WinUI package, its managed APIs, and its runtime
    dependencies are already prepared in cache\. There is nothing to download.
  - For package-only runs, omit any "// wasdk:" header from your repro. That
    header selects an additional SDK/runtime graph that is not cached here.
'@
    }

    $cacheNote = @'
This bundle carries its own cache\ folder. The run-*.cmd files point at it, so
the prepared runtime does not need package downloads. Requests and logs still
use the target user's temporary directory.
'@
}
else {
    $howToRun = '    ReproStudio.exe'

    $needs = @'
  - Internet. Windows App SDK versions are downloaded from NuGet the first time
    you ask for one, then cached.
'@

    $cacheNote = @'
Downloads and provisioned runners go to %LOCALAPPDATA%\winui-repro-app.
Set REPROSTUDIO_CACHE to put them somewhere else.
'@
}

$readme = @"
ReproStudio - portable build

Run a repro:

$howToRun

With no file argument, it opens the bundled samples\hello.cs. Pass a .cs path
to run your own repro. Every save refreshes the preview. Ctrl+C stops it.
Look for "Edit and save" at the bottom of the console output for the full file path.
Try samples\full-header.cs for launch/display options and samples\cswin32.cs
for generated Win32 bindings.

Add --headless --no-watch to the command above to capture ReproStudio.png in
your working directory and stop the hidden Runner. The console names the capture
backend and reports any lower-fidelity XAML fallback.
See docs\guide.md for the full guide and capture limits.

Loose native payloads:

    run-fixed.cmd (when present) pins the package and deliberately ignores payload\.
    For loose-file experiments, use run-payload.cmd if present, or pass
    --payload to ReproStudio.exe with an explicit runtime selection.
    A changed payload needs a separately provisioned cache entry. Prepare it
    while online before copying it to an offline machine. See payload\README.txt.

If something doesn't work, start here:

    ReproStudio.exe --doctor

All options:

    ReproStudio.exe --help

Available Windows App SDK versions (requires access to your NuGet feeds):

    Press V in the watching console without stopping the preview, or run:
    ReproStudio.exe --list

Set the repro file's "// wasdk:" header to choose a version. A --wasdk argument
overrides it. Offline launchers pin matched APIs; launchers built with an explicit
-Preprovision baseline also pin that WASDK version.

What you need on this machine:

  - Windows 10 1809 (build 17763) or newer.
$needs
  - Developer Mode, but ONLY for repros using "// packaged: yes".
    Settings > Privacy & security > For developers.

You do NOT need a dev SDK, .NET, or the Windows App SDK runtime installed.

$cacheNote
Careful: a repro file's C# is compiled and run for real, with no sandbox. Only
run repros you trust.
"@
Set-Content -Path (Join-Path $stage 'READ-ME-FIRST.txt') -Value $readme -Encoding utf8

Write-Host ("  " + (Measure-Tree $stage)) -ForegroundColor DarkGray

if (-not $NoZip) {
    Write-Host "Zipping $zip..." -ForegroundColor Cyan
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $stage, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $true)
    Write-Host ('  {0:N0} MB' -f ((Get-Item $zip).Length / 1MB)) -ForegroundColor DarkGray
}

Write-Host 'Done.' -ForegroundColor Green
if ($stagedWinUi) {
    Write-Host '  Copy the folder to the target machine, then:' -ForegroundColor DarkGray
    if ($Preprovision) {
        Write-Host '    run-stock.cmd   (stock)' -ForegroundColor DarkGray
    }
    Write-Host '    run-fixed.cmd   (local WinUI build)' -ForegroundColor DarkGray
}
elseif ($Preprovision) {
    Write-Host '  Copy the folder to the target machine, then: run-stock.cmd' -ForegroundColor DarkGray
}
else {
    Write-Host '  Unzip on the target machine, then: ReproStudio.exe' -ForegroundColor DarkGray
}
if ($stagedWinUi) {
    Write-Host '  run-fixed.cmd uses the bundled package and ignores loose payload files.' -ForegroundColor DarkGray
} else {
    Write-Host '  To test a private build there, drop the DLL into payload\.' -ForegroundColor DarkGray
}
