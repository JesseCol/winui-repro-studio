# ReproStudio guide

Everything past the quick start: taking it to another machine, testing your own
builds, and writing repro files.

Back to the [README](../README.md).

## Pick a task

| I want to... | Go here |
|---|---|
| Run or change the tool from source | [Build and run](#build-and-run-from-source) |
| See the edit/save loop | [Visual walkthrough](#run-it-change-it-keep-the-pixels) |
| Choose APIs and native runtime separately | [SDK/API and runtime](#sdkapi-and-runtime) |
| Pin, edit, or switch runtime from the preview | [Runner toolbar](#runner-toolbar) |
| Test a private DLL | [DLL or payload folder](#test-a-private-build-the-payload-folder) |
| Save a screenshot | [Headless runs and screenshots](#headless-runs-and-screenshots) |
| Diagnose a failed run | [Troubleshooting](#when-something-fails) |
| Find the code behind a feature | [Code map](how-it-works.md#where-to-change-what) |

## Run it. Change it. Keep the pixels.

One file, two windows. The command window picks the runtime and watches your
file. The WinUI Runner draws it. Here's the whole loop.

### 1. Run a copy

From the built or unzipped folder containing `ReproStudio.exe`:

```powershell
Copy-Item samples\cswin32.cs workflow-demo.cs
.\ReproStudio.exe workflow-demo.cs --payload none
```

From the repository root, the same loop is `dotnet run -- samples\cswin32.cs
--payload none`. Use `--` to separate host arguments from `dotnet run` options.

[![Top: the real host console runs workflow-demo.cs on WASDK 2.2.0 and watches for edits. Bottom: its WinUI Runner shows the CsWin32 sample, window measurements, log, and loaded WinUI version.](images/workflow-overview.png)](images/workflow-overview.png)

*Two separate, real captures stacked for reading, not a desktop screenshot.
Full-size originals: [command window](images/workflow-host.png) /
[Runner](images/workflow-runner.png).*

Read from top to bottom: **wasdk** is the selected package version; **running**
names the Runner PID; **Edit and save** points to your file. The Runner's footer
shows the native WinUI version actually loaded, which is a different version number.

Try moving or resizing the Runner, then click **Refresh**. This sample uses
generated Win32 bindings for `GetWindowRect` and `GetDpiForWindow`. Its new
measurements appear in both the repro and the log.

### 2. Save an edit, not a new process

In `workflow-demo.cs`, change the heading `Generated Win32 bindings` to
`Saved. Same window.` and add `// theme: Light` near the top. Save the file.
No second launch command. No rebuild.

<details>
<summary>See the live change: new heading, Light stage, same window handle</summary>

[![The same Runner after saving, with the heading Saved. Same window. and a Light repro stage. HWND 0x10C01BC is unchanged; the log and native version footer remain visible.](images/workflow-reload-runner.png)](images/workflow-reload-runner.png)

*The heading and stage theme changed. The HWND stayed `0x10C01BC`, and the
Runner PID stayed `10204`. Only the repro stage switches to Light; the
Runner's log keeps its own theme.*

The [host's reload capture](images/workflow-reload-host.png) shows **pushed**,
not another launch.

</details>

Ordinary XAML and C# edits update in place. A launch-time change, such as
another `// winappsdk:` version, instead prints **relaunching** and starts the
matching Runner.

### 3. Save a PNG without the pop-up

Press **Ctrl+C** to stop the live session, then run:

```powershell
.\ReproStudio.exe workflow-demo.cs --headless --no-watch --payload none `
    --screenshot workflow.png
```

The Runner renders while its window stays cloaked and saves `workflow.png`
in your current directory. The host reports the capture backend and stops
the Runner. No visible preview to dismiss.

<details>
<summary>See the real command, completion, and saved PNG</summary>

[![The actual headless command and output: workflow.png saved using Windows.Graphics.Capture, followed by Headless runner stopped.](images/workflow-headless-host.png)](images/workflow-headless-host.png)

*This run used **Windows.Graphics.Capture** and exited successfully. The
console names the output path and confirms that the hidden Runner stopped.*

[![The unmodified PNG saved by the cloaked Runner: the edited Light-themed repro, native frame, log, and version footer. This is an image file, not a visible open window.](images/workflow-headless-result.png)](images/workflow-headless-result.png)

*Above is the saved file, not an open window. This one-shot run used a new
Runner at its default size, so its HWND and measurements differ from the live run.*

</details>

Check your own backend line: `Windows.Graphics.Capture` captures the window;
a reported `RenderTargetBitmap` fallback captures only XAML. See
[headless runs and screenshots](#headless-runs-and-screenshots) for the limits.

Capture setup: a disposable copy of `samples\cswin32.cs`, a warmed stock cache,
and compact live windows. For clean demo paths, these processes used
`REPROSTUDIO_CACHE=out\guide-capture-astra\cache` and
`TEMP`/`TMP` under `out\guide-capture-astra\temp` (absolute paths under this
checkout). You don't need those settings. Your paths, PIDs, handles, and
version numbers will differ.

## Runner toolbar

The repro content starts at the top of the client area. A bordered built-in
control section sits below it, with the toolbar at the top of that section.
These controls are outside your repro's XAML:

- **Pin** toggles Windows' actual always-on-top state. It is a user preference,
  not repro content: saves and legacy `// topmost:` comments do not affect it.
  The last saved choice is shared across Runner versions and launches in
  `<cache-root>\runner-preferences.json`. The default cache root is
  `%LOCALAPPDATA%\winui-repro-app`; `REPROSTUDIO_CACHE` can isolate it.
  `--clear-cache` does not delete this preference. Headless Runners stay
  non-topmost without changing the saved choice.
- **Open in VS Code** opens the original `.cs` path printed by the host, including
  the bundled hello sample when no file was specified. By default, it launches
  stable VS Code in a **new window**, equivalent to `code -n`. VS Code must be
  installed in its standard user/system location, registered under App Paths,
  or have `Code.exe` on PATH. The tool launches that executable directly, not
  `code.cmd`. The button label changes when you choose another editor.
- **Settings** chooses stable VS Code or a custom editor. For a custom editor,
  enter or browse to its absolute `.exe` path. Put each argument on its own line,
  including exactly one standalone `{file}` line. Each line is passed literally:
  do not add shell quoting or embed `{file}` in another argument. Spaces and empty
  lines are preserved, and `{file}` becomes the original source path as one
  argument. Shells and script hosts are not supported. Save persists the choice
  in the same `runner-preferences.json` as Pin; Cancel changes nothing. Missing
  files, invalid settings, and launch failures show errors rather than falling
  back to a different editor. Only configure editors you trust.
- **Versions** opens a resizable, modeless window.
  You can keep using the preview while it is open. Under **Build with**, **WinAppSDK** selects
  a release with its included WinUI; **WinUI** selects a WinUI SDK
  version or full local `.nupkg` and uses its declared dependencies for the rest
  of the stack. Both runtimes match the selected SDKs. For a compatibility repro,
  turn on **Use a different runtime** and select either a **WinAppRuntime** release or
  a **WinUI Runtime** package. A WinUI selection determines its companion
  packages through NuGet dependencies, with no separate WinAppSDK or
  WinAppRuntime version editor on that side. Then **Save and restart**.
  Local package contents determine cache identity. Package sources are not watched.

Clicking **Versions** again brings the existing window forward without resetting
your draft. Build and runtime choices appear in a flat, vertically stacked form.
**Save and
restart** and **Close** stay available below the scrolling content.
Closing with unsaved version changes asks before discarding them. The window
closes when its preview closes, including during a successful restart.

Suggestions list concrete versions, such as **1.0.0 (November 2021)**, and append
**latest stable** to the newest stable release. Dates come from the package
source's NuGet publication metadata. The Microsoft public package proxy reports
when it ingested a package, not when that package was released; for this proxy,
the host obtains the original publication dates from NuGet.org instead.
Entries without a known original date omit it. If that lookup fails, versions
remain available and the window reports that dates could not be checked.
There is no separate Latest stable entry. A saved `latest` policy displays its
resolved suggestion without silently pinning the source; selecting a version
explicitly pins it. Loaded versions remain separate from proposed choices.
You can type a version not in the suggestions or browse to a full local WinUI
package. The prerelease suggestions filter does not change the host's
`--prerelease` resolution policy.

For ordinary repros, choose a WinAppSDK version and leave **Use a different runtime** off.
Turn it on for a compatibility repro. Selecting WinAppRuntime
uses its included WinUI; selecting WinUI Runtime uses that package's dependencies.
Changing the build package family preserves an independent runtime selection.
Switching package families retains each family's draft and does not prompt.
Existing explicit mixed CLI/header choices remain visible as custom summaries,
not editable companion versions or silently simplified selections. Replacing
those choices with a simple family requires confirmation.
Bundled SDK APIs and matching the SDK to a runtime remain advanced CLI choices.
Bundled APIs cannot take a WinUI SDK override.
The command-line section copies all four canonical version arguments, including
explicit defaults so conflicting source headers cannot change their meaning.
Package paths are quoted for PowerShell. Other launch options, such as payload
and package identity, are unchanged.
See [SDK/API and runtime](#sdkapi-and-runtime).

Closing, searching, filtering, and changing selections do not save or restart.
On Save and restart, the watching host uses the repro's `nuget.config` and prepares the
pair before changing the source or stopping the old preview. It removes every
leading SDK/runtime header, including legacy aliases, and writes all four
choices into the **original repro**. `match` records a runtime that follows its
SDK; `default` records the included WinUI SDK.
Other comments/code, BOM and newline style stay intact.
UTF-8 and BOM-marked UTF-16/UTF-32 are supported; undecodable files are rejected,
not silently converted. If the source changed since that preview was sent,
changes during preparation, or cannot be written, the operation fails with a
retry message. If the preview refreshes while Versions is open, the window marks
its draft as out of date and disables saving it. **Reload choices** uses the latest
preview's choices and asks before replacing an edited draft. It does not merge
the old draft into the new source.
Source commit uses a brief exclusive file lock; an editor may need to retry a save
that happens at exactly that instant.

Accepting a choice deliberately retires all four startup SDK/runtime overrides
and their legacy aliases for that host session, so new headers win on later saves.
Command-line overrides still work on a new launch. Other options,
including payload and package identity, keep their existing semantics. The
footer always reports the native WinUI DLL actually loaded, not a pending choice.

Runtime changes need a live watching host and are disabled with `--no-watch`
or after the host exits. Pin, Open, and Settings still work in a visible one-shot
Runner. Pin and editor saves merge independently across Runner windows, so
changing one does not erase another window's saved choice. Open and Settings
read the latest saved editor preference. Toolbar errors have their own message area and log entries; they do not
replace a repro's render error.

## Take it to another machine

```powershell
.\pack.ps1
```

That produces `out\packages\ReproStudio-x64.zip` and the directly copyable
`out\packages\ReproStudio-x64\` folder. Use `-PackageName issue-1234` to give
a bundle a specific name. Unzip or copy it anywhere on the target machine and
run it. The bundle includes the samples, this `docs` folder, and `README.md`, so
the guide and its relative links are available offline:

```powershell
.\ReproStudio.exe
```

The target machine needs **nothing installed** - no SDK, no .NET runtime, no
Windows App SDK runtime. It does need internet on first use, because packages are pulled
from NuGet on demand. The tool's floor is **Windows 10 1809 (build 17763)**.
A selected SDK/runtime or the APIs in your repro can require a newer OS.

If something doesn't work, ask it:

```powershell
.\ReproStudio.exe --doctor
```

That prints the OS build, whether it clears the 17763 floor, where the base runner
came from, what's in the cache, and whether Developer Mode is on.

## CLI options

```powershell
.\ReproStudio.exe [file.cs] [options]
```

From a source checkout, use `dotnet run -- [file.cs] [options]` instead.
For example, `dotnet run -- --help` shows the host's help; `dotnet run --help`
shows the .NET SDK's help.

Without a file, launch commands use `samples\hello.cs` relative to the executable,
not the working directory. For example, `.\ReproStudio.exe --winappsdk 2.2` opens the
default sample on that version. `--help`, `--list`, and `--doctor` remain
standalone commands and do not launch a preview.

| Option | What |
|---|---|
| `--winappsdk <version\|latest\|from-winui\|match\|base>` | APIs to compile against. Default: `latest` stable SDK. `from-winui` uses the WinUI SDK package's dependency graph. An explicit version pins the SDK. Advanced: `match` follows the runtime; `base` retains bundled APIs. Legacy alias: `--sdk`. |
| `--winui-sdk <ver\|path>` | WinUI SDK managed APIs: a published version or full local `.nupkg`. Default: inherit the selected WinAppSDK graph. Combine with `--winappsdk from-winui` to let this package choose the stack. |
| `--winapp-runtime <version\|match\|latest\|from-winui>` | Native implementation. Default: `match` WinAppSDK. A version or `latest` selects it independently. `from-winui` uses the WinUI Runtime package's dependency graph. Partial versions are accepted. Legacy alias: `--wasdk`. |
| `--winui-runtime <ver\|path\|match\|runtime>` | Native WinUI implementation. Default: `match` WinUI SDK. Use `runtime` for WinUI supplied by WinAppRuntime, or select a version/local `.nupkg`. Legacy alias: `--winui`. |
| `--payload <path>` | Copy one native `.dll`, or the files in a directory, over the runner. A DLL path excludes sibling files. `none` disables it. |
| `--packaged` / `--unpackaged` | Force package identity on or off. |
| `--prerelease` | Include prerelease versions when resolving and listing. |
| `--headless` | Cloak the Runner and save `ReproStudio.png` in the invoking working directory after each render. |
| `--screenshot <path.png>` | Choose a screenshot path, relative to the invoking working directory. Also works without `--headless`. |
| `--results <path.jsonl>` | Create a new incremental structured-results journal, relative to the invoking working directory. Existing files are not overwritten. |
| `--timeout <seconds>` | Opt-in maximum time for rendering, `ProbeAsync`, and capture. No timeout by default, so debugger pauses do not kill the Runner. Ignored with `--wait-for-debugger`. |
| `--wait-for-debugger` | Wait for a managed or native debugger before Runner initialization. Print the PID on every launch. Disable request timeouts so breakpoints do not kill the Runner. |
| `--no-watch` | Skip watching. A probe waits for completion and stops the Runner. An interactive visible repro remains open. |
| `--provision-only` | Prepare the runner, then exit without launching. Warms the cache. |
| `--clear-cache` | Delete provisioned runners first (downloads are kept). |
| `--list` | List available WASDK versions and exit. |
| `--doctor` | Print environment diagnostics and exit. |

Set `REPROSTUDIO_CACHE` to move downloads and provisioned runners off
`%LOCALAPPDATA%`.

While it's watching, saving the file pushes the change. Editing a *launch-time*
header key (`winappsdk`, `winui-sdk`, `winapp-runtime`, `winui-runtime`,
their legacy aliases, `payload`, `packaged`, `dpi`) re-provisions and relaunches
instead. If the runner dies on its own, the console says so and prints whatever
the runner appended to its crash log.

Ctrl+C stops the runner and unregisters the package.

To debug startup or repro code, run:

```powershell
dotnet run -- samples\hello.cs --wait-for-debugger
```

Attach Visual Studio or WinDbg to the **Runner PID** printed by the host, not
the host PID. Set breakpoints, then continue execution. The Runner waits before
COM wrappers, `OnProcessLaunch`, and WinUI initialization. This also works with
`--packaged`, `--headless`, and `--no-watch`. Request timeouts stay disabled for
the session, including after attachment. Each relaunched Runner waits again and
gets a new PID; saving a live edit in the same process does not wait again.

Package identity is shared per Windows user, so only one host can own packaged
mode at a time, even with separate caches. A second host reports the conflict
and falls back to unpackaged mode without replacing the first registration.

Press **V** in the watching console to list WASDK versions without restarting
the preview. Copy a listed version into the file's `// winappsdk:` header and save.
The shortcut uses that repro's NuGet configuration and the launch's
`--prerelease` setting. Successful lookups are reused for the session.

The full **Edit and save** path is printed after startup, version lists, and
reloads, so the file to edit stays easy to find. A slow or failed version lookup
does not stop the preview or prevent edits from being pushed.

With redirected console input, use `.\ReproStudio.exe --list` in another
terminal instead. Add `--prerelease` to include previews. Neither shortcut changes
the repro file for you, and an explicit `--winappsdk` argument still overrides its header.

## SDK/API and runtime

There are four choices, arranged into two independent package graphs:

| Choice | Controls |
|---|---|
| **WinAppSDK** | The broader managed API graph C# compiles against and the Runner loads. |
| **WinUI SDK** | WinUI managed API package: an optional override, or the root of the graph with `from-winui`. |
| **WinAppRuntime** | The broader native implementation graph. |
| **WinUI Runtime** | WinUI native override, or the root of the native graph with `from-winui`. |

WinAppRuntime selects the WinAppSDK package version that supplies the native
graph, not a DLL file version. The Runner also shows the loaded WinUI DLL version.

Choose the SDK version. The runtimes match it automatically:

```powershell
dotnet run -- my-repro.cs --winappsdk 2.2.0 --payload none
```

Or choose a WinUI SDK package and let its dependencies choose the SDK stack.
Both runtimes use the same graph by default:

```powershell
dotnet run -- my-repro.cs --winappsdk from-winui --winui-sdk 2.2.1 --payload none
dotnet run -- my-repro.cs --winappsdk from-winui --winui-sdk D:\build\private-winui.nupkg --payload none
```

This resolves the package's declared dependency ranges, not the latest
WinAppSDK or a release with a similar version number. Some WinUI packages depend
on individual SDK components without a `Microsoft.WindowsAppSDK` metapackage.
Those selections are reported as a **component graph**, not a made-up
WinAppSDK version. The complete graph supplies both managed APIs and matching
native files. Independent WinUI Runtime selection can likewise start its own
dependency graph without requiring an arbitrary WinAppRuntime anchor:

```powershell
dotnet run -- my-repro.cs --winappsdk 2.2.0 `
    --winapp-runtime from-winui --winui-runtime D:\build\private-winui.nupkg --payload none
```

`from-winui` requires an explicit WinUI package on that side. Both dependency-led
graphs honor the package's declared ranges, including upper bounds. They never
silently use the bundled SDK or the latest WinAppSDK as a companion.

For a compatibility repro, choose the API surface explicitly:

```powershell
dotnet run -- my-repro.cs --winappsdk 2.2.0 --winapp-runtime 2.1.3 --winui-runtime runtime --payload none
```

Select the WinUI component versions independently too:

```powershell
dotnet run -- my-repro.cs --winappsdk 2.2.0 --winui-sdk 2.2.1 `
    --winapp-runtime 2.1.3 --winui-runtime 2.1.0 --payload none
```

Or keep all four choices in the file:

```csharp
// winappsdk:      2.2.0
// winui-sdk:      2.2.1
// winapp-runtime: 2.1.3
// winui-runtime:  2.1.0
```

The selected SDK determines which APIs **compile**. Calling an API absent from
the older native runtime can still fail at runtime. With an older SDK and newer
runtime, the opposite applies: an API absent from the chosen managed surface
remains a compile error.

The defaults are `winappsdk: latest`, `winui-sdk: default`, and `match` for
both runtimes. `--prerelease` includes previews when resolving `latest`.
Changing the SDK also changes any runtime still set to `match`.
Choosing a different WinAppRuntime does not change WinUI Runtime while the latter
is set to `match`: it still follows WinUI SDK. Use `winui-runtime: runtime`
to take both native implementations from the selected WinAppRuntime instead.

The advanced `--winappsdk match` matches the selected runtime graph, including
a WinUI Runtime package selection. A `--winui-sdk` override instead resolves a
managed graph with that WinUI SDK package and the matched WinAppRuntime selection.
An explicit WinAppSDK version follows its own graph unless WinUI SDK overrides it.
If a standalone WinUI Runtime graph does not identify a WinAppRuntime
metapackage, match plus a WinUI SDK override needs an explicit WinAppRuntime
or WinAppSDK version. The host rejects the ambiguity instead of picking a base SDK.

Both WinUI selectors accept published package versions or local `.nupkg` paths.
For example, compile against a private WinUI build but keep the runtime stock:

```powershell
dotnet run -- my-repro.cs --winappsdk 2.2.0 --winui-sdk D:\build\private-winui.nupkg --winui-runtime runtime --payload none
```

Use `--winui-runtime` independently to run private native files instead. An
explicit WinAppRuntime plus WinUI Runtime selects a combined native graph;
using the advanced runtime-first `--winappsdk match` without WinAppRuntime lets
the WinUI Runtime package's dependencies choose the stack.

`--winappsdk base` explicitly uses the managed APIs shipped
in `runner-base`, preserving the original native-only-overlay behavior. It is an
escape hatch, not an automatic fallback after a failed SDK selection.
Base cannot be combined with a WinUI SDK override. A WinUI SDK package must contain
dependency metadata and executable managed projections; a shape-only native
archive is not an SDK. Dependency ranges and the Runner's own API requirements
can reject a combination before launch. Independent choices do not make every
combination compatible.

The canonical file headers use the same names as the flags. Existing `sdk`,
`wasdk`, and `winui` headers remain aliases. If a header and its alias both appear,
the first one wins. Relative WinUI package paths resolve next to the repro file.
`winui-sdk: default` selects the included WinUI SDK.
`winapp-runtime: default` and `winui-runtime: default` are aliases for `match`.

These are **Windows App SDK/API** versions, not versions of the .NET SDK or C#
language. Provisioning uses package assets; the target machine does not need
MSBuild or an installed .NET SDK. Each pair uses a separate Runner process and
cache identity. Unsupported combinations fail visibly instead of substituting
another API surface.

The base Runner binary still has a build-time SDK. That is distinct from the
managed SDK/API payload selected for a run and from the native runtime reported
by the WinUI footer.

## When something fails

Start with the environment report:

```powershell
# Source checkout:
dotnet run -- --doctor
# Portable bundle:
.\ReproStudio.exe --doctor
```

The host prints the repro path, chosen runtime, base Runner, and log path.
Read those before guessing which copy is running.

| Symptom | What to check |
|---|---|
| A host option shows .NET help or behaves strangely | Put host arguments after `--`: `dotnet run -- samples\hello.cs --winappsdk 2.2`. |
| No preview, or a compile/XAML error | Keep the sample's class wrapper and `const string Xaml` literal. Read the error panel and printed Runner log. |
| The Runner is missing or seems stale | From source, use `dotnet run` without `--no-build`. For a bundle, re-extract the complete archive. |
| NuGet cannot be reached | Prepare the exact SDK/runtime pair online first. An unchanged cached pair can run offline; creating a new pair may need dependency-version lookups even if some packages are cached. |
| A private fix seems to affect a stock run | Check the printed payload path. Use `--payload none` for the stock baseline. |
| A new API gives a compile error | Check the SDK/API choice, not just the native runtime. A runtime DLL cannot add members to an older managed projection. |
| Packaged mode fell back | The warning names the actual mode. `--doctor` checks identity assets and Developer Mode; do not treat fallback as a packaged result. |

Saving a corrected file retries the preview. There is no need to restart the
host for an ordinary bad edit.

## Headless runs and screenshots

From the repository root:

```powershell
dotnet run -- samples\cswin32.cs --headless --no-watch --payload none
```

This cloaks the real Runner window, saves `ReproStudio.png` in the current
working directory, then stops the Runner. The PNG is not written beside the
executable or repro unless that happens to be the working directory. The CLI
prints the absolute image path, capture method, and Runner log path.

To keep watching, omit `--no-watch`. The initial render and each saved edit
produce a new image at the same path. Ctrl+C stops the hidden Runner.
To choose a path, add `--screenshot captures\bug.png`; relative paths are
resolved by the CLI, which creates missing parent folders, so packaged launches
use the same location.
`--screenshot` also works with a visible Runner. With visible `--no-watch`,
the CLI waits for the image but leaves the window open.

The preferred backend is **Windows.Graphics.Capture**, targeting the main
Runner HWND while it stays cloaked. This captures the composed window, including
the native frame when supplied by Windows; it does not re-render the XAML tree.
If it is unsupported or fails, the Runner reports the reason
and tries **RenderTargetBitmap** on the Runner's XAML root instead. A fallback
is labeled in the console and log: it is not presented as a full window capture.
Failure to write the requested file is an error, not a reason to silently
choose another folder. PNGs are replaced atomically after capture completes.

### Know which image you got

The completion line names the backend:

```text
screenshot: C:\my-repro\ReproStudio.png (Windows.Graphics.Capture)
```

| Backend | What the PNG contains |
|---|---|
| `Windows.Graphics.Capture` | The composed main Runner window, including its frame where available. Separate windows are not automatically combined into the image. |
| `RenderTargetBitmap` | A XAML-only snapshot. The console also explains why WGC could not capture it. This is not equivalent evidence for a native/composition bug. |

Render failures are reported even if the error panel can be captured.
One-shot capture returns `1` for render/capture failure,
an early crash, or no completed result within the configured timeout. An older PNG may
remain after a failed capture; the CLI will not report it as a new success.
Watching stays alive after a bad edit so saving a correction can recover.

Errors, fallback reasons, and calls to `Log(...)` also go to the existing
Runner log, not a new log in the working directory:

```powershell
Get-Content "$env:TEMP\winui-repro-app\runner.log" -Tail 50
```

Use a different `--screenshot` path for each concurrent run so their images
do not overwrite each other.

### Capture limits

- HWND-based Windows.Graphics.Capture needs Windows 10 1903 or newer.
  Windows 10 1809 uses the explicitly reported XAML fallback.
- RenderTargetBitmap captures the preview, error panel, log, and footer, but
  excludes the native frame, disconnected popups, and unsupported non-XAML content.
- A window capture is not necessarily identical to final desktop pixels.
  For DWM frame, border, transparency, or foreground/focus investigations,
  use a visible run and an actual desktop capture.
- Headless cloaks the main Runner HWND, not additional windows that arbitrary
  repro code creates or shows in `OnProcessLaunch`. It is not a sandbox.
- Cloaked does not mean a desktop-free rendering service. A working graphical
  session is still needed; disconnected or non-rendering VM sessions can fail.
- Images are taken after render requests, not continuously as animations,
  asynchronous work, or interactions change the app.

**Known issue:** WGC can occasionally return the previous scene after a headless
live reload, even with a successful, current request ID. Inspect the actual PNG
before using it as evidence. The smoke script checks pixel changes across repeated
saves; `-RequireWgc` also prevents a XAML-only fallback from passing that check.
This capture issue remains a separate follow-up.

## Test a private build: the payload folder

Provisioning assembles the base Runner, selected managed SDK/API files, and
selected native runtime. A private payload adds one more copy on the end.
Point directly at a rebuilt native DLL:

```powershell
.\ReproStudio.exe samples\hello.cs --payload D:\my-winui-build\Microsoft.ui.xaml.dll
```

Only that DLL is copied into the prepared runner's root folder, keeping its name.
Other files in its source folder are not copied. This lets you select a DLL
directly from a repository's build output.

For multiple native files or resources, use a curated folder instead:

```powershell
.\ReproStudio.exe samples\hello.cs --payload D:\my-winui-build
```

Native files in that folder win over stock files of the same name. Files keep
their relative paths, so a subfolder like `Microsoft.UI.Xaml\` (the themes
directory) works the same as a loose DLL.

Three ways to point at one, in priority order:

| How | Example |
|---|---|
| `--payload <path>` | `--payload D:\my-winui-build\Microsoft.ui.xaml.dll` or `--payload D:\my-winui-build` |
| `// payload:` header | `// payload: ..\my-build\Microsoft.ui.xaml.dll` or `// payload: ..\my-build` |
| A `payload\` folder next to `ReproStudio.exe` | just run it |

That last one is why the packed bundle ships an empty `payload\` folder. Copy a
DLL in, run, and you are testing it. Nothing to configure.

Relative DLL and folder paths are resolved against the repro file's directory.
Payload sources are not watched. After rebuilding or copying a DLL,
save the repro or launch it again to pick up the change. Use `--payload none`
to ignore the default folder for one run, which is how you get a stock comparison
without moving files around.

A few things worth knowing:

- Payload contents are part of the SDK/runtime pair's cache key, so
  runs without a payload keep using untouched stock bits.
- Changing the payload prepares a new pair rather than editing a running pair.
- `.txt` and `.md` files are ignored, so the folder can carry a README without
  that counting as content.
- Managed DLLs, Runner application files and `resources.pri` are rejected.
  Choose managed APIs with `--winappsdk` or `--winui-sdk`, not a loose-file overlay. Native compatibility
  is still your responsibility; a bad binary can fail to load.

**Always take a stock reading before you trust a payload reading.** If the
private build changes nothing, that's worth knowing; if it changes everything,
you want to be sure the harness itself was working.

### `--payload` or a WinUI package?

Both put private bits in front of the runner. They solve different problems.

| | `--payload <path>` | `--winui-sdk` / `--winui-runtime <ver\|path.nupkg>` |
|---|---|---|
| Input | A native DLL or a folder of loose files | A version, or a built `.nupkg` |
| Best for | One rebuilt DLL, iterating fast | A full WinUI build you want to keep and share |
| Setup | Select a built DLL or copy files into a folder | Build a nupkg first |
| Granularity | Native files and resources, preserving subfolders | The WinUI component and its dependencies |
| Knows what stack it needs | No | Yes, if the nupkg declares dependencies |

For a tight edit-build-test loop, use `--payload`. To hand someone a bundle that
runs a specific build, use `--winappsdk from-winui --winui-sdk <path.nupkg>`.

## Test a WinUI repo build

For a portable bundle with all dependencies cached, see
[Local WinUI builds on RS5](offline-local-winui.md).

This is the path to use for a real WinUI build. In the WinUI repo:

```
build.cmd /version 3.9.9-mybuild
```

That produces a `Microsoft.WindowsAppSDK.WinUI.3.9.9-mybuild.nupkg` that declares
the Base, Foundation and InteractiveExperiences versions it was compiled against.
Point ReproStudio at it and it works out the rest:

```powershell
.\ReproStudio.exe bug.cs --winappsdk from-winui --winui-sdk D:\winui\...\Microsoft.WindowsAppSDK.WinUI.3.9.9-mybuild.nupkg
```

No separate WinAppSDK or WinAppRuntime version is needed. The WinUI SDK package's
dependency ranges choose the rest of the stack, and the default matching
runtimes use those same packages. The host prints both selections and the managed
WinUI version. In the Versions window, select **WinUI** under **Build with** and browse to the package.

### Why this matters

A newer WinUI build can require a Foundation interface missing from an older
stack. A loose native overlay can then fail with `E_NOINTERFACE` or an
`InvalidCastException`. Resolving the package's declared dependencies avoids
guessing that stack. It does not guarantee that every private build is compatible.

### Mixing runtime choices

Pass both runtime flags and you get a middle ground:

```powershell
.\ReproStudio.exe bug.cs --winappsdk match --winapp-runtime 2.2.0 --winui-runtime 2.3.0
```

The WinAppRuntime package supplies the broader stack, while the explicit WinUI
Runtime package replaces its WinUI choice. Shared dependency ranges must all be
satisfied, including upper bounds; conflicts are errors, not permission to
silently use an incompatible version. `--winappsdk match` follows this combined
graph. An explicit `--winappsdk <version>` still chooses the managed API graph
independently.

### Packages with no dependency metadata

`tools\pack-local-winui.ps1` produces a shape-only nupkg. It has the right folder
layout but no nuspec, so it cannot supply matched managed APIs or decide a stack.
Supply both a WinAppRuntime version and an API choice:

```powershell
.\ReproStudio.exe bug.cs --winapp-runtime 2.2.0 --winappsdk base --winui-runtime D:\private\shape-only.nupkg
```

Use an explicit `--winappsdk <version>` instead of `base` when newer APIs are needed.
The shape-only package remains a native overlay, not the source of those APIs.
It cannot use `--winapp-runtime from-winui`, because it declares no dependencies.

### NuGet sources

ReproStudio uses your real NuGet configuration, so an internal feed just works.
Drop a `nuget.config` next to the repro file to add one for a single repro:

```xml
<configuration>
  <packageSources>
    <add key="winui-pr" value="https://pkgs.dev.azure.com/.../nuget/v3/index.json" />
  </packageSources>
</configuration>
```

`--doctor` lists the sources it found. If a version cannot be fetched, the error
names the package, the version, and every source it tried.

## Write a repro file

Start by copying [`samples/hello.cs`](../samples/hello.cs). A repro is an ordinary
C# file with optional `// key: value` headers, a required `Xaml` string literal,
and optional lifecycle methods:

```csharp
// repro: My cool bug
// winappsdk: 2.2

class Repro
{
    const string Xaml = """
        <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Padding="24" Spacing="12">
            <TextBlock Text="Hello from a file!" FontSize="28" />
            <Button x:Name="HelloButton" Content="Click me" />
        </StackPanel>
        """;

    static void Setup(FrameworkElement root, Window window)
    {
        window.Title = "My cool bug";
        Log("Loaded from file.");
        if (root.FindName("HelloButton") is Button button)
        {
            button.Click += (s, e) => button.Content = "Clicked!";
        }
    }
}
```

Keep the class wrapper: snippets compile as a library, so top-level statements
fail with `CS8805`. The runner imports common WinUI namespaces for you.

Every header key is optional. See the [file format](../samples/README.md#the-format-in-one-breath)
for all keys and which ones update live or restart the runner.

### Run an awaited one-shot probe

Use the exact `ProbeAsync` signature for finite work that must finish before the
CLI exits:

```csharp
static async Task ProbeAsync(
    FrameworkElement root,
    Window window,
    CancellationToken cancellationToken)
{
    await Task.Delay(100, cancellationToken);
    Log($"Final width: {root.ActualWidth}");
}
```

The Runner calls `Setup` before attaching the root. It then attaches the root,
waits for `Loaded`, a non-null `XamlRoot`, and initial layout, and awaits
`ProbeAsync` on the UI thread. This does not imply that a compositor frame,
animation, image, or DWM update has settled; await the event or delay needed by
the behavior being measured.

With `--no-watch`, a probe keeps the CLI attached until it completes, throws,
crashes, or reaches an explicit `--timeout`. There is no request timeout by
default. The CLI then stops that Runner. A requested
screenshot is captured after the probe completes. In watch mode, each save
cancels the old request and runs the new probe in the same Runner.

Hooks receive the parsed XAML root and host Window directly. Use
`root.DispatcherQueue` or `window.DispatcherQueue` for dispatching.
`Setup(FrameworkElement)` and `Setup(Window)` also work when only one is needed,
and `Setup()` works without parameters. There is no custom context type to learn.
The hello sample includes commented examples of all three lifecycle hooks.

### Report checks and observations

Use `Log` with the reserved `@result` prefix followed by a JSON object. No new
lifecycle parameter is needed:

```csharp
Log("""@result {"case":"restore","step":"geometry","passed":false,"details":"Width did not return to 800.","observations":{"width":780}}""");
Log("""@result {"case":"restore","step":"later","observations":{"width":800,"state":"normal"}}""");
```

For values measured at runtime, use `System.Text.Json.JsonSerializer.Serialize`
rather than building JSON with culture-dependent numbers or unescaped text.
See [one-shot-probe.cs](../samples/one-shot-probe.cs).

| Field | Contract |
|---|---|
| `case` | Required, nonblank string. Case names are case-sensitive. |
| `step` | Optional nonblank string. |
| `passed` | Optional JSON boolean. `false` records a failed check without stopping later checks. |
| `details` | Optional string explaining the check. |
| `observations` | Optional JSON object; values can be nested objects, arrays, numbers, strings, booleans, or null. |

A record needs `passed`, `observations`, or both. Unknown top-level fields,
duplicate JSON properties, invalid types, and malformed JSON are reporting errors. Catching such an error
in your repro does not turn the run into a success. Ordinary `Log` messages
remain text. A failed check makes the completed one-shot run return nonzero,
even without an output file. Watch mode reports failures and continues watching.

Structured records belong to the executing `Setup` or awaited `ProbeAsync` and
tasks started within that execution context. They are not supported in
`OnProcessLaunch`, unrelated UI callbacks, or detached tasks after completion
or cancellation. Those calls fail explicitly instead of attaching to a later
request. Normal text logging remains available in those callbacks.

```powershell
dotnet run -- samples\one-shot-probe.cs --no-watch --results results\probe.jsonl
```

`--results` creates a **new** UTF-8 JSONL file, not an append-to-existing or
overwrite operation. It is optional and does not require screenshots or
headless mode. Each save in watch mode gets a distinct request ID in the same
journal. The host writes `start` and `complete` events; the Runner writes
`runtime` metadata and each `result` as `Log` receives it. Each line includes
its request ID and UTC timestamp. Metadata distinguishes the selected SDK/native
pair from the native DLL versions actually loaded, and includes OS version/build
and process architecture. A missing native module is reported as null.

Completion includes check, observation, and distinct-case counts. A case fails
if any of its checks fail; a later pass does not erase that failure.
Observation-only cases are counted separately from passing cases.
The host records failed or incomplete outcomes for crashes, timeouts,
cancellation, and superseded requests. Already-written observations survive
those outcomes. An interrupted partial JSONL tail is removed before the next
write, with a `reportWarning` event; complete earlier records remain.

Consumers must require a matching `complete` event with `completed: true` and
`executionSucceeded: true`. Passing observations alone do not prove completion.
If the host is also killed, a missing completion remains an incomplete run.
Report validation or persistence errors are failures, not ordinary text or a
successful fallback.

**Only run repros you trust.** The Runner compiles and runs their C# with your
permissions and no sandbox.

Two more folders hold repro files with a job to do:

| Folder | What's in it |
|---|---|
| [`probes/`](../probes/) | One-file checks that settle a single question about platform behaviour, each with its measured answer and the WASDK version it was taken against |
| [`investigations/`](../investigations/) | Bigger measurement harnesses written to chase a specific bug, each with a write-up of what it found |

### Run code before XAML starts

The console host recognizes one optional launch-time hook:

```csharp
static void OnProcessLaunch()
{
    EnableXamlOptionalChange(63530879);
}
```

At the CLI's request, the Runner compiles and invokes this parameterless
`static void` method before `Application.Start`, so it can configure process-wide
state that must be set before XAML initializes. `EnableXamlOptionalChange` takes
the numeric `XamlChangeId`, which
also works when the selected managed projection predates that enum member.

Changing `OnProcessLaunch` changes the CLI's launch plan and restarts the Runner.
Edits elsewhere, including XAML and `Setup`, still update the existing process.
The hook is compiled separately from `Setup`, so use it for process-wide/native
configuration rather than managed static state that `Setup` expects to read. Keep
the exact block-bodied `static void OnProcessLaunch()` shape and keep its launch
configuration self-contained: only this method's text is fingerprinted, so changing
a helper or constant outside it does not trigger a relaunch.

### You don't have to type the whole WASDK version

`winappsdk: 1.7` is enough. It matches your text against the real version list by
dotted segments and picks the newest one that fits, so `1.7` finds
`1.7.250401001`. An exact version skips the top-level version lookup. Preparing
a new pair may still need feeds to resolve dependency ranges. For offline use,
prepare the pair first and keep the base Runner, selections and payload unchanged.

### Packaged mode needs Developer Mode

`packaged: yes` (and `--packaged`) registers the provisioned runner folder as a
loose-layout package. Windows only allows that when Developer Mode is on:
**Settings > Privacy & security > For developers**. Without it you get
`0x80073CFF`, and the console falls back to an unpackaged launch with a warning.

### Your own usings, and P/Invoke

The runner hands your whole file to Roslyn after prepending a fixed block of
usings, so you can add your own directives and they land in the right place.
Repeating one that's already injected is a warning, not an error, so
`using System;` at the top of your repro is fine.

Injected for free:

```
System                                 Microsoft.UI.Xaml.Media
Microsoft.UI.Xaml                      Microsoft.UI.Xaml.Shapes
Microsoft.UI.Xaml.Controls             Microsoft.UI.Xaml.Input
Microsoft.UI.Xaml.Controls.Primitives  Microsoft.UI.Windowing
Windows.Graphics                       static ReproStudio_Runner.ReproApi
```

That means `[DllImport]` works for repros that need Win32.
Take the `Window` that `Setup` hands you and turn it into an HWND:

```csharp
using System.Runtime.InteropServices;
using WinRT.Interop;

class Repro
{
    const string Xaml = """<TextBlock xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Text="hi" />""";

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    static void Setup(FrameworkElement root, Window window)
    {
        IntPtr hwnd = WindowNative.GetWindowHandle(window);
        Log($"ex-style 0x{GetWindowLong(hwnd, -20):X8}");
    }
}
```

A fuller example, calling `DwmExtendFrameIntoClientArea`, is in
[`samples/pinvoke.cs`](../samples/pinvoke.cs).

For generated bindings instead, reference the APIs through `PInvoke`:

```csharp
using Windows.Win32;
using Windows.Win32.Foundation;

// Inside Setup:
var hwnd = new HWND(WinRT.Interop.WindowNative.GetWindowHandle(window));
bool success = PInvoke.GetWindowRect(hwnd, out RECT rect);
```

The Runner detects `PInvoke.GetWindowRect` and generates that API and its supporting
types with CsWin32 directly in the snippet assembly. Fully qualified
`Windows.Win32.PInvoke` and `global::Windows.Win32.PInvoke` references also work.
Comments, string contents and inactive `#if` code do not trigger generation.
The scan assumes these `PInvoke` references mean CsWin32, not a user-defined type.

Use an optional leading `// win32: RECT, GetWindowRect` header for standalone
types/constants or calls through aliases or `using static`, which are not inferred.
Repeated headers merge comma-separated names with detected references, and changes
regenerate on save. Unknown names and generator warnings/errors fail visibly.
Only the leading comment block is read for explicit headers.

CsWin32 puts some Win32 constants in enums, not on `PInvoke`. To use `SW_HIDE`
on its own, request `SHOW_WINDOW_CMD` in the leading header and use the enum member:

```csharp
// win32: SHOW_WINDOW_CMD
using Windows.Win32.UI.WindowsAndMessaging;

// Inside Setup:
Log(SHOW_WINDOW_CMD.SW_HIDE.ToString());
```

`PInvoke.SW_HIDE` fails with CsWin32 diagnostic `PInvoke004`, which names the enum
to request.

The Runner supplies `NativeMethods.txt` in memory; no per-repro project or on-disk
API list is necessary.
The generator, dependencies and Win32 metadata ship with the Runner, so generation
does not need an SDK, NuGet cache or network (WASDK provisioning still may).
Generated code supports unsafe declarations and targets the Runner's x64, x86
or ARM64 architecture. API availability on the target OS remains your responsibility.

Run the rectangle/DPI demo from the repository root:

```powershell
dotnet run -- samples\cswin32.cs
```

See [`samples/cswin32.cs`](../samples/cswin32.cs) and the
[header rules](../samples/README.md#writing-your-own). Add `--payload none`
for a stock runtime, ignoring any private payload beside the executable.

One limit worth knowing: the runner paints its own opaque stage over the client
area, so Win32 calls that rely on client-area transparency (DWM glass, layered
windows) will return `S_OK` and change nothing you can see.

## Build and run from source

From the repo root:

```powershell
dotnet run
dotnet run -- samples\hello.cs
```

The first command opens the default hello demo; the second watches the source
sample rather than the copy under `out`. Both build the real host and its
build-only Runner dependency before launch.

Use `dotnet build` to build without opening anything. The root
`ReproStudio.csproj` is the host project, not a wrapper; its source remains under
`src\ReproStudio.Cli`. The same-named solution keeps bare solution builds working.

The projects write directly into the runnable layout:

```text
out\Debug\x64\
    ReproStudio.exe
    runner-base\
        ReproStudio.Runner.exe
    samples\
    probes\
    investigations\
    payload\
```

Use `dotnet build -c Release` for `out\Release\x64`, or add
`-p:Platform=ARM64` / `-p:Platform=x86` to target another architecture. Solution
and root project builds use the same paths. For example:

```powershell
dotnet run -c Release -- samples\hello.cs
dotnet build ReproStudio.csproj -p:Platform=ARM64
```

`dotnet run --no-build -- samples\hello.cs` deliberately skips the build.
Use it only when the selected configuration/platform is already current.

Use the `dotnet` CLI (SDK 10.x), not VS2022's MSBuild, which resolves an older
SDK and fails on net10 with NETSDK1045.

Saving a source repro under `samples\` updates the live preview when running it
by its source path, as above. The output folder also carries copies of the sample
files; rebuild to refresh those copies. The build leaves private files you drop
into `payload\` alone.

**After a Runner change, build and run from this output folder.** No packing or
manual copy is needed. Old exes under `bin\` and previously packed bundles are not
updated. The console prints the base it chose:

```
runner    ...\out\Debug\x64\runner-base  (portable)             <- fresh
runner    ...\AppData\Local\winui-repro-app\runner-base  (dev)    <- may be old
```

Use `.\pack.ps1` for a Release zip to share. It uses the same solution build,
then copies the built app and the current source repros for distribution.
Local edits or extra repros in the build output are not included. `-NoZip` skips
compression; private DLLs in the development output's `payload\` are not included.

### Check the main workflow

```powershell
.\tools\smoke.ps1
```

The smoke script uses the existing .NET SDK and Windows/PowerShell tools, not
a test framework. It builds into a private output folder and uses a separate
runtime cache, so an old working Runner cannot hide a broken first-run path.
It covers argument forwarding, the default sample, save/reload, invalid code,
headless PNG output, and the portable bundle. A cold run needs NuGet access and
a working graphical session.

Failures return a nonzero exit code and print the artifact/log location.
See `Get-Help .\tools\smoke.ps1 -Detailed` for targeted runs and artifact options.
