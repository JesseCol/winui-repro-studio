# Issue 11236 - Persian DatePicker

Issue: https://github.com/microsoft/microsoft-ui-xaml/issues/11236

## Question

Does assigning `CalendarIdentifiers.Persian` to `DatePicker` or
`DatePickerFlyout` throw during construction or display?

## Expected

The underlying `Windows.Globalization.Calendar`, 100 `DatePicker`
constructions, 100 `DatePickerFlyout` constructions, one visible `DatePicker`,
and one displayed `DatePickerFlyout` complete without an exception.

## Safety boundary

The harness is locally authored and intentionally has:

- No network access.
- No file or registry access.
- No process creation.
- No P/Invoke or unsafe code.
- No external packages, payloads, or author-supplied binaries.
- No elevated privileges or package identity.

## Run

From `artifacts\ReproStudio-x64`:

```powershell
.\ReproStudio.exe `
  ..\..\investigations\issue-11236-persian-datepicker\persian-datepicker.cs `
  --no-watch
```

Override the version to compare another Windows App SDK release:

```powershell
.\ReproStudio.exe `
  ..\..\investigations\issue-11236-persian-datepicker\persian-datepicker.cs `
  --wasdk 2.4.0 `
  --no-watch
```

## Observed

Not yet run.
