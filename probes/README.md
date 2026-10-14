# Probes

Small repro files that each answer one factual question about platform
behaviour. Run one, read the answer, move on.

These sit between the other two folders:

| | [`samples/`](../samples/) | `probes/` | [`investigations/`](../investigations/) |
|---|---|---|---|
| Job | Teach the file format | Answer one question about the platform | Produce a number for one bug |
| Size | A page | A page or two | Hundreds of lines |
| Lifetime | Forever | Forever | Until the bug closes |
| Layout | One file | One file | A folder with a write-up |

A probe is tied to platform behaviour, not to a bug, so it stays useful after
any particular bug is fixed. It is worth re-running against a new WASDK version
to see whether the answer has changed, which is why the table below records the
version each answer was taken against.

Most of these exist because the thing they check is undocumented. The file is
the documentation, and unlike a wiki page you can run it.

## The probes

| Probe | Question | Answer | Taken against |
|---|---|---|---|
| [`menu-flyout-system-tray.cs`](menu-flyout-system-tray.cs) | Can a `MenuFlyout` target a screen point over the system tray? | Yes. An out-of-bounds `FlyoutShowOptions.Position` produced a popup HWND that overlapped the notification area. | WASDK 2.3.1, Win11 |
| [`menu-flyout-xaml-island-tray.cs`](menu-flyout-xaml-island-tray.cs) | Can a normal app copy the desktop menu's zero-sized XAML Island host without its private z-band? | Yes. A raw 0x0 `WS_POPUP` in the normal topmost z-order opened the flyout without a visible host. Disabling work-area constraints increased notification-area overlap from 18 to 48 physical pixels. | WASDK 2.3.1, Win11 |
| [`skip-window-redirection-surface.cs`](skip-window-redirection-surface.cs) | Does XamlChangeId 63530879 clear `WS_EX_NOREDIRECTIONBITMAP`? | Stock does not recognise the change id, so no. Untested on a candidate build. | WASDK 2.4.0, Win11 |

## Running one

Same as any other repro file:

```powershell
ReproStudio.exe probes\skip-window-redirection-surface.cs --no-watch
```

This folder ships inside the xcopy bundle, so that command works on a test
machine as well as in a clone. That matters: the answer to "has this changed?"
usually has to be taken on the odd machine, not the dev box.

## Reading the answer

A probe reports twice. The window shows it in an `InfoBar`, which is the quick
read. Anything the file passes to `Log()` also lands in a file:

```powershell
type %TEMP%\winui-repro-app\runner.log
```

Use the file when you need to keep the number - pasting it into a bug, diffing
two builds, or reading it back off a VM. The console only prints that log by
itself when the runner fails or exits unexpectedly.

To answer the question against a candidate build rather than stock, point it at
a package or a folder of loose files:

```powershell
ReproStudio.exe probes\skip-window-redirection-surface.cs --winappsdk from-winui --winui-sdk <path.nupkg>
ReproStudio.exe probes\skip-window-redirection-surface.cs --payload <folder>
```

## Adding one

Keep it to a single file. The folder-per-thing ceremony in `investigations/` is
too heavy for something this size, so the write-up goes in the file's own header
where you will actually see it:

```csharp
// repro: MyProbe
//
// Question: the one thing this file settles, stated so the answer is yes or no.
// Answer:   what happened, or "not yet recorded".
//
// How it tells: why the check is trustworthy, especially if the thing being
// measured is normally invisible.
```

Then add a row to the table above, including the WASDK version, because an
answer with no version on it is not much of an answer.

Two things worth doing:

- **Take a stock reading first.** It is the only thing that tells you the probe
  itself works. A broken probe gives confident wrong answers.
- **Report rather than crash.** If the thing under test is missing, catch it and
  say so, so the probe still produces a reading. A probe that throws before the
  window appears looks identical to a probe that is broken.
