# Faster, safer offline WinUI bundles

Notes from preparing the RS5 top-border bundle on September 30, 2026.
Use [Local WinUI builds on RS5](offline-local-winui.md) for the working commands
and recorded results. These notes describe process improvements and proposed
tooling, not additional options that already exist.

## Keep what already works

- A complete `-LocalWinUi` package now supplies its own dependency graph.
  Do not require `-Preprovision` or choose component versions by hand.
  Explicit WASDK baselines remain useful for requested comparisons.
- Match managed APIs to the native package with `--sdk match`. Keep loose
  payloads out of package-only runs with `--payload none`.
- Local package content, not just its version, determines cache identity.
  A unique version helps identify a build but is not needed to defeat this
  cache. Keep a snapshot of the package in the distribution.
- Use the generated `run-fixed.cmd` with no arguments for `samples\hello.cs`.
  A small additional `.cmd` can select a specific repro. There is no need to
  change the executable's default-file behavior or add another configuration
  system for this.

## Shorter path next time

1. **Check the inputs before building ReproStudio.** Confirm the target
   architecture, full WinUI package, desired repro, and output folder. Inspect
   the package dependencies and repro headers. A `// wasdk:` header selects
   another graph even when `--winui` is supplied.
2. **Check package freshness, not just its timestamp.** This build's original
   package had the current core DLL but an older controls DLL. Compare core,
   controls, phone, and managed projection hashes with the completed build.
   Refresh packaging if needed; do not repeat the full WinUI build when its
   outputs are already correct. Confirm the refreshed nuspec dependencies
   have not changed.
3. **Stage once with `-LocalWinUi` and `-NoZip`.** Use a distinct
   `-PackageName`; packages default to `out\packages\<name>`. Change
   `-OutputRoot` only when the packages need to live elsewhere. Prepare only the
   runtime selections the recipient needs. A stock/private comparison adds
   provisioning and bundle size; it is not a prerequisite for running a local
   package.
4. **Finish the contents before making the final zip.** Add the chosen repro,
   its no-argument launcher, provenance, and docs. For this package-only case,
   make a separate repro copy without the old WASDK header; preserve the
   original investigation and its edits. Do not rerun `pack.ps1` just to zip
   the result: it rebuilds, replaces the staged folder, and provisions again.
5. **Check the actual launch path on the target.** Use an unlocked interactive
   desktop and an interactive scheduled task, not a GUI process launched
   directly through PowerShell remoting. Restrict package sources to an empty
   feed in an isolated validation directory. Check successful completion and
   the intended cached runtime, not just whether a window appeared.
6. **Finalize and identify the artifact.** Archive the finished folder, record
   the zip hash, and check the extracted layout and launchers from a different
   path. Keep logs and evidence outside the distribution unless useful to its
   recipient. Remove only the named temporary outputs created for this run.

## Tooling worth adding

These are follow-up ideas, not implemented features. P1 items remove manual
correctness checks; P2 items reduce repeated work and make handoff easier.

| Priority | Extra work or risk observed | Proposed improvement and completion condition |
|---|---|---|
| P1 | Package structure, dependencies, and binary freshness needed manual inspection. | Add an early package preflight before the ReproStudio build. Report package ID, version, hash, dependency ranges, managed metadata, and selected architecture's native assets. When completed WinUI outputs are supplied, compare their hashes and fail on mismatches. Without those outputs, report freshness as unknown, not verified. |
| P1 | The ECITB source selected WASDK 2.3.1, unlike the package-only cache. We created a separate repro copy and launcher manually. | Let packing include a chosen repro and generate its launcher. Show the effective SDK/runtime selection and reject an uncached header selection before transfer. Do not silently clear headers or modify the source repro; require an explicit choice to make a package-only copy. |
| P1 | RS5 checking required a session-specific transfer and scheduled-task script. | Add a reusable offline VM check alongside the existing smoke tooling. Accept a bundle, VM, and credential reference; launch interactively, capture exit status and logs, verify cache reuse, enforce a timeout, and remove its own task/processes. Never embed credentials or modify the user's feed configuration. |
| P2 | Each pack replaces its stage and starts with a new bundle cache, even when the input selection is unchanged. | Allow reuse of a prepared cache from outside the disposable stage. Use the existing content-based pair key and file verification; never reuse by package filename/version alone or fall back to a different graph. Copy only the selected verified entries into the bundle. |
| P2 | `BUILD-INFO.txt`, the repro launcher, and final archive were assembled separately. | Generate provenance and support finalizing a prepared stage without rebuilding it. Record source commits and dirty state, target/configuration, package hash, declared and resolved dependencies, relevant binary hashes, and launch commands. Include all requested content before zipping, then write the archive hash outside the archive. |
| P2 | Failures can surface only after copying a large bundle to the VM. | Extend smoke coverage to package-only packing and relocated launchers, retaining the existing explicit-baseline case. Check the cases below with isolated caches and output folders. |

## Checks to automate

- A complete local package alone produces a usable offline bundle, with no
  separate WASDK version. The existing explicit-baseline mode still works.
- Both default Hello and a chosen repro launch through their `.cmd` files
  without arguments, including from an unrelated working directory and a
  bundle path containing spaces.
- A conflicting repro header is identified before transfer. No source file
  or dependency metadata is silently rewritten.
- Identical inputs can reuse a verified cache; different package bytes under
  the same filename/version cannot. Changed Runner or payload content also
  invalidates reuse. Corrupt cache entries are not reported as successful hits.
- Offline validation has no remote package feed or fallback download cache.
  Missing dependencies, compile errors, crashes, and timeouts return failure.
- The final archive contains the same package, cached binaries, repro,
  launchers, and provenance that were selected for validation.

## Avoid detours and false confidence

- Follow this repository's unpackaged `dotnet build`/`pack.ps1` workflow.
  There is no need for MSIX signing, certificate setup, or installing the SDK
  on the target. Do not switch to `dotnet publish`: it drops the Runner PRI
  needed here. Keep the existing self-contained-output and stray-PRI checks.
- Explain WinUI's public-checkout packaging defaults before using a switch
  named `-UseDependencyOverrides`. That name caused understandable concern;
  the important evidence is unchanged nuspec dependencies, not an assurance
  that hand-selected versions should work.
- Separate startup/rendering checks from the behavior under investigation.
  On RS5, the XAML capture fallback does not show DWM frame pixels or prove
  the secondary subject window's border is correct. Use visible desktop
  capture for that question, and compare a known baseline when needed.
- Keep reusable scripts and procedures in the repository, not only in an
  agent's session folder. Preserve concise results and exact commands rather
  than copying raw transcripts, credentials, or personal environment details
  into shared docs.
