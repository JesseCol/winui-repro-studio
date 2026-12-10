<#
.SYNOPSIS
    Builds and smoke-tests ReproStudio, including a portable folder.
.DESCRIPTION
    Run from a working Windows desktop with the .NET 10 SDK:
        .\tools\smoke.ps1

    Uses Windows PowerShell 5.1 or newer; installs no tools. The first cold
    runtime provision needs network access to NuGet. Headless still needs a
    working graphical session. Blank images and capture timeouts are failures.

    Each invocation owns a fresh out\smoke-<guid> folder, build output, runtime
    cache, and TEMP/TMP. It never clears your cache or changes registrations.
    Builds share the usual SDK/NuGet package cache and project intermediates:
    do not run another build or pack command at the same time.

    Logs and images stay on failure. Successful runs remove their workspace
    unless -KeepArtifacts is supplied (one workspace, potentially several GB).
.PARAMETER WasdkVersion
    Exact runtime version to test. Defaults to the Runner project's WasdkVersion.
.PARAMETER SkipPackaging
    Skip the second build, portable-folder checks, and staged-app run.
.PARAMETER ReloadCount
    Number of alternating real scene edits in the same headless Runner (default 6).
    A final comment-only save also checks that unchanged pixels remain capturable.
.PARAMETER RequireWgc
    Fail if any successful screenshot uses RenderTargetBitmap or reports a capture
    warning. Use on a supported rendering desktop to catch WGC regressions rather
    than allowing the documented XAML-only fallback to satisfy the pixel checks.
.PARAMETER CaseFilter
    Run case names matching this regular expression. The fresh-build case always
    runs to initialize the isolated app and runtime selection.
.EXAMPLE
    .\tools\smoke.ps1 -Configuration Debug -SkipPackaging
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'x86', 'ARM64')]
    [string] $Platform = 'x64',
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Debug',
    [string] $WasdkVersion,
    [ValidateRange(1, 100)]
    [int] $ReloadCount = 6,
    [switch] $RequireWgc,
    [switch] $SkipPackaging,
    [switch] $KeepArtifacts,
    [string] $CaseFilter
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path -Parent $PSScriptRoot
$workspace = Join-Path $repo ('out\smoke-' + [guid]::NewGuid().ToString('N'))
$bundle = Join-Path $workspace 'build\'
$project = Join-Path $repo 'ReproStudio.csproj'
$runnerProject = Join-Path $repo 'src\ReproStudio.Runner\ReproStudio.Runner.csproj'
$roots = New-Object System.Collections.ArrayList
$failures = New-Object System.Collections.ArrayList
$passed = 0
$savedEnvironment = @{}
$environmentNames = @('TEMP', 'TMP', 'REPROSTUDIO_CACHE', 'BundleRoot',
    'MSBUILDDISABLENODEREUSE', 'DOTNET_CLI_USE_MSBUILD_SERVER', 'UseSharedCompilation')

function Assert([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw $Message }
}

function Quote-Argument([string] $Value) {
    # Start-Process joins ArgumentList on .NET Framework. Apply Windows CRT
    # quoting ourselves, including quotes and a trailing backslash inside quotes.
    return '"' + [regex]::Replace(
        [regex]::Replace($Value, '(\\*)"', '$1$1\"'), '(\\+)$', '$1$1') + '"'
}

function Start-Logged([string] $Name, [string] $Exe, [string[]] $Arguments,
    [string] $Cache = (Join-Path $workspace 'cache')) {
    $directory = Join-Path $workspace $Name
    $temp = Join-Path $directory 'temp'
    New-Item -ItemType Directory -Path $temp -Force | Out-Null
    $env:TEMP = $temp
    $env:TMP = $temp
    $env:REPROSTUDIO_CACHE = $Cache
    $stdout = Join-Path $directory 'stdout.log'
    $stderr = Join-Path $directory 'stderr.log'
    $commandLine = ($Arguments | ForEach-Object { Quote-Argument $_ }) -join ' '
    Set-Content -LiteralPath (Join-Path $directory 'command.txt') -Encoding UTF8 `
        -Value "$Exe $commandLine"
    # File redirection, not ReadToEnd: GUI children may inherit stdout and keep
    # a pipe open after the CLI exits. All process waits below are bounded.
    $process = Start-Process -FilePath $Exe -ArgumentList $commandLine `
        -WorkingDirectory $repo -RedirectStandardOutput $stdout `
        -RedirectStandardError $stderr -WindowStyle Hidden -PassThru
    # Keep the handle: Windows PowerShell otherwise loses ExitCode on fast exits.
    $null = $process.Handle
    $null = $roots.Add($process)
    return [pscustomobject]@{
        Process = $process; Directory = $directory; Temp = $temp
        Stdout = $stdout; Stderr = $stderr
    }
}

function Read-Log($Run) {
    return ((Get-Content -LiteralPath $Run.Stdout -Raw) + "`n" +
        (Get-Content -LiteralPath $Run.Stderr -Raw))
}

function Wait-Exit($Run, [int] $Expected = 0, [int] $Seconds = 300) {
    Assert ($Run.Process.WaitForExit($Seconds * 1000)) `
        "Timed out after ${Seconds}s. See $($Run.Directory). Headless requires a working graphical session."
    $Run.Process.Refresh()
    Assert ($Run.Process.ExitCode -eq $Expected) `
        "Expected exit $Expected, got $($Run.Process.ExitCode). See $($Run.Directory)."
}

function Get-PrivateProcesses {
    return @(Get-CimInstance Win32_Process -OperationTimeoutSec 10 | Where-Object {
        $_.ExecutablePath -and $_.ExecutablePath.StartsWith(
            $workspace + '\', [StringComparison]::OrdinalIgnoreCase)
    })
}

function Stop-OwnedProcesses {
    $snapshot = @(Get-CimInstance Win32_Process -OperationTimeoutSec 10)
    $owned = @{}
    foreach ($row in $snapshot) {
        if ($row.ExecutablePath -and $row.ExecutablePath.StartsWith(
            $workspace + '\', [StringComparison]::OrdinalIgnoreCase)) {
            $owned[[int] $row.ProcessId] = $row
        }
    }
    foreach ($root in $roots) {
        if (-not $root.HasExited) {
            foreach ($row in $snapshot | Where-Object { $_.ProcessId -eq $root.Id }) {
                $owned[[int] $row.ProcessId] = $row
            }
        }
        else {
            foreach ($row in $snapshot | Where-Object {
                $_.ParentProcessId -eq $root.Id -and
                $_.CreationDate -ge $root.StartTime -and $_.CreationDate -le $root.ExitTime
            }) {
                $owned[[int] $row.ProcessId] = $row
            }
        }
    }
    do {
        $added = $false
        foreach ($row in $snapshot) {
            $parent = $owned[[int] $row.ParentProcessId]
            if ($parent -and -not $owned.ContainsKey([int] $row.ProcessId) -and
                $row.CreationDate -ge $parent.CreationDate) {
                $owned[[int] $row.ProcessId] = $row
                $added = $true
            }
        }
    } while ($added)

    $errors = @()
    foreach ($row in $owned.Values | Sort-Object CreationDate -Descending) {
        try {
            $current = Get-CimInstance Win32_Process -Filter "ProcessId=$($row.ProcessId)" `
                -OperationTimeoutSec 10
            # A recycled PID is not ours. Never stop by process name.
            if ($current -and $current.CreationDate -eq $row.CreationDate) {
                $process = [Diagnostics.Process]::GetProcessById([int] $row.ProcessId)
                try {
                    if (-not $process.HasExited) { $process.Kill() }
                    Assert ($process.WaitForExit(5000)) "PID $($row.ProcessId) did not stop."
                }
                finally { $process.Dispose() }
            }
        }
        catch [ArgumentException] {
            # GetProcessById raced a normal process exit.
        }
        catch [InvalidOperationException] {
            # Kill raced a normal process exit.
        }
        catch { $errors += "PID $($row.ProcessId): $($_.Exception.Message)" }
    }
    foreach ($root in $roots) { $root.Dispose() }
    $roots.Clear()
    Assert ($errors.Count -eq 0) ("Process cleanup failed: " + ($errors -join '; '))
}

function Run-Case([string] $Name, [scriptblock] $Body) {
    if ($CaseFilter -and $Name -ne 'fresh root dotnet run' -and $Name -notmatch $CaseFilter) {
        return $false
    }
    Write-Host "RUN  $Name"
    $errorText = $null
    try { & $Body }
    catch { $errorText = $_.Exception.Message }
    finally {
        try { Stop-OwnedProcesses }
        catch { $errorText = "$errorText Cleanup: $($_.Exception.Message)" }
    }
    if ($errorText) {
        $null = $failures.Add("${Name}: $errorText")
        Write-Host "FAIL $Name - $errorText" -ForegroundColor Red
        return $false
    }
    $script:passed++
    Write-Host "PASS $Name" -ForegroundColor Green
    return $true
}

function Get-Property([string] $ProjectPath, [string] $Property, [string] $Label) {
    $run = Start-Logged $Label 'dotnet' @('msbuild', $ProjectPath, '-nologo',
        "-p:Configuration=$Configuration", "-p:Platform=$Platform",
        "-p:BundleRoot=$bundle", "-getProperty:$Property")
    Wait-Exit $run -Seconds 60
    $value = (Get-Content -LiteralPath $run.Stdout | Select-Object -Last 1).Trim()
    Assert (-not [string]::IsNullOrWhiteSpace($value)) "MSBuild returned no $Property."
    return $value
}

function Assert-Layout([string] $AppDirectory) {
    foreach ($relative in @('ReproStudio.exe', 'ReproStudio.deps.json',
        'System.Private.CoreLib.dll', 'coreclr.dll', 'hostfxr.dll',
        'RunnerIdentity\Package.appxmanifest', 'samples\hello.cs',
        'runner-base\ReproStudio.Runner.exe', 'runner-base\ReproStudio.Runner.deps.json',
        'runner-base\System.Private.CoreLib.dll', 'runner-base\coreclr.dll',
        'runner-base\ReproStudio.Runner.pri', 'runner-base\Microsoft.ui.xaml.dll',
        'runner-base\Microsoft.Windows.CsWin32.dll', 'runner-base\CsWin32\Windows.Win32.winmd')) {
        Assert (Test-Path -LiteralPath (Join-Path $AppDirectory $relative) -PathType Leaf) `
            "Missing build/package asset: $relative"
    }
    Assert (-not (Test-Path -LiteralPath (Join-Path $AppDirectory 'runner-base\resources.pri'))) `
        'A resources.pri would shadow ReproStudio.Runner.pri.'
    $wasdk = @(Get-ChildItem -LiteralPath $AppDirectory -File | Where-Object {
        $_.Name -match '^(Microsoft\.(UI\.|WinUI|WindowsApp|Windows\.App)|MRM\.dll)'
    })
    Assert ($wasdk.Count -eq 0) ("WASDK assets leaked into the CLI root: " +
        (($wasdk | ForEach-Object { $_.Name }) -join ', '))
    $dependencies = Get-Content -LiteralPath (Join-Path $AppDirectory 'ReproStudio.deps.json') -Raw |
        ConvertFrom-Json
    $leaked = @($dependencies.libraries.PSObject.Properties.Name | Where-Object {
        $_ -match '^(Microsoft\.WindowsAppSDK(?:[./])|Microsoft\.WinUI/|ReproStudio\.Runner/)'
    })
    Assert ($leaked.Count -eq 0) ("Runner/WASDK dependencies leaked into the host: " + ($leaked -join ', '))
}

function Read-IpcJson([string] $Path) {
    $stream = [IO.FileStream]::new($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read,
        [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
    $reader = [IO.StreamReader]::new($stream)
    try { return $reader.ReadToEnd() | ConvertFrom-Json }
    finally { $reader.Dispose() }
}

function Get-Result($Run, [string] $PreviousId = '') {
    $ipc = Join-Path $Run.Temp 'winui-repro-app'
    if (-not (Test-Path -LiteralPath $ipc)) { return $null }
    foreach ($directory in Get-ChildItem -LiteralPath $ipc -Directory -Filter 'runner-*') {
        $requestPath = Join-Path $directory.FullName 'request.json'
        $resultPath = Join-Path $directory.FullName 'request.result.json'
        if ((Test-Path -LiteralPath $requestPath) -and (Test-Path -LiteralPath $resultPath)) {
            try {
                $request = Read-IpcJson $requestPath
                $result = Read-IpcJson $resultPath
            }
            catch [IO.IOException] { continue } # Atomic replacement can race a read.
            if ($result.requestId -eq $request.requestId -and $result.requestId -ne $PreviousId) {
                Assert ([guid] $result.requestId -ne [guid]::Empty) 'Missing request correlation ID.'
                return [pscustomobject]@{ Request = $request; Result = $result; Path = $resultPath }
            }
        }
    }
    return $null
}

function Wait-Result($Run, [string] $PreviousId = '', [int] $Seconds = 300) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $match = Get-Result $Run $PreviousId
        if ($match) { return $match }
        Assert (-not $Run.Process.HasExited) "CLI exited before a matching result. See $($Run.Directory)."
        Start-Sleep -Milliseconds 250
    } while ($clock.Elapsed.TotalSeconds -lt $Seconds)
    throw "No fresh result after ${Seconds}s. Check the graphical session and $($Run.Directory)."
}

function Assert-Capture($Match, [string] $Png) {
    $result = $Match.Result
    Assert ($Match.Request.sdk -eq $WasdkVersion) 'Stock SDK/API selection must use the selected SDK version.'
    Assert ($Match.Request.pair.sdk -eq $WasdkVersion -and
        $Match.Request.pair.nativeWasdkVersion -eq $Match.Request.wasdkVersion) `
        'Request must carry the provisioned API/native pair, not only a runtime label.'
    Assert ($Match.Request.pair.runtimeIdentifier -eq ('win-' + $Platform.ToLowerInvariant())) `
        'Provisioned SDK/native RID must match the bundle architecture.'
    Assert ($Match.Request.pair.winUiSha256 -match '^[0-9a-f]{64}$') `
        'SDK/API metadata must identify actual managed WinUI content.'
    Assert $result.renderSucceeded "Render failed: $($result.renderError)"
    if ($result.schemaVersion -ge 2) {
        Assert $result.executionSucceeded "Execution failed: $($result.executionError)"
    }
    Assert (-not $result.captureError) "Capture failed: $($result.captureError)"
    Assert ($result.screenshotPath -eq $Png) "Wrong screenshot path in $($Match.Path)."
    Assert ($result.captureMethod -in @('Windows.Graphics.Capture', 'RenderTargetBitmap')) `
        "Unknown capture backend in $($Match.Path)."
    if ($RequireWgc) {
        Assert ($result.captureMethod -eq 'Windows.Graphics.Capture' -and
            [string]::IsNullOrEmpty($result.captureWarning)) `
            "WGC required, got $($result.captureMethod): $($result.captureWarning)"
    }
    if ($result.captureMethod -eq 'RenderTargetBitmap') {
        Assert (-not [string]::IsNullOrWhiteSpace($result.captureWarning)) `
            'RenderTargetBitmap must report why WGC was unavailable.'
    }
}

function Assert-Png([string] $Path, [string] $Marker = '') {
    Assert (Test-Path -LiteralPath $Path -PathType Leaf) "PNG missing: $Path"
    $bytes = [IO.File]::ReadAllBytes($Path)
    Assert ($bytes.Length -gt 24 -and
        [BitConverter]::ToString($bytes, 0, 8) -eq '89-50-4E-47-0D-0A-1A-0A') "Invalid PNG: $Path"
    $bitmap = New-Object Drawing.Bitmap $Path
    try {
        Assert ($bitmap.Width -ge 100 -and $bitmap.Height -ge 100) `
            "Unexpected PNG dimensions: $($bitmap.Width)x$($bitmap.Height)."
        $colors = @{}
        $hits = 0
        $samples = 0
        $expected = if ($Marker) { [Drawing.ColorTranslator]::FromHtml($Marker) } else { $null }
        # Sample the full image: capture may include chrome, and DPI varies.
        $step = [Math]::Max(1, [int] ([Math]::Min($bitmap.Width, $bitmap.Height) / 100))
        for ($y = 0; $y -lt $bitmap.Height; $y += $step) {
            for ($x = 0; $x -lt $bitmap.Width; $x += $step) {
                $color = $bitmap.GetPixel($x, $y)
                $colors[$color.ToArgb()] = $true
                $samples++
                if ($expected -and $color.A -ge 250 -and
                    [Math]::Abs([int] $color.R - $expected.R) -le 5 -and
                    [Math]::Abs([int] $color.G - $expected.G) -le 5 -and
                    [Math]::Abs([int] $color.B - $expected.B) -le 5) { $hits++ }
            }
        }
        Assert ($colors.Count -ge 8) "Blank/unrendered PNG: $Path. Check the graphical session."
        if ($Marker) {
            Assert ($hits -gt $samples * 0.03) `
                "Expected $Marker marker missing ($hits/$samples pixels): $Path. Capture may be stale or the session is not rendering."
        }
    }
    finally { $bitmap.Dispose() }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Write-Fixture([string] $Path, [string] $Color, [string] $Text, [switch] $Invalid) {
    $setup = if ($Invalid) { 'SmokeMissingType value = null;' } else { 'Log("Smoke fixture loaded.");' }
    $source = @"
// repro: Smoke fixture
// winappsdk: $WasdkVersion
// packaged: no
class Repro
{
    const string Xaml = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              Width="400" Height="260" Background="$Color">
            <TextBlock Text="$Text" Foreground="White" FontSize="28"
                       HorizontalAlignment="Center" VerticalAlignment="Center" />
        </Grid>
        """;
    static void Setup(FrameworkElement root) { $setup }
}
"@
    [IO.File]::WriteAllText($Path, $source)
}

function Write-ProbeFixture(
    [string] $Path,
    [ValidateSet('Success', 'Failure', 'InvalidContract', 'InvalidParameters', 'Timeout',
        'CollectedFailure', 'MalformedResult', 'Crash', 'ObservationOnly')]
    [string] $Mode = 'Success') {
    $probe = switch ($Mode) {
        'Success' {
@'
    static async Task ProbeAsync(FrameworkElement root, Window window, CancellationToken cancellationToken)
    {
        if (!root.IsLoaded || root.XamlRoot is null)
            throw new InvalidOperationException("Probe started before the root was ready.");
        if (!window.DispatcherQueue.HasThreadAccess)
            throw new InvalidOperationException("Probe did not start on the UI thread.");
        if (window.Title != "Probe fixture setup")
            throw new InvalidOperationException("Probe received a different Window from Setup.");
        await Task.Delay(100, cancellationToken);
        if (!window.DispatcherQueue.HasThreadAccess)
            throw new InvalidOperationException("Probe did not resume on the UI thread.");
        ((Grid)root).Background = new SolidColorBrush(
            Microsoft.UI.ColorHelper.FromArgb(255, 34, 102, 204));
        Log("""@result {"case":"layout","step":"ready","passed":true,"observations":{"ready":true}}""");
        Log("Probe fixture completed.");
    }
'@
        }
        'Failure' {
@'
    static async Task ProbeAsync(FrameworkElement root, Window window, CancellationToken cancellationToken)
    {
        await Task.Yield();
        Log("""@result {"case":"before-failure","passed":true,"observations":{"recorded":true}}""");
        throw new InvalidOperationException("Expected probe failure.");
    }
'@
        }
        'InvalidContract' {
@'
    static Task<bool> ProbeAsync(FrameworkElement root, Window window, CancellationToken cancellationToken) =>
        Task.FromResult(true);
'@
        }
        'InvalidParameters' {
@'
    static Task ProbeAsync(FrameworkElement root, CancellationToken cancellationToken) =>
        Task.CompletedTask;
'@
        }
        'Timeout' {
@'
    static async Task ProbeAsync(FrameworkElement root, Window window, CancellationToken cancellationToken)
    {
        Log("""@result {"case":"before-timeout","passed":true,"observations":{"recorded":true}}""");
        await Task.Delay(Timeout.InfiniteTimeSpan, CancellationToken.None);
    }
'@
        }
        'CollectedFailure' {
@'
    static async Task ProbeAsync(FrameworkElement root, Window window, CancellationToken cancellationToken)
    {
        Log("""@result {"case":"collected","step":"first","passed":false,"details":"Expected collected failure."}""");
        await Task.Yield();
        await Task.Run(() => Log("""@result {"case":"collected","step":"later","passed":true,"observations":{"continued":true}}"""), cancellationToken);
    }
'@
        }
        'MalformedResult' {
@'
    static Task ProbeAsync(FrameworkElement root, Window window, CancellationToken cancellationToken)
    {
        try { Log("""@result {"case":"malformed","pass":true}"""); }
        catch (FormatException) { Log("Caught malformed report; execution must still fail."); }
        return Task.CompletedTask;
    }
'@
        }
        'Crash' {
@'
    static Task ProbeAsync(FrameworkElement root, Window window, CancellationToken cancellationToken)
    {
        Log("""@result {"case":"before-crash","passed":true,"observations":{"recorded":true}}""");
        Environment.Exit(17);
        return Task.CompletedTask;
    }
'@
        }
        'ObservationOnly' {
@'
    static Task ProbeAsync(FrameworkElement root, Window window, CancellationToken cancellationToken)
    {
        Log("""@result {"case":"geometry","observations":{"dimensions":[800,600],"state":{"visible":true}}}""");
        return Task.CompletedTask;
    }
'@
        }
    }

    $source = @"
// repro: Probe fixture
// winappsdk: $WasdkVersion
// packaged: no
class Repro
{
    const string Xaml = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              Width="400" Height="260" Background="#CC2244">
            <TextBlock Text="Probe" Foreground="White" FontSize="28"
                       HorizontalAlignment="Center" VerticalAlignment="Center" />
        </Grid>
        """;

    static void Setup(FrameworkElement root, Window window)
    {
        if (root.IsLoaded)
            throw new InvalidOperationException("Setup ran after the root was attached.");
        window.Title = "Probe fixture setup";
    }

$probe
}
"@
    [IO.File]::WriteAllText($Path, $source)
}

function Assert-NoRunner {
    $left = @(Get-PrivateProcesses | Where-Object {
        [IO.Path]::GetFileName($_.ExecutablePath) -eq 'ReproStudio.Runner.exe'
    })
    Assert ($left.Count -eq 0) ("Headless one-shot leaked Runner PID(s): " +
        (($left | ForEach-Object { $_.ProcessId }) -join ', '))
}

function Read-ProbeReport([string] $Path) {
    Assert (Test-Path -LiteralPath $Path) "Missing probe report: $Path"
    $stream = New-Object IO.FileStream($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read,
        ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    $reader = New-Object IO.StreamReader($stream)
    try { $text = $reader.ReadToEnd() }
    finally { $reader.Dispose() }
    $lastNewline = $text.LastIndexOf("`n", [StringComparison]::Ordinal)
    if ($lastNewline -lt 0) { return @() }
    # An active writer can still be writing its final line.
    return @($text.Substring(0, $lastNewline).Split("`n") | ForEach-Object {
        Assert (-not [string]::IsNullOrWhiteSpace($_)) 'JSONL contains an empty record.'
        $_ | ConvertFrom-Json
    })
}

function Wait-ProbeEvents([string] $Path, [scriptblock] $Ready, [int] $Seconds = 15) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        if (Test-Path -LiteralPath $Path) {
            $events = @(Read-ProbeReport $Path)
            if (& $Ready $events) { return $events }
        }
        Start-Sleep -Milliseconds 100
    } while ($watch.Elapsed.TotalSeconds -lt $Seconds)
    throw "Probe journal did not reach the expected state: $Path"
}

function Assert-ProbeReport([string] $Path, [string] $Status,
    [int] $Checks, [int] $FailedChecks, [bool] $Completed = $true) {
    $events = Read-ProbeReport $Path
    $starts = @($events | Where-Object { $_.type -eq 'start' })
    $ends = @($events | Where-Object { $_.type -eq 'complete' })
    Assert ($starts.Count -eq 1 -and $ends.Count -eq 1) 'Expected one start and one terminal report.'
    $end = $ends[0]
    Assert ($end.requestId -eq $starts[0].requestId -and $end.status -eq $Status `
        -and $end.completed -eq $Completed -and $end.executionSucceeded -eq ($Status -eq 'passed')) `
        "Wrong report completion: $($end | ConvertTo-Json -Depth 20 -Compress)"
    Assert ($end.summary.checkCount -eq $Checks -and $end.summary.failedCheckCount -eq $FailedChecks) `
        'Report summary did not retain the recorded check counts.'
    foreach ($record in $events) {
        Assert ($record.requestId -eq $starts[0].requestId) 'A record lost its request correlation.'
    }
    $runtime = @($events | Where-Object { $_.type -eq 'runtime' })
    Assert ($runtime.Count -eq 1 -and $runtime[0].osVersion -and $runtime[0].architecture `
        -and $runtime[0].nativeVersions.'Microsoft.ui.xaml.dll') `
        'Report is missing actual loaded WinUI, OS, or architecture metadata.'
    return $events
}

function Run-OneShot([string] $Name, [string] $Exe, [string[]] $Extra = @(),
    [string] $Cache = (Join-Path $workspace 'cache'), [string] $Marker = '') {
    $png = Join-Path $workspace "$Name capture.png"
    Assert (-not (Test-Path -LiteralPath $png)) "PNG already exists before launch: $png"
    $run = Start-Logged $Name $Exe ($Extra + $stock + @('--no-watch', '--screenshot', $png)) $Cache
    Wait-Exit $run
    $match = Get-Result $run
    Assert ($null -ne $match) "No matching request/result pair in $($run.Temp)."
    Assert-Capture $match $png
    $null = Assert-Png $png $Marker
    Assert ((Read-Log $run).Contains($match.Result.captureMethod)) 'CLI did not report the capture backend.'
    Assert-NoRunner
    return $run
}

try {
    New-Item -ItemType Directory -Path $workspace -Force | Out-Null
    foreach ($name in $environmentNames) {
        $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    }
    $env:BundleRoot = $bundle
    $env:MSBUILDDISABLENODEREUSE = '1'
    $env:DOTNET_CLI_USE_MSBUILD_SERVER = '0'
    $env:UseSharedCompilation = 'false'
    Write-Host "Smoke workspace: $workspace"

    $built = Run-Case 'fresh root dotnet run' {
        Assert (Test-Path -LiteralPath $project) "Root entry project missing: $project"
        Add-Type -AssemblyName System.Drawing
        $sdk = Start-Logged 'sdk' 'dotnet' @('--version')
        Wait-Exit $sdk -Seconds 30
        Assert ((Get-Content -LiteralPath $sdk.Stdout -Raw).Trim() -match '^10\.') '.NET SDK 10 is required.'
        $build = Start-Logged 'build' 'dotnet' @('run', '--no-launch-profile',
            '--disable-build-servers', '-v:quiet', '-c', $Configuration,
            "-p:Platform=$Platform", "-p:BundleRoot=$bundle", '-p:UseSharedCompilation=false',
            '--', '--help')
        Wait-Exit $build -Seconds 900
        Assert ((Read-Log $build) -match 'REPROSTUDIO_CACHE') 'Fresh dotnet run did not launch the host.'
        $script:appDirectory = Get-Property $project 'OutDir' 'host-output'
        $runnerDirectory = Get-Property $runnerProject 'OutDir' 'runner-output'
        Assert ([IO.Path]::GetFullPath($appDirectory).StartsWith(
            $workspace + '\', [StringComparison]::OrdinalIgnoreCase)) 'Build output escaped the private workspace.'
        Assert ([IO.Path]::GetFullPath($runnerDirectory).TrimEnd('\') -eq
            (Join-Path $appDirectory 'runner-base')) 'Runner output is not beside the host.'
        Assert-Layout $appDirectory
        if (-not $WasdkVersion) {
            $script:WasdkVersion = Get-Property $runnerProject 'WasdkVersion' 'runtime-version'
        }
        Assert ($WasdkVersion -match '^\d+\.\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?$') `
            '-WasdkVersion must be an exact version, not a prefix such as 2.2.'
        $script:exe = Join-Path $appDirectory 'ReproStudio.exe'
        $script:stock = @('--winappsdk', $WasdkVersion, '--payload', 'none', '--unpackaged', '--headless')
    }

    if ($built) {
        $null = Run-Case 'root argument forwarding' {
            $runArgs = @('run', '--no-build', '--no-launch-profile', '-c', $Configuration,
                "-p:Platform=$Platform", "-p:BundleRoot=$bundle", '--')
            $help = Start-Logged 'run-help' 'dotnet' ($runArgs + @('--help'))
            Wait-Exit $help -Seconds 60
            Assert ((Read-Log $help) -match 'REPROSTUDIO_CACHE') 'Root run did not forward --help to the CLI.'
            $doctor = Start-Logged 'run-doctor' 'dotnet' ($runArgs + @('--doctor'))
            Wait-Exit $doctor -Seconds 90
            Assert ((Read-Log $doctor).Contains($appDirectory.TrimEnd('\'))) 'Doctor selected another build output.'
            $bad = Start-Logged 'run-unknown-option' 'dotnet' ($runArgs + @('--smoke-unknown-option'))
            Wait-Exit $bad -Expected 2 -Seconds 60
            Assert ((Read-Log $bad) -match 'Unknown option: --smoke-unknown-option') `
                'Unknown host option was not forwarded.'
            $missing = Start-Logged 'run-missing-value' 'dotnet' ($runArgs + @('--wasdk', '--headless'))
            Wait-Exit $missing -Expected 2 -Seconds 60
            Assert ((Read-Log $missing) -match '--wasdk' -and (Read-Log $missing) -match '--help') `
                'Missing option value did not produce a diagnostic and help hint.'
        }

        $null = Run-Case 'default hello headless PNG' {
            $run = Run-OneShot 'default-hello' $exe
            $log = Read-Log $run
            Assert ($log.Contains((Join-Path $appDirectory 'samples\hello.cs'))) `
                'No-file launch did not select the bundled hello.cs.'
            Assert ($log -match '(?m)^== prepare runner ==\r?$' -and $log -notmatch '(?m)^> ') `
                'Section headings still use the selector-like greater-than prefix.'
            Assert ($log -notmatch 'Runner left running') `
                'Headless completion incorrectly claimed that the Runner was left running.'
        }

        $null = Run-Case 'wait for debugger before initialization' {
            $fixture = Join-Path $workspace 'debugger wait.cs'
            $marker = Join-Path $workspace 'debugger launch hook.txt'
            Write-Fixture $fixture '#2266CC' 'Debugger wait'
            $source = [IO.File]::ReadAllText($fixture).Replace('    static void Setup', @"
    static void OnProcessLaunch() { System.IO.File.WriteAllText(@"$marker", "launched"); }
    static void Setup
"@)
            [IO.File]::WriteAllText($fixture, $source)
            foreach ($watch in @($false, $true)) {
                $name = if ($watch) { 'debugger-watch' } else { 'debugger-one-shot' }
                $png = Join-Path $workspace "$name.png"
                $arguments = @($fixture) + $stock + @('--wait-for-debugger', '--timeout', '1',
                    '--screenshot', $png)
                if (-not $watch) { $arguments += '--no-watch' }
                $run = Start-Logged $name $exe $arguments
                $clock = [Diagnostics.Stopwatch]::StartNew()
                do {
                    $log = Read-Log $run
                    $pidMatch = [regex]::Match($log, 'Attach a managed or native debugger to Runner PID (\d+)')
                    if ($pidMatch.Success) { break }
                    Assert (-not $run.Process.HasExited) "CLI exited before printing the attach PID: $log"
                    Start-Sleep -Milliseconds 100
                } while ($clock.Elapsed.TotalSeconds -lt 300)
                Assert $pidMatch.Success "CLI did not print debugger instructions. See $($run.Directory)."
                $runnerId = [int] $pidMatch.Groups[1].Value
                Start-Sleep -Seconds 3
                Assert (-not $run.Process.HasExited) 'Debugger wait exceeded --timeout and stopped the host.'
                $runner = Get-Process -Id $runnerId
                try {
                    Assert (-not $runner.HasExited -and $runnerId -ne $run.Process.Id) `
                        'Printed PID is not a live Runner process.'
                    Assert (-not (Test-Path -LiteralPath $marker)) 'Process-launch hook ran before debugger attachment.'
                    Assert ($null -eq (Get-Result $run) -and -not (Test-Path -LiteralPath $png)) `
                        'Runner rendered before debugger attachment.'
                    Stop-Process -Id $runnerId
                    Assert ($runner.WaitForExit(5000)) 'Waiting Runner did not stop.'
                }
                finally { $runner.Dispose() }
                if (-not $watch) {
                    Wait-Exit $run -Expected 1 -Seconds 15
                    Assert ((Read-Log $run) -match 'runner exited before completing') `
                        'One-shot debugger wait did not report Runner exit.'
                }
                else {
                    Start-Sleep -Seconds 2
                    Assert ((Read-Log $run) -match 'runner exited on its own') `
                        'Watching debugger wait did not report Runner exit.'
                }
            }
        }

        $null = Run-Case 'CsWin32 detects headerless PInvoke references' {
            $fixture = Join-Path $workspace 'cswin32 headerless.cs'
            Write-Fixture $fixture '#2266CC' 'Automatic Win32 request'
            $source = [IO.File]::ReadAllText($fixture).Replace(
                'Log("Smoke fixture loaded.");', 'Log(Windows.Win32.PInvoke.GetCurrentProcessId().ToString());')
            [IO.File]::WriteAllText($fixture, $source)
            $null = Run-OneShot 'cswin32-headerless' $exe @($fixture)
        }

        $null = Run-Case 'CsWin32 generates explicit enums alongside inferred APIs' {
            $null = Run-OneShot 'cswin32-automatic' $exe @((Join-Path $repo 'samples\cswin32.cs'))
        }

        $null = Run-Case 'CsWin32 merges headers and qualified method references' {
            $fixture = Join-Path $workspace 'cswin32 merged.cs'
            $source = "// win32: FILETIME`n// win32: FILETIME`n" +
                [IO.File]::ReadAllText((Join-Path $repo 'samples\cswin32.cs'))
            $source = $source.Replace('PInvoke.GetWindowRect', 'Windows . Win32 . PInvoke . GetWindowRect')
            $source = $source.Replace('uint dpi = PInvoke.GetDpiForWindow(hwnd);', @'
            Func<HWND, uint> getDpi = global::Windows.Win32.PInvoke.GetDpiForWindow;
            uint dpi = getDpi(hwnd);
            Log(typeof(Windows.Win32.Foundation.FILETIME).Name);
'@)
            [IO.File]::WriteAllText($fixture, $source)
            $null = Run-OneShot 'cswin32-merged' $exe @($fixture)
        }

        $null = Run-Case 'CsWin32 preserves explicit headers for aliases' {
            $fixture = Join-Path $workspace 'cswin32 explicit.cs'
            $source = "// win32: GetWindowRect, GetDpiForWindow`n" +
                [IO.File]::ReadAllText((Join-Path $repo 'samples\cswin32.cs'))
            $source = $source.Replace('PInvoke.', 'Native.').Replace(
                'using Windows.Win32;', 'using Native = Windows.Win32.PInvoke;')
            [IO.File]::WriteAllText($fixture, $source)
            $null = Run-OneShot 'cswin32-explicit' $exe @($fixture)
        }

        $null = Run-Case 'CsWin32 ignores comments strings and inactive code' {
            $fixture = Join-Path $workspace 'cswin32 ignored.cs'
            Write-Fixture $fixture '#2266CC' 'No Win32 requests'
            $source = [IO.File]::ReadAllText($fixture).Replace('Log("Smoke fixture loaded.");', @'
Log("PInvoke.NotAWin32Api");
Log("""Windows.Win32.PInvoke.NotAWin32Api""");
Log($"{1} PInvoke.NotAWin32Api");
/* PInvoke.NotAWin32Api(); */
// win32: NotAWin32Api
#if false
PInvoke.NotAWin32Api();
#endif
Log("Active code.");
'@)
            [IO.File]::WriteAllText($fixture, $source)
            $null = Run-OneShot 'cswin32-ignored' $exe @($fixture)
        }

        $null = Run-Case 'CsWin32 reports unknown inferred APIs' {
            $fixture = Join-Path $workspace 'cswin32 unknown.cs'
            Write-Fixture $fixture '#2266CC' 'Unknown Win32 request'
            $source = [IO.File]::ReadAllText($fixture).Replace(
                'Log("Smoke fixture loaded.");', 'PInvoke.NotAWin32Api();')
            [IO.File]::WriteAllText($fixture, $source)
            $run = Start-Logged 'cswin32-unknown' $exe (@($fixture) + $stock +
                @('--no-watch', '--screenshot', (Join-Path $workspace 'cswin32 unknown.png')))
            Wait-Exit $run -Expected 1
            $match = Get-Result $run
            Assert ($null -ne $match -and -not $match.Result.renderSucceeded) `
                'An unknown inferred Win32 API must fail rendering.'
            $log = Read-Log $run
            Assert ($log -match 'CsWin32 generation failed' -and $log -match 'NotAWin32Api') `
                'CLI did not surface the inferred API generation diagnostic.'
            Assert-NoRunner
        }

        $null = Run-Case 'probe completion stops visible Runner' {
            $fixture = Join-Path $workspace 'probe success.cs'
            Write-ProbeFixture $fixture
            $run = Start-Logged 'probe-success' $exe @($fixture, '--wasdk', $WasdkVersion,
                '--payload', 'none', '--unpackaged', '--no-watch')
            Wait-Exit $run
            $match = Get-Result $run
            Assert ($null -ne $match) 'Successful probe did not publish a result.'
            Assert ($match.Result.executionKind -eq 'Probe' -and
                $match.Result.executionSucceeded -and $match.Result.probeSucceeded) `
                "Successful probe returned an unexpected result: $($match.Result | ConvertTo-Json -Compress)"
            Assert ((Read-Log $run) -match 'probe completed') 'CLI did not report probe completion.'
            Assert-NoRunner
        }

        $null = Run-Case 'probe screenshot uses post-probe state' {
            $fixture = Join-Path $workspace 'probe screenshot.cs'
            Write-ProbeFixture $fixture
            $run = Run-OneShot 'probe-screenshot' $exe @($fixture) `
                (Join-Path $workspace 'cache') '#2266CC'
            $match = Get-Result $run
            Assert ($match.Result.executionKind -eq 'Probe' -and $match.Result.probeSucceeded) `
                'Screenshot request did not complete the probe before capture.'
        }

        $null = Run-Case 'direct Setup parameter variants' {
            $variants = @(
                @{ Name = 'root'; Parameters = 'FrameworkElement root';
                   Body = 'if (root.IsLoaded) throw new InvalidOperationException("Setup root already loaded.");' },
                @{ Name = 'window'; Parameters = 'Window window';
                   Body = 'if (!window.DispatcherQueue.HasThreadAccess) throw new InvalidOperationException("Setup Window not on UI thread.");' },
                @{ Name = 'none'; Parameters = ''; Body = '' },
                @{ Name = 'typed-reversed'; Parameters = 'Window window, Grid root';
                   Body = 'if (root.IsLoaded || !window.DispatcherQueue.HasThreadAccess) throw new InvalidOperationException("Setup inputs invalid.");' },
                @{ Name = 'unsupported'; Parameters = 'string value'; Body = '' }
            )
            foreach ($variant in $variants) {
                $fixture = Join-Path $workspace "setup $($variant.Name).cs"
                Write-ProbeFixture $fixture
                $source = [IO.File]::ReadAllText($fixture)
                $setup = @"
    static bool setupRan;
    static void Setup($($variant.Parameters))
    {
        $($variant.Body)
        setupRan = true;
    }
"@
                $source = [regex]::Replace($source,
                    '(?s)    static void Setup\(FrameworkElement root, Window window\)\r?\n    \{.*?\r?\n    \}',
                    $setup)
                $source = [regex]::Replace($source,
                    'if \(window.Title != "Probe fixture setup"\)\r?\n\s*throw new InvalidOperationException\("Probe received a different Window from Setup."\);',
                    'if (!setupRan) throw new InvalidOperationException("Setup did not run.");')
                [IO.File]::WriteAllText($fixture, $source)
                $run = Start-Logged "setup-$($variant.Name)" $exe @($fixture,
                    '--wasdk', $WasdkVersion, '--payload', 'none', '--unpackaged', '--no-watch')
                $invalid = $variant.Name -eq 'unsupported'
                Wait-Exit $run -Expected ([int] $invalid)
                $match = Get-Result $run
                Assert ($null -ne $match -and $match.Result.executionKind -eq 'Probe') `
                    "Setup variant $($variant.Name) did not publish a probe result."
                if ($invalid) {
                    Assert ($match.Result.failureKind -eq 'Contract') `
                        'Unsupported Setup input was not a contract error.'
                    Assert ((Read-Log $run) -match 'must accept the parsed XAML root or the Runner Window') `
                        'Unsupported Setup input did not surface its diagnostic.'
                }
                else {
                    Assert ($match.Result.executionSucceeded -and $match.Result.probeSucceeded) `
                        "Direct Setup variant $($variant.Name) did not complete the probe."
                }
                Assert-NoRunner
            }
        }

        $null = Run-Case 'probe failure returns nonzero and stops Runner' {
            $fixture = Join-Path $workspace 'probe failure.cs'
            Write-ProbeFixture $fixture -Mode Failure
            $report = Join-Path $workspace 'probe failure.jsonl'
            $run = Start-Logged 'probe-failure' $exe @($fixture, '--wasdk', $WasdkVersion,
                '--payload', 'none', '--unpackaged', '--no-watch', '--results', $report)
            Wait-Exit $run -Expected 1
            $match = Get-Result $run
            Assert ($null -ne $match -and $match.Result.executionKind -eq 'Probe' -and
                -not $match.Result.executionSucceeded -and -not $match.Result.probeSucceeded) `
                'Failed probe did not publish a failed probe result.'
            Assert ((Read-Log $run) -match 'Expected probe failure') `
                'CLI did not surface the probe exception.'
            $events = Assert-ProbeReport $report 'failed' 1 0
            Assert (@($events | Where-Object { $_.type -eq 'result' }).Count -eq 1) `
                'Probe exception lost its preceding observation.'
            Assert-NoRunner
        }

        $null = Run-Case 'structured checks collect failures with and without JSONL' {
            $fixture = Join-Path $workspace 'probe collected failure.cs'
            Write-ProbeFixture $fixture -Mode CollectedFailure
            foreach ($writeReport in @($true, $false)) {
                $name = if ($writeReport) { 'with-report' } else { 'without-report' }
                $arguments = @($fixture, '--wasdk', $WasdkVersion, '--payload', 'none', '--unpackaged', '--no-watch')
                $report = Join-Path $workspace "$name.jsonl"
                if ($writeReport) { $arguments += @('--results', $report) }
                $run = Start-Logged $name $exe $arguments
                Wait-Exit $run -Expected 1
                $match = Get-Result $run
                Assert ($match.Result.failureKind -eq 'Report' -and $match.Result.renderSucceeded `
                    -and $match.Result.reportSummary.failedCheckCount -eq 1 `
                    -and $match.Result.reportSummary.checkCount -eq 2 `
                    -and $match.Result.reportSummary.failedCaseCount -eq 1) `
                    'A failed check stopped later checks or allowed execution to pass.'
                Assert ((Read-Log $run) -match 'Expected collected failure') 'Missing check failure details.'
                if ($writeReport) {
                    $events = Assert-ProbeReport $report 'failed' 2 1
                    $records = @($events | Where-Object { $_.type -eq 'result' })
                    Assert ($records.Count -eq 2 -and $records[1].result.observations.continued) `
                        'A worker-thread observation after a failed check was not retained.'
                }
                Assert-NoRunner
            }
        }

        $null = Run-Case 'structured pass and observation-only reports' {
            foreach ($mode in @('Success', 'ObservationOnly')) {
                $fixture = Join-Path $workspace "probe report $mode.cs"
                $report = Join-Path $workspace "probe report $mode.jsonl"
                Write-ProbeFixture $fixture -Mode $mode
                $run = Start-Logged "report-$mode" $exe @($fixture, '--wasdk', $WasdkVersion,
                    '--payload', 'none', '--unpackaged', '--no-watch', '--results', $report)
                Wait-Exit $run
                $expectedChecks = if ($mode -eq 'Success') { 1 } else { 0 }
                $events = Assert-ProbeReport $report 'passed' $expectedChecks 0
                $end = @($events | Where-Object { $_.type -eq 'complete' })[0]
                Assert ($end.summary.observationCount -eq 1 -and $end.summary.caseCount -eq 1) `
                    'Observation-only or passing reports lost their case/observation counts.'
                Assert-NoRunner
            }
        }

        $null = Run-Case 'one-shot sample reports measured JSON values' {
            $report = Join-Path $workspace 'sample probe.jsonl'
            $run = Start-Logged 'sample-probe-report' $exe @(
                (Join-Path $repo 'samples\one-shot-probe.cs'), '--wasdk', $WasdkVersion,
                '--payload', 'none', '--unpackaged', '--no-watch', '--results', $report)
            Wait-Exit $run
            $events = Assert-ProbeReport $report 'passed' 2 0
            $layout = @($events | Where-Object {
                $_.type -eq 'result' -and $_.result.case -eq 'layout'
            })[0]
            Assert ($layout.result.observations.width -gt 0 -and
                $layout.result.observations.height -gt 0) 'Sample lost its numeric layout measurements.'
            Assert-NoRunner
        }

        $null = Run-Case 'malformed reporting remains a failure when caught' {
            $fixture = Join-Path $workspace 'probe malformed result.cs'
            $report = Join-Path $workspace 'malformed result.jsonl'
            Write-ProbeFixture $fixture -Mode MalformedResult
            $run = Start-Logged 'malformed-result' $exe @($fixture, '--wasdk', $WasdkVersion,
                '--payload', 'none', '--unpackaged', '--no-watch', '--results', $report)
            Wait-Exit $run -Expected 1
            $events = Assert-ProbeReport $report 'failed' 0 0
            $end = @($events | Where-Object { $_.type -eq 'complete' })[0]
            Assert ([bool] $end.summary.reportingError) 'Caught validation error became a successful probe.'
            Assert-NoRunner
        }

        $null = Run-Case 'report persistence failures surface without losing prior records' {
            $fixture = Join-Path $workspace 'probe locked journal.cs'
            $report = Join-Path $workspace 'locked journal.jsonl'
            Write-ProbeFixture $fixture -Mode Success
            $source = [IO.File]::ReadAllText($fixture)
            $original = '        Log("Probe fixture completed.");'
            $escapedPath = $report.Replace('"', '""')
            $replacement = @"
        using (var locked = new System.IO.FileStream(@"$escapedPath", System.IO.FileMode.Open,
            System.IO.FileAccess.ReadWrite, System.IO.FileShare.Read))
        {
            try { Log("""@result {"case":"locked","passed":true}"""); }
            catch (System.IO.IOException) { Log("Caught locked journal write."); }
        }
"@
            Assert ($source.Contains($original)) 'Locked-journal fixture could not find its insertion point.'
            [IO.File]::WriteAllText($fixture, $source.Replace($original, $replacement))
            $run = Start-Logged 'locked-journal' $exe @($fixture, '--wasdk', $WasdkVersion,
                '--payload', 'none', '--unpackaged', '--no-watch', '--results', $report)
            Wait-Exit $run -Expected 1
            $events = Read-ProbeReport $report
            $records = @($events | Where-Object { $_.type -eq 'result' })
            $end = @($events | Where-Object { $_.type -eq 'complete' })[0]
            Assert ($records.Count -eq 1 -and $records[0].result.case -eq 'layout') `
                'A persistence error removed a previously flushed observation.'
            Assert ($end.status -eq 'failed' -and $end.summary.reportingError) `
                'A caught persistence error allowed the probe to pass.'
            Assert-NoRunner
        }

        $null = Run-Case 'Runner crash preserves incremental observations' {
            $fixture = Join-Path $workspace 'probe crash.cs'
            $report = Join-Path $workspace 'probe crash.jsonl'
            Write-ProbeFixture $fixture -Mode Crash
            $run = Start-Logged 'probe-crash' $exe @($fixture, '--wasdk', $WasdkVersion,
                '--payload', 'none', '--unpackaged', '--no-watch', '--results', $report)
            Wait-Exit $run -Expected 1
            $events = Assert-ProbeReport $report 'crashed' 1 0 -Completed $false
            Assert (@($events | Where-Object { $_.type -eq 'result' }).Count -eq 1) `
                'Runner exit lost the already-written observation.'
            Assert-NoRunner
        }

        $null = Run-Case 'watch replacement correlates superseded probe records' {
            $fixture = Join-Path $workspace 'probe superseded.cs'
            $report = Join-Path $workspace 'probe superseded.jsonl'
            Write-ProbeFixture $fixture -Mode Timeout
            $source = [IO.File]::ReadAllText($fixture).Replace(
                'Timeout.InfiniteTimeSpan, CancellationToken.None',
                'Timeout.InfiniteTimeSpan, cancellationToken')
            [IO.File]::WriteAllText($fixture, $source)
            $run = Start-Logged 'probe-superseded' $exe @($fixture, '--wasdk', $WasdkVersion,
                '--payload', 'none', '--unpackaged', '--timeout', '20', '--results', $report)
            $initial = Wait-ProbeEvents $report {
                param($events)
                @($events | Where-Object { $_.type -eq 'result' }).Count -eq 1
            }
            $oldId = @($initial | Where-Object { $_.type -eq 'start' })[0].requestId
            Write-ProbeFixture $fixture -Mode Success
            $null = Wait-Result $run -Seconds 30
            $events = Wait-ProbeEvents $report {
                param($events)
                @($events | Where-Object { $_.type -eq 'complete' -and $_.status -eq 'passed' }).Count -eq 1
            } -Seconds 30
            $ends = @($events | Where-Object { $_.type -eq 'complete' })
            Assert (@($ends | Where-Object { $_.requestId -eq $oldId -and $_.status -eq 'superseded' }).Count -eq 1) `
                'Cooperatively superseded request lost its incomplete outcome.'
            $pass = @($ends | Where-Object { $_.status -eq 'passed' })[0]
            Assert ($pass.completed -and $pass.summary.checkCount -eq 1 -and
                $pass.requestId -ne $oldId) 'New request inherited an old request result.'
        }

        $null = Run-Case 'report output never overwrites existing files' {
            $report = Join-Path $workspace 'existing.jsonl'
            [IO.File]::WriteAllText($report, 'do not overwrite')
            $run = Start-Logged 'existing-report' $exe @('--results', $report, '--no-watch')
            Wait-Exit $run -Expected 1
            Assert ([IO.File]::ReadAllText($report) -eq 'do not overwrite') 'Existing report was overwritten.'
            $fixture = Join-Path $workspace 'repro.jsonl'
            Write-ProbeFixture $fixture
            $before = [IO.File]::ReadAllText($fixture)
            $run = Start-Logged 'source-report-collision' $exe @($fixture, '--results', $fixture, '--no-watch')
            Wait-Exit $run -Expected 1
            Assert ([IO.File]::ReadAllText($fixture) -eq $before) 'Report overwrote the repro source.'
            $run = Start-Logged 'report-invalid-option' $exe @('--results', 'output.txt')
            Wait-Exit $run -Expected 2
            Assert-NoRunner
        }

        $null = Run-Case 'invalid probe contracts return nonzero' {
            foreach ($mode in @('InvalidContract', 'InvalidParameters')) {
                $fixture = Join-Path $workspace "probe $mode.cs"
                Write-ProbeFixture $fixture -Mode $mode
                $run = Start-Logged "probe-$mode" $exe @($fixture, '--wasdk', $WasdkVersion,
                    '--payload', 'none', '--unpackaged', '--no-watch')
                Wait-Exit $run -Expected 1
                $match = Get-Result $run
                Assert ($null -ne $match -and $match.Result.executionKind -eq 'Probe' -and
                    $match.Result.failureKind -eq 'Contract') `
                    'Malformed ProbeAsync was not reported as a probe contract failure.'
                Assert ((Read-Log $run).Contains(
                    'ProbeAsync(FrameworkElement, Window, CancellationToken)')) `
                    'CLI did not surface the expected direct ProbeAsync signature.'
                Assert-NoRunner
            }
        }

        $null = Run-Case 'hello commented hooks can be enabled' {
            $fixture = Join-Path $workspace 'hello enabled hooks.cs'
            $source = [IO.File]::ReadAllText((Join-Path $repo 'samples\hello.cs'))
            foreach ($declaration in @('    // static void OnProcessLaunch()',
                '    // static async Task ProbeAsync(')) {
                $start = $source.IndexOf($declaration, [StringComparison]::Ordinal)
                Assert ($start -ge 0) "Hello is missing the hook template: $declaration"
                $end = $source.IndexOf('    // }', $start, [StringComparison]::Ordinal)
                Assert ($end -ge $start) "Hello hook template is missing its closing brace."
                $end += '    // }'.Length
                $enabled = $source.Substring($start, $end - $start).Replace('    // ', '    ')
                $source = $source.Substring(0, $start) + $enabled + $source.Substring($end)
            }
            [IO.File]::WriteAllText($fixture, $source)
            $run = Start-Logged 'hello-hooks' $exe @($fixture, '--wasdk', $WasdkVersion,
                '--payload', 'none', '--unpackaged', '--no-watch')
            Wait-Exit $run
            $match = Get-Result $run
            Assert ($null -ne $match -and $match.Result.executionKind -eq 'Probe' -and
                $match.Result.executionSucceeded -and $match.Result.probeSucceeded) `
                'Uncommenting hello hooks did not complete a successful probe.'
            Assert-NoRunner
        }

        $null = Run-Case 'requests have no default timeout' {
            $runs = @()
            $release = Join-Path $workspace 'release stalled probes.txt'
            foreach ($watch in @($false, $true)) {
                $name = if ($watch) { 'no-timeout-watch' } else { 'no-timeout-one-shot' }
                $fixture = Join-Path $workspace "$name.cs"
                $report = Join-Path $workspace "$name.jsonl"
                Write-ProbeFixture $fixture -Mode Timeout
                $source = [IO.File]::ReadAllText($fixture).Replace(
                    'await Task.Delay(Timeout.InfiniteTimeSpan, CancellationToken.None);',
                    "while (!System.IO.File.Exists(@`"$release`")) await Task.Delay(100, cancellationToken);")
                [IO.File]::WriteAllText($fixture, $source)
                $arguments = @($fixture, '--wasdk', $WasdkVersion, '--payload', 'none',
                    '--unpackaged', '--results', $report)
                if (-not $watch) { $arguments += '--no-watch' }
                $run = Start-Logged $name $exe $arguments
                $null = Wait-ProbeEvents $report {
                    param($events)
                    @($events | Where-Object { $_.type -eq 'result' }).Count -eq 1
                } -Seconds 30
                $runnerMatch = [regex]::Match((Read-Log $run), 'running.*pid (\d+)')
                Assert $runnerMatch.Success 'CLI did not print the stalled Runner PID.'
                $runs += [pscustomobject]@{
                    Run = $run; Report = $report; Watch = $watch
                    Runner = Get-Process -Id ([int] $runnerMatch.Groups[1].Value)
                }
            }
            try {
                $clock = [Diagnostics.Stopwatch]::StartNew()
                do {
                    foreach ($entry in $runs) {
                        $entry.Runner.Refresh()
                        Assert (-not $entry.Run.Process.HasExited -and -not $entry.Runner.HasExited) `
                            'A stalled request stopped without an explicit timeout.'
                        Assert ($null -eq (Get-Result $entry.Run)) 'The stalled probe completed before release.'
                    }
                    Start-Sleep -Milliseconds 250
                } while ($clock.Elapsed.TotalSeconds -lt 65)
                [IO.File]::WriteAllText($release, 'continue')
                foreach ($entry in $runs) {
                    if (-not $entry.Watch) { Wait-Exit $entry.Run -Seconds 15 }
                    $null = Wait-ProbeEvents $entry.Report {
                        param($events)
                        @($events | Where-Object { $_.type -eq 'complete' }).Count -eq 1
                    }
                    $null = Assert-ProbeReport $entry.Report 'passed' 1 0
                }
            }
            finally {
                foreach ($entry in $runs) { $entry.Runner.Dispose() }
            }
        }

        $null = Run-Case 'probe timeout stops unresponsive Runner' {
            $fixture = Join-Path $workspace 'probe timeout.cs'
            Write-ProbeFixture $fixture -Mode Timeout
            foreach ($watch in @($false, $true)) {
                $name = if ($watch) { 'probe-timeout-watch' } else { 'probe-timeout-one-shot' }
                $report = Join-Path $workspace "$name.jsonl"
                $arguments = @($fixture, '--wasdk', $WasdkVersion, '--payload', 'none',
                    '--unpackaged', '--timeout', '6', '--results', $report)
                if (-not $watch) { $arguments += '--no-watch' }
                $run = Start-Logged $name $exe $arguments
                if (-not $watch) { Wait-Exit $run -Expected 1 -Seconds 20 }
                $null = Wait-ProbeEvents $report {
                    param($events)
                    @($events | Where-Object { $_.type -eq 'complete' }).Count -eq 1
                } -Seconds 20
                Assert ((Read-Log $run) -match 'within 6 seconds') `
                    'CLI did not report the configured probe timeout.'
                $null = Assert-ProbeReport $report 'timedOut' 1 0 -Completed $false
                Assert-NoRunner
            }
        }

        $null = Run-Case 'direct DLL payload paths and validation' {
            $sourceDirectory = Join-Path $workspace 'private build output'
            $reproDirectory = Join-Path $workspace 'payload repros'
            New-Item -ItemType Directory -Path $sourceDirectory, $reproDirectory -Force | Out-Null
            $nativeDll = Join-Path $sourceDirectory 'Microsoft.ui.xaml.dll'
            Copy-Item -LiteralPath (Join-Path $appDirectory 'runner-base\Microsoft.ui.xaml.dll') `
                -Destination $nativeDll
            $managedDll = Join-Path $sourceDirectory 'managed-sibling.dll'
            Copy-Item -LiteralPath (Join-Path $appDirectory 'ReproStudio.Shared.dll') -Destination $managedDll
            $unrelated = Join-Path $sourceDirectory 'unrelated-output.bin'
            [IO.File]::WriteAllText($unrelated, 'not part of the selected DLL payload')
            $relativeDll = '..\private build output\Microsoft.ui.xaml.dll'
            $choices = @(
                @{ Name = 'payload-absolute-cli'; Payload = $nativeDll },
                @{ Name = 'payload-relative-cli'; Payload = $relativeDll },
                @{ Name = 'payload-relative-header'; Payload = $null }
            )
            $selectedKey = $null
            foreach ($choice in $choices) {
                $fixture = Join-Path $reproDirectory "$($choice.Name).cs"
                $png = Join-Path $workspace "$($choice.Name).png"
                Write-Fixture $fixture '#CC2244' 'Single DLL payload'
                $header = if ($null -eq $choice.Payload) { $relativeDll } else { 'missing-header-payload.dll' }
                [IO.File]::WriteAllText($fixture, "// payload: $header`n" + [IO.File]::ReadAllText($fixture))
                $arguments = @($fixture, '--wasdk', $WasdkVersion, '--unpackaged',
                    '--headless', '--no-watch', '--screenshot', $png)
                if ($null -ne $choice.Payload) { $arguments += @('--payload', $choice.Payload) }
                $run = Start-Logged $choice.Name $exe $arguments
                Wait-Exit $run
                $match = Get-Result $run
                Assert ($null -ne $match) 'Direct DLL payload did not publish a result.'
                Assert-Capture $match $png
                $null = Assert-Png $png '#CC2244'
                Assert ((Read-Log $run).Contains('1 file(s) from ' + $sourceDirectory)) `
                    'Direct DLL path did not select exactly one file from the build output.'
                if ($null -ne $selectedKey) {
                    Assert ($match.Request.pair.key -eq $selectedKey) `
                        'Absolute, relative and header DLL paths selected different cache entries.'
                }
                $selectedKey = $match.Request.pair.key
                $prepared = @(Get-ChildItem -LiteralPath (Join-Path $workspace 'cache\versions') `
                    -Directory -Filter 'pair-v*-*' | Where-Object {
                        (Read-IpcJson (Join-Path $_.FullName 'runner-pair.json')).pair.key -eq $selectedKey
                    })
                Assert ($prepared.Count -eq 1) 'Could not identify the prepared single-DLL cache entry.'
                $cachedDll = Join-Path $prepared[0].FullName 'Microsoft.ui.xaml.dll'
                Assert ((Get-FileHash -LiteralPath $cachedDll -Algorithm SHA256).Hash -eq
                    (Get-FileHash -LiteralPath $nativeDll -Algorithm SHA256).Hash) `
                    'Selected DLL bytes were not copied into the prepared runner root.'
                Assert (-not (Test-Path -LiteralPath (Join-Path $prepared[0].FullName 'managed-sibling.dll')) -and
                    -not (Test-Path -LiteralPath (Join-Path $prepared[0].FullName 'unrelated-output.bin'))) `
                    'Single-DLL payload copied unrelated build outputs.'
                Assert-NoRunner
            }

            $invalid = @(
                @{ Name = 'payload-missing-dll'; Path = (Join-Path $sourceDirectory 'missing.dll');
                   Error = 'Payload DLL not found' },
                @{ Name = 'payload-non-dll'; Path = $unrelated;
                   Error = 'single-file payload must be a native .dll' },
                @{ Name = 'payload-managed-dll'; Path = $managedDll;
                   Error = 'loose native payload cannot replace managed SDK/Runner assets' }
            )
            foreach ($choice in $invalid) {
                $run = Start-Logged $choice.Name $exe @($fixture, '--wasdk', $WasdkVersion,
                    '--payload', $choice.Path, '--unpackaged', '--provision-only')
                Wait-Exit $run -Expected 1
                Assert ((Read-Log $run).Contains($choice.Error)) `
                    "Invalid payload did not produce its expected diagnostic: $($choice.Name)."
                Assert-NoRunner
            }
        }

        $null = Run-Case 'repro saves reload; payload changes wait for a save' {
            $fixture = Join-Path $workspace 'repro with spaces.cs'
            $png = Join-Path $workspace 'watch capture.png'
            $payloadDirectory = Join-Path $workspace 'watch payload'
            New-Item -ItemType Directory -Path $payloadDirectory -Force | Out-Null
            Write-Fixture $fixture '#CC2244' 'Before save'
            $run = Start-Logged 'watch' $exe @($fixture, '--wasdk', $WasdkVersion,
                '--payload', $payloadDirectory, '--unpackaged', '--headless', '--screenshot', $png)
            $first = Wait-Result $run
            Assert-Capture $first $png
            $before = Assert-Png $png '#CC2244'
            Copy-Item -LiteralPath $png -Destination (Join-Path $run.Directory 'before.png')
            $runner = @(Get-PrivateProcesses | Where-Object {
                [IO.Path]::GetFileName($_.ExecutablePath) -eq 'ReproStudio.Runner.exe'
            })
            Assert ($runner.Count -eq 1) 'Expected exactly one owned Runner in watch mode.'
            $previous = $first
            $previousHash = $before
            for ($save = 1; $save -le $ReloadCount; $save++) {
                $color = if ($save % 2) { '#2266CC' } else { '#CC2244' }
                $text = if ($save % 2) { 'After save' } else { 'Before save' }
                Write-Fixture $fixture $color $text
                $next = Wait-Result $run $previous.Result.requestId -Seconds 90
                Assert ($next.Path -eq $first.Path) 'Saving replaced the Runner request channel.'
                Assert ($next.Request.pair.key -eq $first.Request.pair.key) 'Ordinary C# save changed the SDK/native pair.'
                Assert ($next.Request.xaml.Contains($color)) "Request does not contain save $save's expected color."
                Assert-Capture $next $png
                # Keep each actual frame even when its pixels fail the freshness check.
                Copy-Item -LiteralPath $png -Destination (Join-Path $run.Directory ("after-{0:D2}.png" -f $save))
                $after = Assert-Png $png $color
                Assert ($after -ne $previousHash) "PNG bytes did not change after save $save."
                $previous = $next
                $previousHash = $after
            }
            # Capture must not use pixel inequality as a freshness fence: a genuine
            # source save can recreate exactly the same visible scene.
            [IO.File]::AppendAllText($fixture, "`n// Same visible scene, new source revision.`n")
            $sameScene = Wait-Result $run $previous.Result.requestId -Seconds 90
            Assert ($sameScene.Path -eq $first.Path -and
                $sameScene.Request.pair.key -eq $first.Request.pair.key) 'Comment-only save changed the Runner channel or pair.'
            Assert-Capture $sameScene $png
            Copy-Item -LiteralPath $png -Destination (Join-Path $run.Directory 'same-scene.png')
            $null = Assert-Png $png $color
            $live = @(Get-PrivateProcesses | Where-Object {
                [IO.Path]::GetFileName($_.ExecutablePath) -eq 'ReproStudio.Runner.exe'
            })
            Assert ($live.Count -eq 1 -and $live[0].ProcessId -eq $runner[0].ProcessId -and
                $live[0].CreationDate -eq $runner[0].CreationDate -and -not $run.Process.HasExited) `
                'Saving relaunched the Runner or stopped the CLI.'
            Assert ((Read-Log $run) -match 'pushed') 'CLI did not report the saved request.'

            $payloadFile = Join-Path $payloadDirectory 'payload-smoke.bin'
            $stockPayloadFile = Join-Path (Split-Path -Parent $runner[0].ExecutablePath) 'payload-smoke.bin'
            [IO.File]::WriteAllText($payloadFile, 'private build ready')
            $requestPath = Join-Path (Split-Path -Parent $sameScene.Path) 'request.json'
            $idle = [Diagnostics.Stopwatch]::StartNew()
            do {
                Assert (-not $run.Process.HasExited) 'Payload edit stopped the CLI.'
                Assert ((Read-IpcJson $requestPath).requestId -eq $sameScene.Result.requestId) `
                    'Payload edit published a request without a repro save.'
                Assert ((Read-Log $run) -notmatch 'relaunching:') `
                    'Payload edit triggered automatic reprovisioning.'
                Start-Sleep -Milliseconds 250
            } while ($idle.Elapsed.TotalSeconds -lt 6)
            $live = @(Get-PrivateProcesses | Where-Object {
                [IO.Path]::GetFileName($_.ExecutablePath) -eq 'ReproStudio.Runner.exe'
            })
            Assert ($live.Count -eq 1 -and $live[0].ProcessId -eq $runner[0].ProcessId -and
                $live[0].CreationDate -eq $runner[0].CreationDate) `
                'Payload edit automatically replaced the Runner.'
            Assert (-not (Test-Path -LiteralPath $stockPayloadFile)) `
                'Payload edit modified the running stock cache entry.'

            [IO.File]::AppendAllText($fixture, "`n// Pick up the completed private build.`n")
            $refreshed = Wait-Result $run $sameScene.Result.requestId -Seconds 90
            Assert ($refreshed.Request.pair.key -ne $first.Request.pair.key) `
                'Repro save did not select the changed payload.'
            Assert-Capture $refreshed $png
            $null = Assert-Png $png $color
            $live = @(Get-PrivateProcesses | Where-Object {
                [IO.Path]::GetFileName($_.ExecutablePath) -eq 'ReproStudio.Runner.exe'
            })
            Assert ($live.Count -eq 1 -and $live[0].ExecutablePath -ne $runner[0].ExecutablePath) `
                'Repro save did not launch a separate payload cache entry.'
            $cachedPayloadFile = Join-Path (Split-Path -Parent $live[0].ExecutablePath) 'payload-smoke.bin'
            Assert ([IO.File]::ReadAllText($cachedPayloadFile) -eq 'private build ready') `
                'Changed payload was not copied into the prepared cache entry.'
            Assert (-not (Test-Path -LiteralPath $stockPayloadFile)) `
                'Payload refresh modified the stock cache entry.'
        }

        $null = Run-Case 'invalid C# returns failure and stops Runner' {
            $fixture = Join-Path $workspace 'invalid snippet.cs'
            Write-Fixture $fixture '#CC2244' 'Invalid CSharp' -Invalid
            $run = Start-Logged 'invalid' $exe (@($fixture) + $stock +
                @('--no-watch', '--screenshot', (Join-Path $workspace 'invalid.png')))
            Wait-Exit $run -Expected 1
            $match = Get-Result $run
            Assert ($null -ne $match -and -not $match.Result.renderSucceeded) `
                'Invalid snippet has no matching failed render result.'
            Assert ((Read-Log $run) -match 'CS0246|SmokeMissingType') 'CLI did not surface the compiler diagnostic.'
            Assert-NoRunner
        }

        $null = Run-Case 'SDK-first default runtimes match the chosen SDK' {
            $fixture = Join-Path $workspace 'matched SDK choices.cs'
            Write-ProbeFixture $fixture 'success'
            foreach ($sdkToken in @($WasdkVersion, 'latest')) {
                $name = if ($sdkToken -eq 'latest') { 'sdk-latest-matched' } else { 'sdk-pinned-matched' }
                $run = Start-Logged $name $exe @($fixture, '--winappsdk', $sdkToken,
                    '--payload', 'none', '--unpackaged', '--headless', '--no-watch')
                Wait-Exit $run
                $match = Get-Result $run
                Assert ($null -ne $match -and $match.Result.executionSucceeded) 'SDK-first default execution failed.'
                $pair = $match.Request.pair
                Assert ($pair.sdkWinAppSdkVersion -eq $pair.nativeWinAppRuntimeVersion `
                    -and $pair.sdkWinUiVersion -eq $pair.nativeWinUiVersion) `
                    'Default native runtime choices did not match both SDK choices.'
                Assert ($match.Request.versionSelection.winAppSdk -eq $sdkToken `
                    -and $match.Request.versionSelection.winAppRuntime -eq 'match' `
                    -and $match.Request.versionSelection.winUiRuntime -eq 'match') `
                    'Requested SDK/default matching modes were lost in Runner IPC.'
                Assert-NoRunner
            }
        }

        $null = Run-Case 'four independent SDK and runtime choices' {
            $fixture = Join-Path $workspace 'four version choices.cs'
            Write-ProbeFixture $fixture 'success'
            $assets = Get-Content -LiteralPath (Join-Path $repo 'src\ReproStudio.Runner\obj\project.assets.json') -Raw |
                ConvertFrom-Json
            $winuiLibrary = @($assets.libraries.PSObject.Properties | Where-Object {
                $_.Name.StartsWith('Microsoft.WindowsAppSDK.WinUI/')
            })
            Assert ($winuiLibrary.Count -eq 1) 'Expected one restored WinUI SDK package.'
            $winuiVersion = $winuiLibrary[0].Name.Split('/')[1]
            $packageRoot = @($assets.packageFolders.PSObject.Properties)[0].Name
            $package = Join-Path $packageRoot ("microsoft.windowsappsdk.winui\$winuiVersion\microsoft.windowsappsdk.winui.$winuiVersion.nupkg")
            Assert (Test-Path -LiteralPath $package -PathType Leaf) 'Restored WinUI SDK archive is missing.'
            $localSdk = Join-Path $workspace 'private WinUI SDK.nupkg'
            Copy-Item -LiteralPath $package -Destination $localSdk
            $baseSdk = Get-Property $runnerProject 'WasdkVersion' 'four-choice-sdk-version'
            $run = Start-Logged 'four-choices' $exe @($fixture,
                '--winappsdk', $baseSdk, '--winui-sdk', $localSdk,
                '--winapp-runtime', $WasdkVersion, '--winui-runtime', $winuiVersion,
                '--payload', 'none', '--unpackaged', '--headless', '--no-watch')
            Wait-Exit $run
            $match = Get-Result $run
            Assert ($null -ne $match -and $match.Result.executionSucceeded) 'Independent SDK/runtime selection failed.'
            Assert ($match.Request.sdk -eq $baseSdk -and $match.Request.sdkWinUiToken -eq $localSdk `
                -and $match.Request.wasdkVersion -eq $WasdkVersion -and $match.Request.winUiToken -eq $winuiVersion) `
                'Runner did not receive all four independent selections.'
            $firstKey = $match.Request.pair.key
            Assert ($match.Request.pair.apiLabel -match 'WinUI SDK' -and $match.Request.pair.nativeLabel -match 'WinUI Runtime') `
                'Pair labels must distinguish WinUI managed APIs from native runtime.'
            Assert-NoRunner

            # A rebuilt archive with the same path/version must not reuse its old pair.
            $stream = [IO.File]::Open($localSdk, [IO.FileMode]::Append, [IO.FileAccess]::Write)
            try { $stream.WriteByte(0) } finally { $stream.Dispose() }
            $rebuilt = Start-Logged 'four-choices-rebuilt' $exe @($fixture,
                '--winappsdk', $baseSdk, '--winui-sdk', $localSdk,
                '--winapp-runtime', $WasdkVersion, '--winui-runtime', $winuiVersion,
                '--payload', 'none', '--unpackaged', '--headless', '--no-watch')
            Wait-Exit $rebuilt
            $next = Get-Result $rebuilt
            Assert ($null -ne $next -and $next.Result.executionSucceeded -and $next.Request.pair.key -ne $firstKey) `
                'Changed local WinUI SDK archive reused stale content.'
            Assert-NoRunner

            $matched = Start-Logged 'local-sdk-matched-runtime' $exe @($fixture,
                '--winappsdk', $baseSdk, '--winui-sdk', $localSdk,
                '--payload', 'none', '--unpackaged', '--headless', '--no-watch')
            Wait-Exit $matched
            $next = Get-Result $matched
            Assert ($null -ne $next -and $next.Result.executionSucceeded `
                -and $next.Request.pair.sdkWinAppSdkVersion -eq $next.Request.pair.nativeWinAppRuntimeVersion `
                -and $next.Request.pair.sdkWinUiVersion -eq $next.Request.pair.nativeWinUiVersion `
                -and $next.Request.pair.nativeWinUiToken -eq $localSdk `
                -and $next.Request.pair.nativeWinUiSelection -eq 'match') `
                'Match SDK did not use the local SDK package for native WinUI too.'
            Assert ($next.Request.versionSelection.winUiRuntime -eq 'match') `
                'A derived native WinUI package replaced the requested match mode.'
            Assert-NoRunner

            foreach ($sdkChoice in @(
                @{ Name = 'winui-first-published'; Token = $winuiVersion },
                @{ Name = 'winui-first-local'; Token = $localSdk }
            )) {
                $derived = Start-Logged $sdkChoice.Name $exe @($fixture,
                    '--winappsdk', 'from-winui', '--winui-sdk', $sdkChoice.Token,
                    '--winapp-runtime', 'match', '--winui-runtime', 'match',
                    '--payload', 'none', '--unpackaged', '--headless', '--no-watch')
                Wait-Exit $derived
                $next = Get-Result $derived
                Assert ($null -ne $next -and $next.Result.executionSucceeded) `
                    'WinUI-first dependency-driven execution failed.'
                Assert ($next.Request.versionSelection.winAppSdk -eq 'from-winui' `
                    -and $next.Request.versionSelection.winUiSdk -eq $sdkChoice.Token `
                    -and $next.Request.pair.sdkWinUiVersion -eq $winuiVersion `
                    -and $next.Request.pair.nativeWinUiVersion -eq $winuiVersion `
                    -and $next.Request.pair.sdkWinAppSdkVersion -eq $next.Request.pair.nativeWinAppRuntimeVersion) `
                    'WinUI-first selection did not keep the requested SDK and matching dependency graph.'
                Assert-NoRunner
            }

            $independent = Start-Logged 'winui-first-independent-runtime' $exe @($fixture,
                '--winappsdk', 'from-winui', '--winui-sdk', $winuiVersion,
                '--winapp-runtime', $WasdkVersion, '--winui-runtime', 'runtime',
                '--payload', 'none', '--unpackaged', '--headless', '--no-watch')
            Wait-Exit $independent
            $next = Get-Result $independent
            Assert ($null -ne $next -and $next.Result.executionSucceeded `
                -and $next.Request.versionSelection.winAppSdk -eq 'from-winui' `
                -and $next.Request.pair.sdkWinUiVersion -eq $winuiVersion `
                -and $next.Request.pair.nativeWinAppRuntimeVersion -eq $WasdkVersion `
                -and $next.Request.versionSelection.winUiRuntime -eq 'runtime') `
                'WinUI-first SDK selection did not allow a separately selected native runtime stack.'
            Assert-NoRunner
        }

        $null = Run-Case 'invalid WinUI SDK combinations fail before launch' {
            $fixture = Join-Path $workspace 'invalid SDK choices.cs'
            Write-ProbeFixture $fixture 'success'
            $run = Start-Logged 'sdk-base-override' $exe @($fixture, '--winappsdk', 'base',
                '--winui-sdk', '2.2.1', '--winapp-runtime', $WasdkVersion,
                '--payload', 'none', '--unpackaged', '--no-watch')
            Wait-Exit $run -Expected 1
            Assert ((Read-Log $run) -match 'Bundled WinAppSDK APIs cannot be combined with a WinUI SDK override') `
                'Base/WinUI SDK conflict did not explain its incompatibility.'
            Assert ($null -eq (Get-Result $run)) 'Invalid SDK combination launched a Runner.'
            Assert-NoRunner

            $run = Start-Logged 'sdk-from-winui-missing-package' $exe @($fixture,
                '--winappsdk', 'from-winui', '--winui-sdk', 'default',
                '--payload', 'none', '--unpackaged', '--no-watch')
            Wait-Exit $run -Expected 1
            Assert ((Read-Log $run) -match 'from-winui requires --winui-sdk') `
                'A missing WinUI SDK did not explain how to complete the dependency-driven selection.'
            Assert ($null -eq (Get-Result $run)) 'Incomplete WinUI-first selection launched a Runner.'
            Assert-NoRunner
        }

        if (-not $SkipPackaging) {
            $null = Run-Case 'portable package and staged render' {
                $outputRoot = Join-Path $workspace 'portable'
                $relativeOutputRoot = $outputRoot.Substring($repo.Length + 1)
                $packageName = 'smoke-package'
                $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'

                $unsafeName = 'existing-user-directory'
                $unsafeStage = Join-Path $outputRoot $unsafeName
                New-Item -ItemType Directory -Path $unsafeStage -Force | Out-Null
                $sentinel = Join-Path $unsafeStage 'keep.txt'
                Set-Content -LiteralPath $sentinel -Value 'do not delete'
                $unsafe = Start-Logged 'pack-safety' $powershell @('-NoProfile', '-NonInteractive',
                    '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $repo 'pack.ps1'),
                    '-NoZip', '-OutputRoot', $relativeOutputRoot, '-PackageName', $unsafeName,
                    '-Configuration', $Configuration, '-Platform', $Platform)
                Wait-Exit $unsafe -Expected 1
                Assert (Test-Path -LiteralPath $sentinel -PathType Leaf) `
                    'Packing deleted an existing directory that it did not own.'
                Assert ((Read-Log $unsafe) -match 'Refusing to replace') `
                    'Packing did not explain why it rejected an unowned directory.'

                $pack = Start-Logged 'pack' $powershell @('-NoProfile', '-NonInteractive',
                    '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $repo 'pack.ps1'),
                    '-NoZip', '-OutputRoot', $relativeOutputRoot, '-PackageName', $packageName,
                    '-Configuration', $Configuration, '-Platform', $Platform)
                Wait-Exit $pack -Seconds 900
                $stage = Join-Path $outputRoot $packageName
                Assert-Layout $stage
                Assert (Test-Path -LiteralPath (Join-Path $stage '.reprostudio-package') -PathType Leaf) `
                    'Portable package ownership marker is missing.'
                foreach ($relative in @('README.md', 'READ-ME-FIRST.txt', 'docs\guide.md',
                    'docs\how-it-works.md', 'docs\images\workflow-overview.png', 'samples\hello.cs')) {
                    Assert (Test-Path -LiteralPath (Join-Path $stage $relative) -PathType Leaf) `
                        "Portable content missing: $relative"
                }
                $payload = @(Get-ChildItem -LiteralPath (Join-Path $stage 'payload') -Recurse -File)
                Assert ($payload.Count -gt 0) 'Portable payload instructions are missing.'
                Assert (@($payload | Where-Object { $_.Extension -notin @('.txt', '.md') }).Count -eq 0) `
                    'Portable payload includes non-text files.'
                $fixture = Join-Path $workspace 'portable repro with spaces.cs'
                Write-Fixture $fixture '#2266CC' 'Portable smoke'
                $run = Run-OneShot 'staged' (Join-Path $stage 'ReproStudio.exe') @($fixture) `
                    (Join-Path $workspace 'portable-cache') '#2266CC'
                Assert ((Read-Log $run).Contains((Join-Path $stage 'runner-base'))) `
                    'Staged executable did not use its own base runner.'
            }
        }
    }
}
catch {
    $null = $failures.Add("Smoke setup: $($_.Exception.Message)")
    Write-Host "FAIL $($failures[$failures.Count - 1])" -ForegroundColor Red
}
finally {
    try { Stop-OwnedProcesses }
    catch { $null = $failures.Add("Final cleanup: $($_.Exception.Message)") }
    foreach ($name in $savedEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process')
    }
}

if ($failures.Count -eq 0 -and -not $KeepArtifacts) {
    try { Remove-Item -LiteralPath $workspace -Recurse -Force }
    catch { $null = $failures.Add("Workspace cleanup: $($_.Exception.Message)") }
}
Write-Host "$passed passed; $($failures.Count) failed."
if ($failures.Count -gt 0) {
    foreach ($failure in $failures) { Write-Host "  $failure" }
    Write-Host "Artifacts and stdout/stderr logs: $workspace"
    exit 1
}
if ($KeepArtifacts) { Write-Host "Artifacts kept: $workspace" }
exit 0
