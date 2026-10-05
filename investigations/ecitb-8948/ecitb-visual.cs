// repro: ECITB and DWM frame margin visual comparison
// wasdk: 2.3.1
// payload: none
// theme: Dark

using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Markup;

// Run in the xcopy bundle:
// .\ReproStudio.exe investigations\ecitb-8948\ecitb-visual.cs
//
// Use the separate subject window on Windows 10 / RS5. The controller can
// recreate it with either ECITB API, toggle ECITB, and apply several
// DwmExtendFrameIntoClientArea values without rebuilding the repro.
class Repro
{
    static void OnProcessLaunch()
    {
        try
        {
            EnableXamlOptionalChange(8948);
            Log("Enabled XamlChangeId.AlignExtendsContentIntoTitleBarBehavior (8948).");
        }
        catch (Exception ex)
        {
            Log(
                "Could not enable XamlChangeId 8948: "
                + $"{ex.GetType().FullName}, HRESULT 0x{ex.HResult:X8}. {ex.Message}");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Margins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool AdjustWindowRectExForDpi(
        ref Rect rect, uint style, bool hasMenu, uint exStyle, uint dpi);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    static extern IntPtr GetMenu(IntPtr hwnd);

    const int GwlStyle = -16;
    const int GwlExStyle = -20;

    const string Xaml = """
        <ScrollViewer xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <StackPanel Padding="24" Spacing="12">
                <TextBlock Text="ECITB and DWM frame margins"
                           Style="{StaticResource TitleTextBlockStyle}" />
                <TextBlock Text="Recreate a clean subject window, then compare all four borders while it is active and inactive."
                           TextWrapping="Wrap" />

                <TextBlock Text="ECITB API used by the subject" FontWeight="SemiBold" />
                <ComboBox x:Name="ApiMode" SelectedIndex="0">
                    <ComboBoxItem Content="Window.ExtendsContentIntoTitleBar" />
                    <ComboBoxItem Content="AppWindow.TitleBar.ExtendsContentIntoTitleBar" />
                </ComboBox>
                <CheckBox x:Name="InitialEcitb" Content="Enable ECITB before first activation"
                          IsChecked="True" />

                <TextBlock Text="DWM margins applied at creation" FontWeight="SemiBold" />
                <ComboBox x:Name="MarginPreset" SelectedIndex="0">
                    <ComboBoxItem Content="No DWM call" />
                    <ComboBoxItem Content="0, 0, 0, 0" />
                    <ComboBoxItem Content="0, 0, 1, 0" />
                    <ComboBoxItem Content="0, 0, system top frame, 0" />
                    <ComboBoxItem Content="-1, -1, -1, -1 (full glass)" />
                    <ComboBoxItem Content="Custom L, R, T, B" />
                </ComboBox>

                <Grid ColumnSpacing="8">
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="*" />
                        <ColumnDefinition Width="*" />
                        <ColumnDefinition Width="*" />
                        <ColumnDefinition Width="*" />
                    </Grid.ColumnDefinitions>
                    <TextBox x:Name="LeftMargin" Header="Left" Text="0" />
                    <TextBox x:Name="RightMargin" Header="Right" Text="0" Grid.Column="1" />
                    <TextBox x:Name="TopMargin" Header="Top" Text="1" Grid.Column="2" />
                    <TextBox x:Name="BottomMargin" Header="Bottom" Text="0" Grid.Column="3" />
                </Grid>

                <CheckBox x:Name="ApplyBeforeActivation"
                          Content="Apply selected margins before first activation"
                          IsChecked="True" />

                <StackPanel Orientation="Horizontal" Spacing="8">
                    <Button x:Name="RecreateButton" Content="Recreate subject" />
                    <Button x:Name="ApplyMarginsButton" Content="Apply margins now" />
                </StackPanel>
                <StackPanel Orientation="Horizontal" Spacing="8">
                    <Button x:Name="EnableEcitbButton" Content="Enable ECITB" />
                    <Button x:Name="DisableEcitbButton" Content="Disable ECITB" />
                </StackPanel>

                <TextBlock x:Name="Status" FontFamily="Consolas" TextWrapping="Wrap" />
                <TextBlock Text="Click this controller to make the subject inactive. Click the subject to activate it. Recreate the subject between cases to avoid carrying DWM state from an earlier case."
                           TextWrapping="Wrap" Opacity="0.8" />
            </StackPanel>
        </ScrollViewer>
        """;

    const string WindowXaml = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              RequestedTheme="Dark"
              Background="#202020">
            <StackPanel Margin="24,64,24,24" Spacing="12">
                <TextBlock x:Name="Configuration" FontFamily="Consolas"
                           TextWrapping="Wrap" />
                <TextBlock Text="Compare the top edge with the left, right, and bottom borders."
                           Style="{StaticResource SubtitleTextBlockStyle}"
                           TextWrapping="Wrap" />
                <TextBlock Text="Use the controller to toggle ECITB or apply another margin set. Keep this window restored, not maximized."
                           TextWrapping="Wrap" />
            </StackPanel>
        </Grid>
        """;

    static void Setup(FrameworkElement root)
    {
        var apiMode = (ComboBox)root.FindName("ApiMode");
        var initialEcitb = (CheckBox)root.FindName("InitialEcitb");
        var marginPreset = (ComboBox)root.FindName("MarginPreset");
        var leftMargin = (TextBox)root.FindName("LeftMargin");
        var rightMargin = (TextBox)root.FindName("RightMargin");
        var topMargin = (TextBox)root.FindName("TopMargin");
        var bottomMargin = (TextBox)root.FindName("BottomMargin");
        var applyBeforeActivation = (CheckBox)root.FindName("ApplyBeforeActivation");
        var recreateButton = (Button)root.FindName("RecreateButton");
        var applyMarginsButton = (Button)root.FindName("ApplyMarginsButton");
        var enableEcitbButton = (Button)root.FindName("EnableEcitbButton");
        var disableEcitbButton = (Button)root.FindName("DisableEcitbButton");
        var status = (TextBlock)root.FindName("Status");

        Window subject = null;
        FrameworkElement subjectContent = null;
        IntPtr subjectHwnd = IntPtr.Zero;
        int subjectApi = 0;
        bool subjectEcitb = false;
        string lastMargins = "DWM margins: never called";

        string ApiName() => subjectApi == 0
            ? "Window.ExtendsContentIntoTitleBar"
            : "AppWindow.TitleBar.ExtendsContentIntoTitleBar";

        void UpdateStatus(string operation)
        {
            var text = subject == null
                ? "No subject window."
                : $"{ApiName()}; ECITB={subjectEcitb}; {lastMargins}";
            status.Text = $"{operation}\n{text}";
            if (subjectContent != null)
                ((TextBlock)subjectContent.FindName("Configuration")).Text = text;
            Log($"{operation}; {text}");
        }

        void SetEcitb(bool enabled)
        {
            if (subject == null)
            {
                UpdateStatus("Create the subject first.");
                return;
            }

            if (subjectApi == 0)
                subject.ExtendsContentIntoTitleBar = enabled;
            else
                subject.AppWindow.TitleBar.ExtendsContentIntoTitleBar = enabled;

            subjectEcitb = enabled;
            UpdateStatus(enabled ? "ECITB enabled." : "ECITB disabled.");
        }

        int SystemTopFrame()
        {
            var frame = new Rect();
            var style = unchecked((uint)GetWindowLongPtr(subjectHwnd, GwlStyle).ToInt64());
            var exStyle = unchecked((uint)GetWindowLongPtr(subjectHwnd, GwlExStyle).ToInt64());
            if (!AdjustWindowRectExForDpi(
                    ref frame,
                    style,
                    GetMenu(subjectHwnd) != IntPtr.Zero,
                    exStyle,
                    GetDpiForWindow(subjectHwnd)))
            {
                throw new InvalidOperationException(
                    $"AdjustWindowRectExForDpi failed: {Marshal.GetLastWin32Error()}");
            }

            return Math.Max(-frame.Top, 1);
        }

        bool TryGetCustomMargin(TextBox box, string name, out int value)
        {
            if (int.TryParse(box.Text, out value))
                return true;

            UpdateStatus($"{name} margin is not an integer.");
            return false;
        }

        bool TryGetMargins(out Margins margins)
        {
            margins = new Margins();
            switch (marginPreset.SelectedIndex)
            {
                case 0:
                    return false;
                case 1:
                    return true;
                case 2:
                    margins.Top = 1;
                    return true;
                case 3:
                    margins.Top = SystemTopFrame();
                    return true;
                case 4:
                    margins.Left = -1;
                    margins.Right = -1;
                    margins.Top = -1;
                    margins.Bottom = -1;
                    return true;
                default:
                    return TryGetCustomMargin(leftMargin, "Left", out margins.Left)
                        && TryGetCustomMargin(rightMargin, "Right", out margins.Right)
                        && TryGetCustomMargin(topMargin, "Top", out margins.Top)
                        && TryGetCustomMargin(bottomMargin, "Bottom", out margins.Bottom);
            }
        }

        void ApplyMargins()
        {
            if (subject == null)
            {
                UpdateStatus("Create the subject first.");
                return;
            }

            if (!TryGetMargins(out var margins))
            {
                if (marginPreset.SelectedIndex == 0)
                    UpdateStatus("No DWM call selected.");
                return;
            }

            var hr = DwmExtendFrameIntoClientArea(subjectHwnd, ref margins);
            lastMargins =
                $"DWM margins L={margins.Left}, R={margins.Right}, T={margins.Top}, B={margins.Bottom}, HR=0x{hr:X8}";
            UpdateStatus(hr == 0 ? "DWM margins applied." : "DWM margin call failed.");
        }

        void Recreate()
        {
            subject?.Close();

            subjectApi = apiMode.SelectedIndex;
            subjectEcitb = initialEcitb.IsChecked == true;
            lastMargins = "DWM margins: never called";

            subjectContent = (FrameworkElement)XamlReader.Load(WindowXaml);
            subject = new Window
            {
                Title = "ECITB / DWM margin subject",
                Content = subjectContent
            };
            subjectHwnd = WinRT.Interop.WindowNative.GetWindowHandle(subject);

            if (subjectApi == 0)
                subject.ExtendsContentIntoTitleBar = subjectEcitb;
            else
                subject.AppWindow.TitleBar.ExtendsContentIntoTitleBar = subjectEcitb;

            var scale = GetDpiForWindow(subjectHwnd) / 96.0;
            subject.AppWindow.Resize(new SizeInt32((int)(640 * scale), (int)(360 * scale)));

            if (applyBeforeActivation.IsChecked == true)
                ApplyMargins();

            subject.Closed += (_, _) =>
            {
                subject = null;
                subjectContent = null;
                subjectHwnd = IntPtr.Zero;
                UpdateStatus("Subject closed.");
            };
            subject.Activate();
            UpdateStatus("Subject created.");
        }

        recreateButton.Click += (_, _) => Recreate();
        applyMarginsButton.Click += (_, _) => ApplyMargins();
        enableEcitbButton.Click += (_, _) => SetEcitb(true);
        disableEcitbButton.Click += (_, _) => SetEcitb(false);
        root.Loaded += (_, _) => Recreate();
        root.Unloaded += (_, _) => subject?.Close();
    }
}
