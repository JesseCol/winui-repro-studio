// repro:      Issue 11236 - Persian DatePicker
// wasdk:      2.2.0
// payload:    none
// packaged:   no
// theme:      Default
//
// Question: Does assigning CalendarIdentifiers.Persian to DatePicker or
//           DatePickerFlyout throw, either during construction or display?
// Expected: All 100 construction attempts and one flyout display succeed.
// Observed: Run the file and read the InfoBar or runner log.

class Repro
{
    const int Iterations = 100;

    const string Xaml = """
        <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Padding="24"
                    Spacing="12"
                    Width="520">
            <TextBlock Text="Issue #11236 - Persian DatePicker"
                       Style="{ThemeResource TitleTextBlockStyle}" />
            <TextBlock Text="Expected: 100 DatePicker and DatePickerFlyout constructions, plus one flyout display, complete without an exception."
                       TextWrapping="Wrap" />
            <InfoBar x:Name="StatusBar"
                     IsClosable="False"
                     IsOpen="True"
                     Title="Running..." />
            <StackPanel x:Name="PickerHost" Spacing="8" />
            <Button x:Name="FlyoutTarget"
                    Content="DatePickerFlyout target" />
        </StackPanel>
        """;

    static void Setup(FrameworkElement root, Window window)
    {
        window.Title = "Issue 11236 - Persian DatePicker";

        if (root.FindName("StatusBar") is not InfoBar status ||
            root.FindName("PickerHost") is not StackPanel pickerHost ||
            root.FindName("FlyoutTarget") is not Button flyoutTarget)
        {
            Log("[issue-11236] Harness setup failed: expected XAML elements were not found.");
            return;
        }

        int calendarFailures = 0;
        int datePickerFailures = 0;
        int flyoutConstructionFailures = 0;
        int flyoutDisplayFailures = 0;
        string firstFailure = "";

        for (int i = 0; i < Iterations; i++)
        {
            try
            {
                var calendar = new Windows.Globalization.Calendar();
                calendar.ChangeCalendarSystem(
                    Windows.Globalization.CalendarIdentifiers.Persian);
            }
            catch (Exception ex)
            {
                calendarFailures++;
                CaptureFirstFailure(ref firstFailure, "Calendar", i, ex);
            }

            try
            {
                _ = new DatePicker
                {
                    CalendarIdentifier =
                        Windows.Globalization.CalendarIdentifiers.Persian,
                };
            }
            catch (Exception ex)
            {
                datePickerFailures++;
                CaptureFirstFailure(ref firstFailure, "DatePicker", i, ex);
            }

            try
            {
                _ = new DatePickerFlyout
                {
                    Date = DateTimeOffset.Now,
                    CalendarIdentifier =
                        Windows.Globalization.CalendarIdentifiers.Persian,
                };
            }
            catch (Exception ex)
            {
                flyoutConstructionFailures++;
                CaptureFirstFailure(ref firstFailure, "DatePickerFlyout", i, ex);
            }
        }

        try
        {
            pickerHost.Children.Add(new DatePicker
            {
                CalendarIdentifier =
                    Windows.Globalization.CalendarIdentifiers.Persian,
            });
        }
        catch (Exception ex)
        {
            datePickerFailures++;
            CaptureFirstFailure(ref firstFailure, "Visible DatePicker", 0, ex);
        }

        void ShowFlyout()
        {
            try
            {
                var flyout = new DatePickerFlyout
                {
                    Date = DateTimeOffset.Now,
                    CalendarIdentifier =
                        Windows.Globalization.CalendarIdentifiers.Persian,
                };
                flyout.ShowAt(flyoutTarget);
            }
            catch (Exception ex)
            {
                flyoutDisplayFailures++;
                CaptureFirstFailure(ref firstFailure, "DatePickerFlyout.ShowAt", 0, ex);
            }

            UpdateResult(
                status,
                calendarFailures,
                datePickerFailures,
                flyoutConstructionFailures,
                flyoutDisplayFailures,
                firstFailure);
        }

        if (root.IsLoaded)
        {
            root.DispatcherQueue.TryEnqueue(ShowFlyout);
        }
        else
        {
            root.Loaded += (_, _) => root.DispatcherQueue.TryEnqueue(ShowFlyout);
        }

        UpdateResult(
            status,
            calendarFailures,
            datePickerFailures,
            flyoutConstructionFailures,
            flyoutDisplayFailures,
            firstFailure);
    }

    static void CaptureFirstFailure(
        ref string firstFailure,
        string operation,
        int iteration,
        Exception ex)
    {
        if (string.IsNullOrEmpty(firstFailure))
        {
            firstFailure =
                $"{operation} iteration {iteration}: {ex.GetType().FullName}, "
                + $"HRESULT 0x{ex.HResult:X8}. {ex.Message}";
        }
    }

    static void UpdateResult(
        InfoBar status,
        int calendarFailures,
        int datePickerFailures,
        int flyoutConstructionFailures,
        int flyoutDisplayFailures,
        string firstFailure)
    {
        int totalFailures =
            calendarFailures
            + datePickerFailures
            + flyoutConstructionFailures
            + flyoutDisplayFailures;

        string observed =
            $"Calendar failures={calendarFailures}; "
            + $"DatePicker failures={datePickerFailures}; "
            + $"DatePickerFlyout construction failures={flyoutConstructionFailures}; "
            + $"DatePickerFlyout display failures={flyoutDisplayFailures}.";

        status.Severity =
            totalFailures == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Error;
        status.Title =
            totalFailures == 0 ? "Not reproduced" : "Reproduced";
        status.Message =
            observed
            + (string.IsNullOrEmpty(firstFailure)
                ? ""
                : $" First failure: {firstFailure}");

        Log("[issue-11236] Expected: zero failures.");
        Log($"[issue-11236] Observed: {observed}");
        if (!string.IsNullOrEmpty(firstFailure))
        {
            Log($"[issue-11236] First failure: {firstFailure}");
        }
    }
}
