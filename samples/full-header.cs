// repro:      Launch and display options
// winappsdk:       2.2
// winui-sdk:       default
// winapp-runtime:  match
// winui-runtime:   match
// payload:    none
// packaged:   no
// theme:      Dark
// flow:       LeftToRight
// dpi:        100
// background: #1F1F2E

// Launch and display headers, with a note on each. Copy this file as a starting
// point for a new repro and delete the lines you don't need - every key is
// optional, and order doesn't matter. For automatic Win32 bindings, see cswin32.cs.
//
//   repro       Friendly name. Shows up in the runner's title bar.
//   winappsdk   APIs to compile against: a package version or latest (default).
//               from-winui uses the selected winui-sdk package's dependencies.
//               Advanced: match follows the runtime; base keeps bundled APIs.
//   winui-sdk   WinUI managed APIs: a version, a full .nupkg, or default.
//               default follows WinAppSDK. An override cannot use base APIs.
//   winapp-runtime  Native version: match (default), latest, or a package version.
//               match follows WinAppSDK. Partial "2.2" picks newest 2.2.x.
//               Press V in the console, or use ReproStudio --list, to see versions.
//               Write an exact version (for example 2.2.0) to pin it and skip
//               the version-list lookup.
//   winui-runtime  match (default) follows WinUI SDK; runtime follows WinAppRuntime.
//               Or choose a version or local .nupkg (relative to this file).
//   payload     Native .dll path or folder of files to copy over the runner.
//               A DLL path copies only that file, not its siblings. Relative
//               paths resolve next to this file. "none" ignores the default
//               payload\ folder. Payload sources are not watched; save this
//               file or relaunch after rebuilding to pick up the change.
//   packaged    yes/no. Registers the runner as a loose-layout package so it
//               runs with real package identity. Needs Developer Mode.
//   theme       Default | Light | Dark
//   flow        LeftToRight | RightToLeft
//   dpi         100 to 400. Scale factor the runner launches at.
//   background  Stage colour behind your XAML. Any XAML colour string.
//
// Pin is a Runner preference, not a header. The toolbar remembers it across runs.
// Legacy sdk/wasdk/winui headers still work. SDK/runtime choices, payload,
// packaged and dpi relaunch the runner, so they take a couple of seconds.
// theme, flow and background apply live on save.

class Repro
{
    const string Xaml = """
        <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Padding="24" Spacing="12">
            <TextBlock Text="Launch and display options" Style="{StaticResource TitleTextBlockStyle}" />
            <TextBlock Text="Change a header and save. Display options update here; runtime options restart the Runner."
                       TextWrapping="Wrap" />
            <TextBlock x:Name="Details" TextWrapping="Wrap" />
            <Button x:Name="WhatAmIRunning" AutomationProperties.AutomationId="WhatAmIRunning"
                    Content="What am I running?" />
        </StackPanel>
        """;

    static void Setup(FrameworkElement root, Window window)
    {
        window.Title = "Launch and display options";

        if (root.FindName("Details") is TextBlock details)
        {
            // The host applies theme and flow when it attaches the repro to the stage.
            root.Loaded += (_, _) =>
                details.Text = $"Theme is {root.ActualTheme}, flow is {root.FlowDirection}.";
        }

        if (root.FindName("WhatAmIRunning") is Button button)
        {
            button.Click += (s, e) =>
            {
                // The runner's footer already shows the loaded Microsoft.ui.xaml.dll
                // version. This just proves your C# is running against it.
                var xaml = typeof(Button).Assembly.GetName();
                Log($"Managed projection: {xaml.Name} {xaml.Version}");
                Log("Native version is in the footer - that's the one that changes.");
            };
        }
    }
}
