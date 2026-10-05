// repro: Window ECITB High Contrast top-border comparison
// sdk: match
// payload: none

using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.UI.Xaml.Markup;

class Repro
{
    const string Xaml = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              Background="{ThemeResource ApplicationPageBackgroundThemeBrush}">
            <TextBlock Margin="16" Text="Focus this controller for the inactive capture."
                       TextWrapping="Wrap" />
        </Grid>
        """;

    const string SubjectXaml = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              Background="{ThemeResource ApplicationPageBackgroundThemeBrush}">
            <StackPanel Margin="24,64,24,24" Spacing="12">
                <TextBlock Text="Window.ExtendsContentIntoTitleBar"
                           FontSize="20" />
                <TextBlock Text="High Contrast Black" FontSize="16" />
            </StackPanel>
        </Grid>
        """;

    static Window subject;

    static void OnProcessLaunch()
    {
        if (Environment.GetEnvironmentVariable("WINUI_HC_VARIANT") == "minimal")
        {
            EnableXamlOptionalChange(8948);
            Log("Enabled XamlChangeId.FixWindowTopBorder (8948) before XAML startup.");
        }
    }

    static void Setup(FrameworkElement root, Window runnerWindow)
    {
        runnerWindow.AppWindow.MoveAndResize(new RectInt32(20, 560, 580, 180));
        subject = new Window
        {
            Title = "Window ECITB - High Contrast",
            Content = (UIElement)XamlReader.Load(SubjectXaml),
            ExtendsContentIntoTitleBar = true
        };
        subject.AppWindow.MoveAndResize(new RectInt32(240, 160, 640, 360));
        subject.Activate();

        var output = Environment.GetEnvironmentVariable("WINUI_HC_OUTPUT");
        if (string.IsNullOrEmpty(output))
            throw new InvalidOperationException("WINUI_HC_OUTPUT must select an output directory.");

        string modulePath = null;
        foreach (ProcessModule module in Process.GetCurrentProcess().Modules)
        {
            if (string.Equals(module.ModuleName, "Microsoft.ui.xaml.dll",
                              StringComparison.OrdinalIgnoreCase))
                modulePath = module.FileName;
        }
        if (modulePath == null)
            throw new InvalidOperationException("The native WinUI module was not found.");

        using var stream = System.IO.File.OpenRead(modulePath);
        var hash = Convert.ToHexString(SHA256.HashData(stream));
        var version = FileVersionInfo.GetVersionInfo(modulePath).FileVersion;
        var subjectHandle = WinRT.Interop.WindowNative.GetWindowHandle(subject);
        var controllerHandle = WinRT.Interop.WindowNative.GetWindowHandle(runnerWindow);
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            ProcessId = Environment.ProcessId,
            SubjectHwnd = subjectHandle.ToInt64(),
            ControllerHwnd = controllerHandle.ToInt64(),
            NativeModule = modulePath,
            NativeVersion = version,
            NativeSha256 = hash,
            WindowEcitb = subject.ExtendsContentIntoTitleBar,
            ChangeEnabled = Environment.GetEnvironmentVariable("WINUI_HC_VARIANT") == "minimal"
        });
        System.IO.File.WriteAllText(System.IO.Path.Combine(output, "ready.json"), json);
        Log(json);
    }
}
