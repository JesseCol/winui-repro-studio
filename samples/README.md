# Sample repros

Ready-to-run single-file repros.

From the repository root:

```powershell
dotnet run
dotnet run -- samples\counter.cs
```

From a built or unzipped bundle folder:

```powershell
.\ReproStudio.exe
```

With no file argument, the CLI opens its bundled `samples\hello.cs`. Pass a path
to run another repro. Every save refreshes the runner; Ctrl+C stops it.

Press **V** in the watching console, or use `.\ReproStudio.exe --list`, to see
available WASDK versions. Launch with `--prerelease` to include previews.
Copy a version into the file's `// winappsdk:`
header and save to switch. Unpinned samples use the newest stable version;
the pinned teaching examples use WASDK 2.x.

| File | What it shows |
|---|---|
| [hello.cs](hello.cs) | A compact hello-world card showing named controls, direct root/Window parameters, events, awaited work, logging, live UI updates, and commented lifecycle hooks. |
| [counter.cs](counter.cs) | C# driving the XAML (a click counter), plus `theme: Dark`. |
| [one-shot-probe.cs](one-shot-probe.cs) | An awaited `ProbeAsync` with named checks and measurements through `Log("@result ...")`. |
| [fullscreen-startup.cs](fullscreen-startup.cs) | A new WinUI window with the AppWindow FullScreen presenter set before its first `Activate()`. Escape or the close button returns to the preview. |
| [full-header.cs](full-header.cs) | Launch and display headers, annotated. Good starting point for a new repro. |
| [pinvoke.cs](pinvoke.cs) | Your own `using` directives and `[DllImport]`. Gets the HWND and calls into `dwmapi`. |
| [cswin32.cs](cswin32.cs) | `PInvoke` references automatically generate CsWin32 bindings. Reads the window rectangle and DPI. |

Start with **hello**, then **counter** to see state and events. Use **cswin32**
for generated interop, or **pinvoke** when you want to supply the declarations
yourself. **full-header** explains launch/display choices; it is not a template
you must fill out.

Copy a sample before turning it into your own bug. The default no-file launch
opens a build copy; passing `samples\hello.cs` from the repo root opens the source
file instead. Keep the `class Repro` wrapper and `const string Xaml` literal.

To save the probe's structured records and runtime metadata:

```powershell
dotnet run -- samples\one-shot-probe.cs --no-watch --results results\probe.jsonl
```

Choose a new output filename each time. A failed check does not stop later checks,
but it makes the completed one-shot run return nonzero.

## The format, in one breath

```csharp
// repro:      My cool bug     <- friendly name
// winappsdk:       2.2        <- managed APIs; newest 2.2.x wins; default is latest stable
// winui-sdk:       default    <- WinUI managed APIs: version | full .nupkg | default
// winapp-runtime:  match      <- native runtime follows WinAppSDK, unless overridden
// winui-runtime:   match      <- native WinUI follows WinUI SDK, unless overridden
// payload:    none            <- native .dll path | folder | none
// packaged:   no              <- give the runner package identity
// theme:      Dark            <- Default | Light | Dark
// flow:       LeftToRight     <- LeftToRight | RightToLeft
// dpi:        100             <- 100 to 400
// background: #202020         <- stage colour behind your XAML
// win32:      RECT            <- optional extra Win32 API, type or constant requests

class Repro
{
    const string Xaml = """ <StackPanel/> """;
    static void Setup(FrameworkElement root, Window window) { /* synchronous setup */ }
}
```

Every header key is optional and order doesn't matter. The whole thing stays valid
C#, so your editor's C# tooling keeps working.

Two kinds of key:

| Kind | Keys | On save |
|---|---|---|
| Live | `theme`, `flow`, `background`, `win32`, and the XAML/C# itself | re-renders in place |
| Launch-time | `winappsdk`, `winui-sdk`, `winapp-runtime`, `winui-runtime`, `payload`, `packaged`, `dpi` | provisions and relaunches the runner |

Choose WinAppSDK and optionally WinUI SDK for the APIs to compile against.
Use `winappsdk: from-winui` with a `winui-sdk` version or full `.nupkg` to let
that package's dependencies choose the SDK stack instead.
Both runtimes match their SDK by default. Choose WinAppRuntime and WinUI Runtime
independently for compatibility work; `winui-runtime: runtime` takes WinUI from
the selected WinAppRuntime instead of WinUI SDK.
Alternatively, `winapp-runtime: from-winui` with an explicit `winui-runtime`
package lets that package's dependencies choose the native stack independently.
`winappsdk: base` keeps
bundled APIs and cannot take a WinUI SDK override. Legacy `sdk`, `wasdk`, and
`winui` headers still work. New SDK APIs can compile but fail on an older runtime.
See the [SDK/runtime guide](../docs/guide.md#sdkapi-and-runtime).

Pin is a Runner toolbar preference shared across launches, not a repro header.
Legacy `// topmost:` comments are ignored and left untouched.

> The `Xaml` literal is required. Without a `const string Xaml = """..."""` the
> runner has nothing to render and never calls `Setup`, and the console says so.

> These files aren't part of any project - they're inputs to the tool, compiled at
> runtime by the runner. Only open repros you trust; the runner has no sandbox.

## Lifecycle methods

| Member | When it runs | Use it for |
|---|---|---|
| `OnProcessLaunch()` | Before WinUI starts; changing it relaunches the process | Process-wide state that must precede XAML initialization |
| `Setup(FrameworkElement, Window)` | Every render, on the UI thread, before the repro root is attached | Data, event handlers, and synchronous initialization |
| `ProbeAsync(FrameworkElement, Window, CancellationToken)` | After attachment, `Loaded`, `XamlRoot`, and initial layout | Finite actions, waits, and measurements |

The exact probe signature is:

```csharp
static async Task ProbeAsync(
    FrameworkElement root,
    Window window,
    CancellationToken cancellationToken)
{
    await Task.Delay(100, cancellationToken);
    Log($"Width: {root.ActualWidth}");
}
```

Its presence selects probe behavior. With `--no-watch`, the CLI waits for the
task, reports exceptions or an explicit `--timeout`, then stops the Runner.
Requests have no timeout by default. In watch mode, the
Runner stays open and runs the probe again after each save. A requested screenshot
is taken after successful probe completion.

Parameters expose the parsed root and host Window directly. Both expose
`DispatcherQueue`. `Setup(FrameworkElement)`, `Setup(Window)`, and `Setup()`
also work when fewer inputs are needed. Unsupported parameter types are errors.
Copy hello's commented hooks and uncomment one block to try it; keep only one
method with each lifecycle name.

## Writing your own

Two traps that cost real time, both of which look like the tool is broken:

- **`Path` is ambiguous.** The runner auto-imports `Microsoft.UI.Xaml.Shapes`,
  which has its own `Path`. Write `System.IO.Path` in full. Adding
  `using System.IO;` doesn't fix it; it makes it worse.
- **A missing `// winappsdk:` header is silent.** The file runs against whatever the
  command line or default picks. If you are comparing two repro files, pin the
  version in both or you may be comparing versions rather than code.

See [pinvoke.cs](pinvoke.cs) for how to add your own `using` directives and
`[DllImport]` declarations on top of what the runner already imports.

Or use [cswin32.cs](cswin32.cs) for generated bindings:

```powershell
# From the repository root:
dotnet run -- samples\cswin32.cs
# From an unzipped bundle:
.\ReproStudio.exe samples\cswin32.cs
```

Write `PInvoke.GetWindowRect(...)` with `using Windows.Win32;` and the runner
automatically requests `GetWindowRect` from CsWin32. Fully qualified
`Windows.Win32.PInvoke` and `global::Windows.Win32.PInvoke` references also work.
Comments, string contents and inactive `#if` code do not trigger generation.
The scan assumes these `PInvoke` references mean CsWin32. Names are case-sensitive.

For standalone types/constants or calls through aliases or `using static`, add
an explicit header such as `// win32: RECT, GetWindowRect` before any `using`
or class. Header names are case-sensitive and comma-separated;
whitespace is ignored. Repeated `win32` headers append names, ignoring exact
duplicates. Blank lines and other `//` comments may separate headers. The first
nonblank, non-`//` line ends the header; strings and later comments are not scanned.
Empty entries and invalid/unknown names fail visibly rather than being ignored.

Some constants belong to enums, not `PInvoke`. For `SW_HIDE`, request
`// win32: SHOW_WINDOW_CMD` and use
`Windows.Win32.UI.WindowsAndMessaging.SHOW_WINDOW_CMD.SW_HIDE`, as the sample does.

The runner supplies an in-memory `NativeMethods.txt` and generates
`Windows.Win32.PInvoke` plus supporting types (for example,
`Windows.Win32.Foundation.HWND` and `RECT`) in your snippet assembly. No extra
files, SDK, NuGet cache or network are needed for generation; WASDK provisioning
is separate. Explicit requests and detected references merge, ignoring exact
duplicates. Saving the source regenerates the bindings live. Generator warnings/errors
appear as **CsWin32 generation failed**; diagnostics mentioning `NativeMethods.txt`
use the merged request-list line numbers. Handwritten `[DllImport]` still works.
Use `--payload none` with either command above to ignore private runtime payloads.

## Investigation harnesses

`samples\` holds small teaching examples. Larger measurement harnesses written to
chase a specific bug live in [`investigations/`](../investigations/) instead, with
a write-up of what they found.
