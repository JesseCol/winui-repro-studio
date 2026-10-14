# Feature requests

## Independent SDK and runtime versions

**Status: implemented.**

Choose **WinAppSDK** and **WinUI SDK** for managed APIs separately from
**WinAppRuntime** and **WinUI Runtime** for native implementation. Both WinUI
choices accept published versions or local packages. The modeless **Versions** window
saves all four choices and prepares a coherent Runner before restarting.
**Build with** picks a WinAppSDK release, or a WinUI version or package that
follows its own dependencies (`--winappsdk from-winui --winui-sdk <version-or-package>`).
By default the runtimes match the build. **Use a different runtime** reveals
**Run with**, which picks WinAppRuntime or WinUI Runtime independently.
**Save and restart** applies the choices. Typed versions work without feed
suggestions, and all four choices can be copied as PowerShell arguments.
Bundled APIs (`--winappsdk base`) and runtime-first selection (`--winappsdk match`)
remain advanced choices.
Existing `--sdk`, `--wasdk`, and `--winui` options remain aliases for
`--winappsdk`, `--winapp-runtime`, and `--winui-runtime`. Package dependency
bounds and the base Runner's API requirements still apply.

## Awaitable one-shot probes

**Status: implemented.**

Repros can define the exact
`static Task ProbeAsync(FrameworkElement, Window, CancellationToken)` signature. The Runner
invokes it after root attachment and initial layout. `--no-watch` waits for its
terminal result and stops the Runner; watch mode reruns it after saves.
`--timeout <seconds>` supplies the hard host deadline, and screenshots occur
after successful probe completion.

Support running an asynchronous probe to completion, with a timeout and an exit code.

### Motivation

The window min/max investigation ran 22 cases per runtime. Each case changed window state,
recorded geometry immediately, waited for messages to be processed, and recorded geometry
again. Screenshot completion was not a suitable signal that the investigation had finished.

Today, `--no-watch` leaves a visible Runner running. With `--headless --no-watch`, the host
waits for screenshot capture and then stops the Runner, potentially before asynchronous
probe work finishes.

The investigation worked around this by writing a completion record, closing the Runner
from the probe, and checking the Runner PID and result file externally.

### Requested behavior

- Provide an explicit asynchronous probe contract, such as an awaited `Task` entry point or
  a completion API. Keep existing interactive `Setup` behavior unchanged.
- Keep the host attached until the probe completes, fails, crashes, or reaches a configurable
  timeout.
- Return zero only for successful completion. Return nonzero for compilation errors,
  probe exceptions, explicit failures, crashes, timeouts, or exit without completion.
- Report the failure reason and exception details in the host console.
- Clean up the Runner started by that invocation when the run ends.
- Work with both visible and headless windows. Do not tie completion to screenshot capture.
  If a screenshot is requested, capture it at a defined point after probe completion.

The API and CLI names are open; these are requested behaviors, not existing options.

### Acceptance scenario

A probe minimizes a window, changes its minimum width, awaits message processing, restores
the window, and checks its geometry. The CLI stays attached throughout and returns the
probe's outcome without a separate script polling a PID or completion file.

## Structured probe results

**Status: implemented.**

`Log("@result {JSON}")` records named checks and observations without changing
`ProbeAsync`. Failed checks collect and make a completed one-shot run fail.
`--results <new-file.jsonl>` adds an incremental journal with request correlation,
selected and loaded runtime metadata, and completion/count summaries. Earlier
records survive probe failures, crashes, and timeouts. See
[reporting contract](docs/guide.md#report-checks-and-observations).

Let probes report named observations and pass/fail results through a small API, with an
option to write machine-readable output such as JSON or JSONL.

The same investigation wrote its own JSONL and used a separate PowerShell script to check
the measurements. Built-in reporting could remove that plumbing without requiring a full
test framework.

Useful result fields:

- Case and step names, outcome, and failure details.
- Optional observations, such as window state and measured dimensions.
- Selected SDK/runtime versions, loaded native DLL versions, OS build, and process architecture.
- A final completion status and case counts.

Observations should remain available when a later case fails or the Runner crashes. Missing
completion must not be reported as success. This reporting should be optional so simple
interactive repros remain simple.


## Snapshotting updates

I got this from an agent:

I deliberately avoided ReproStudio's normal screenshot path because its RS5 fallback can capture only XAML content, missing the native frame. The snippet is at `D:\winui-repro-studio\investigations\borderless-top-row\borderless-visual.cs`

Might be nice if we screenshot can grab the native frame.  Maybe repro-studio itself could expose an API that lets the app do a snapshot?  then if something is timing dependent the app could work that out.



## Consume winui repo

Make it super easy to build a cached "package" dir that grabs a winui from a local repo.  I'm not sure how this would work yet, but the sceanrio is that a dev just builds locally, or just updates mux, and wants to save a snapshot of that build with a repro-studio deployment.



## On the runner, move the UI on top down to the bottom.

**Status: implemented.**

I'd like the repro content to be at the top of the client area.
