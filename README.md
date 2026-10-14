# ReproStudio

A small tool for reproducing WinUI / Windows App SDK bugs. Run one `.cs` file,
edit it, and save to refresh a live preview. Change the runtime version or drop
in a private DLL without rebuilding the tool.

Pick a **WinAppSDK** version; WinUI and both runtimes follow it by default.
Without a version, WinAppSDK uses the latest stable release. Or choose a
**WinUI SDK** version or local package and let its dependencies select the stack:
`--winappsdk from-winui --winui-sdk <version-or-package>`.
The Runner's resizable, modeless **Versions** window starts with those simple
choices and leaves the preview usable. **Build with** chooses **WinAppSDK** or
**WinUI**. **Use a different runtime** reveals **Run with**, which chooses
**WinAppRuntime** or **WinUI** independently. WinUI selections determine their
companion packages through NuGet dependencies. Version entries show the original
publication month when available and mark the latest stable release on its concrete version. See the
[SDK/runtime guide](docs/guide.md#sdkapi-and-runtime) for compatibility repros.

## Run from source

On **Windows 10 1809 or newer**, install the
[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
From this checkout's root:

```powershell
dotnet run
```

This builds the host **and** Runner, then opens the hello sample. Look for
**Edit and save** in the console, change the heading in that file, and save.
**Ctrl+C** stops the session. No Visual Studio or `winapp` setup needed.

To run a source file directly, pass host arguments after `--`:

```powershell
dotnet run -- samples\hello.cs
dotnet run -- samples\cswin32.cs --headless --no-watch --payload none
```

The second command saves `ReproStudio.png` in the working directory and exits.
The console names the capture backend and reports any XAML-only fallback.

## Run a portable bundle

Unzip a bundle, open PowerShell in its folder, and run:

```powershell
.\ReproStudio.exe
```

The target machine needs **no SDK, .NET, or Windows App SDK installation**.
First use downloads the selected runtime; later runs reuse the cache.
Developer Mode is only needed for `--packaged`. To make a bundle from source,
run `.\pack.ps1`.

### Take a local WinUI build offline

Pass the complete WinUI package. ReproStudio reads its declared dependencies,
prepares matched managed APIs and native binaries, and includes the cache:

```powershell
.\pack.ps1 -LocalWinUi D:\x2\PackageStore\Microsoft.WindowsAppSDK.WinUI.3.0.0-dev.nupkg
```

Copy the resulting folder or zip, then run `run-fixed.cmd`. No separate WASDK
version or dependency overrides are needed.
See [Local WinUI builds on RS5](docs/offline-local-winui.md) for the full recipe,
package freshness checks, cache identity, and the verified top-border build.
See [Faster, safer offline bundles](docs/offline-bundle-improvements.md) for
next-run shortcuts and proposed automation.

These paths use the same host-and-Runner workflow:

[![The host watches a repro file while the WinUI Runner displays its UI and log.](docs/images/workflow-overview.png)](docs/guide.md#run-it-change-it-keep-the-pixels)

## Next steps

```powershell
dotnet run -- --list                 # available runtime versions
dotnet run -- --help                 # host options
dotnet run -- --doctor               # diagnose setup problems
.\tools\smoke.ps1                    # exercise the source-to-bundle workflow
```

In a bundle, replace `dotnet run --` with `.\ReproStudio.exe`.
The smoke script is for source checkouts.
Press **V** while watching to list versions without closing the preview.
The first source build and uncached runtime provisioning need NuGet access.

**Only run repros you trust.** Their C# runs with your permissions, with no sandbox.

[Guide and visual walkthrough](docs/guide.md) |
[Samples and file format](samples/README.md) |
[Code map and internals](docs/how-it-works.md)
