# Local WinUI builds on RS5

Build a portable ReproStudio bundle that uses a complete WinUI `.nupkg`, including
its managed APIs and declared native dependencies. The target needs Windows 10
1809 (RS5, build 17763) or newer. It does not need a .NET SDK, .NET runtime, or
Windows App SDK installation. Unpackaged repros do not require Developer Mode.

For lessons from this run and proposed automation, see
[Faster, safer offline bundles](offline-bundle-improvements.md).

## Normal command

From the ReproStudio checkout, with the .NET 10 SDK and package-feed access:

```powershell
.\pack.ps1 -LocalWinUi D:\x2\PackageStore\Microsoft.WindowsAppSDK.WinUI.3.0.0-dev.nupkg
```

This builds Release x64, stages `out\packages\ReproStudio-x64`, and creates
`out\packages\ReproStudio-x64.zip`. The folder contains:

| Path | Purpose |
|---|---|
| `ReproStudio.exe` | Self-contained console host |
| `runner-base\` | Self-contained Runner application and support assemblies |
| `local-winui\*.nupkg` | A snapshot of the input package |
| `cache\versions\` | Verified managed/native runtime and its dependencies |
| `run-fixed.cmd` | Selects that package, matched APIs, and the adjacent cache |

Use `-PackageName issue-1234` to create a directly copyable
`out\packages\issue-1234` folder. Use `-OutputRoot <folder>` only to choose a
different parent directory. `-NoZip` stages the same distribution without
creating the archive.

**Do not add `-Preprovision` just to make a local package work.** With only
`-LocalWinUi`, the package's dependency ranges select the stack. `--sdk match`
selects its managed API surface, not the APIs bundled with the base Runner.
Nothing edits the package's dependencies or forces different component versions.

`-Preprovision <WASDK-version>` remains an explicit comparison option. It prepares
both a stock WASDK runner and that WASDK graph combined with the local WinUI
package. Those combined constraints can select a different stack. This is not
the default for testing a standalone WinUI package.

Use the full package from the WinUI repository. The native-only archive produced
by `tools\pack-local-winui.ps1` has no dependency or managed API metadata and
cannot support this package-only workflow.

## Refresh a completed WinUI build

The normal WinUI build creates a `3.0.0-dev` package. Check its freshness before
distributing it: the current default `build.cmd` path packages after building
`dxaml\Microsoft.UI.Xaml.sln`, then builds `controls\MUXControls.sln`. The final
controls DLL can therefore be newer than the package.

After a successful build, refresh the package from the completed packaging
outputs with the repository's normal packaging entry point:

```powershell
Set-Location D:\x2
.\initrun.ps1 .\pack.component.cmd /version 3.0.0-topborder.269fdadf6
```

This packages existing outputs; it does not rebuild the product. The package goes
to `PackageStore`. Replace the version suffix for another build. A full
`build.cmd /version <version>` is also supported when a rebuild is needed.

The public WinUI checkout's packaging script internally uses
`-UseDependencyOverrides`. Despite its name, this is the repository's existing
public-build default: it obtains the Foundation version from `eng\Versions.props`
and the Base/InteractiveExperiences requirements from that Foundation package.
Do not substitute component versions by hand. Compare the generated nuspec with
the original package when refreshing it.

### Reused package names and cache identity

A different local package with the same `3.0.0-dev` version gets a different
content-based cache key. ReproStudio hashes package bytes, the Runner base, the
SDK/runtime selection, architecture, and any native payload. It also verifies
cached file hashes before reuse.

A unique version is not required to invalidate this cache. It is useful for
humans and for ordinary NuGet consumers that cache by package ID/version.
Keep a package snapshot in the bundle: another WinUI build can overwrite the
original `PackageStore\...\3.0.0-dev.nupkg`.

## Copy and run

Copy the entire distribution folder, or extract the zip, on the target:

```powershell
.\run-fixed.cmd
.\run-fixed.cmd my-repro.cs
```

The launcher sets `REPROSTUDIO_CACHE` relative to itself and pins the bundled
package with `--sdk match --payload none`. Do not launch `ReproStudio.exe`
directly and expect it to discover this private package or adjacent cache.

For package-only runs, **remove any `// wasdk:` header from the repro**.
`--winui` does not erase a file's WASDK selection. Keeping that header requests a
combined graph, which is different from the graph cached by this command.
Likewise, do not select a different SDK/runtime in the UI while offline unless
that selection was also prepared.

The prepared cache needs no package downloads. Logs and IPC still use the target
user's temporary directory. Repros can themselves use the network; this bundle
does not disable application networking.

## Verified top-border bundle, September 30, 2026

| Item | Value |
|---|---|
| WinUI checkout | `D:\x2` |
| WinUI commit | `269fdadf6892eb5eb06a4854ee8545ecad81ead8` |
| WinUI configuration | amd64chk |
| ReproStudio checkout | `D:\winui-repro-studio`, based on `a877b176feb02b8e9cfeb04110bb0928e4c967a5` |
| ReproStudio configuration | Release x64 |
| Package | `Microsoft.WindowsAppSDK.WinUI.3.0.0-topborder.269fdadf6.nupkg` |
| Package SHA-256 | `0D68D94F083B595C6D3875217418ECB24D36F577DD8BA79037E48AD69054B53B` |
| Output root | `D:\winui-repro-studio\out\RS5-WinUI-269fdadf6-20260930` |

The original `3.0.0-dev` package contained the current core WinUI DLL and managed
projection, but its `Microsoft.UI.Xaml.Controls.dll` did not match the completed
build. Packaging was refreshed without recompiling or changing the dependencies.
The exact command used was the lower-level equivalent of the packaging entry
point above, without installing the resulting package into the development cache:

```powershell
Set-Location D:\x2
.\initrun.ps1 .\build\nuspecs\build-nupkg.ps1 `
    -PackageRoot D:\x2\BuildOutput\packaging\Debug `
    -OutputDir D:\x2\PackageStore `
    -VersionOverride 3.0.0-topborder.269fdadf6 `
    -Nuspec Microsoft.WindowsAppSDK.WinUI.nuspec `
    -UseDependencyOverrides
```

**Result: passed.** The refreshed package's core, controls, phone, and managed
WinUI DLL hashes matched the completed product outputs. Its declared dependencies
were identical to the original package. The provisioned graph selected:

| Component | Version |
|---|---|
| Microsoft.WindowsAppSDK.Base | 2.0.3-experimental1 |
| Microsoft.WindowsAppSDK.Foundation | 2.0.19-experimental |
| Microsoft.WindowsAppSDK.InteractiveExperiences | 2.0.11-experimental |
| Microsoft.Web.WebView2 | 1.0.3719.77 |

ReproStudio's `pack.ps1` previously required `-Preprovision` alongside
`-LocalWinUi`. It now accepts the complete package alone, preprovisions that graph,
and creates a package-only launcher. Existing explicit-baseline packing remains
available. Launchers explicitly select matched APIs to agree with the prepared
cache.

The bundle was prepared with:

```powershell
Set-Location D:\winui-repro-studio
.\pack.ps1 -Platform x64 -Configuration Release `
    -LocalWinUi D:\x2\PackageStore\Microsoft.WindowsAppSDK.WinUI.3.0.0-topborder.269fdadf6.nupkg `
    -OutputRoot D:\winui-repro-studio\out\RS5-WinUI-269fdadf6-20260930 `
    -NoZip
```

**Result: passed.** The host and Runner built with zero warnings and errors. The prepared
cache contained the matching core, controls, and managed WinUI binaries.
Packing was also run with `-Preprovision 2.2.0` in a separate
`out\verify-pack-269fdadf6-20260930` folder: **passed**, with two cached runners and
the stock, fixed, and payload launchers. That comparison cache is not part of the
delivered package-only bundle.

### Bundled ECITB repro and final archive

The existing `investigations\ecitb-8948\ecitb-visual.cs` pins WASDK 2.3.1.
The bundle has a separate `ecitb-local.cs` copy with that header replaced by
`// sdk: match`. Its launch-hook log now uses the current name,
`AlignTitleBarTopBorderBehavior`; the numeric change ID remains 8948.
The source investigation and its existing edits were left unchanged.

`run-ecitb.cmd` selects this copy through the private-package launcher:

```bat
@echo off
rem Runs the ECITB visual repro against the bundled local WinUI package.
call "%~dp0run-fixed.cmd" "%~dp0ecitb-local.cs" %*
```

Run `.\run-ecitb.cmd` on the target for the visual comparison controller and its
subject window. The repro enables change 8948 before XAML starts. Leave
**No DWM call** selected to examine WinUI's own behavior without another DWM call
from the repro.

The updated docs and a `BUILD-INFO.txt` provenance record were copied into the
staged folder. The final archive was created after those additions:

```powershell
$bundle = 'D:\winui-repro-studio\out\RS5-WinUI-269fdadf6-20260930\ReproStudio-x64'
[IO.Compression.ZipFile]::CreateFromDirectory(
    $bundle, "$bundle.zip", [IO.Compression.CompressionLevel]::Optimal, $true)
```

The zip includes the `ReproStudio-x64` top-level folder. Copy it as a unit;
copying only the executable or the `.nupkg` is not an offline deployment.

### RS5 offline startup check

The bundle was zipped, copied through PowerShell Direct, and extracted under
`C:\repro\RS5-WinUI-269fdadf6-20260930` on VM `rs5`. The VM had an unlocked
interactive console desktop. An interactive scheduled task launched the app;
launching GUI code directly inside a remoting session is not equivalent.

For this check, a copy of `samples\hello.cs` was placed in a validation directory
with an empty `empty-feed` folder and this `nuget.config`:

```xml
<configuration>
  <packageSources>
    <clear />
    <add key="empty-offline-feed" value=".\empty-feed" />
  </packageSources>
</configuration>
```

The task ran:

```powershell
.\ReproStudio-x64\run-fixed.cmd .\validation\hello.cs `
    --headless --no-watch --screenshot .\validation\hello.png
```

**Result: passed**, exit code 0. The log reported `Verified cached API`, no package
download cache was created, and the image was a nonblank 752 by 486 pixels.
The footer identified the native DLL from WinUI commit `269fdadf6`.

RS5 cannot use the Runner's HWND-based Windows.Graphics.Capture path, which
requires Windows 10 1903. It explicitly fell back to `RenderTargetBitmap`.
This checks startup, snippet compilation, and XAML rendering, **not DWM border
pixels**. Use a visible desktop and screen capture for a top-border comparison.

The temporary scheduled task was removed after the run. The offline-only NuGet
configuration is confined to the validation directory, not shipped as the
bundle's feed configuration.

The same empty-feed check was repeated with the bundle's `ecitb-local.cs`:
**passed**, exit code 0, cached runner reused, and a nonblank XAML snapshot.
The isolated Runner log confirmed:

```text
OnProcessLaunch: Enabled XamlChangeId.AlignTitleBarTopBorderBehavior (8948).
Subject created.; Window.ExtendsContentIntoTitleBar; ECITB=True; DWM margins: never called
```

Here, "never called" reports calls made by the repro, not by WinUI. This startup
check does not establish how DWM produces the top-border pixels.
