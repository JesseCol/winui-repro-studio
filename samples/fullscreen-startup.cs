// repro: Open directly in fullscreen
// winappsdk: 2.2
// payload: none

using Microsoft.UI.Xaml.Markup;
using Windows.System;

// Run: dotnet run -- samples\fullscreen-startup.cs
// Use a new Window: the Runner window is already visible when Setup runs.
// Close with Escape, Alt+F4, or the button. Save the file to try again.
class Repro
{
    const string Xaml = """
        <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Padding="24" Spacing="12">
            <TextBlock Text="Fullscreen startup" Style="{StaticResource TitleTextBlockStyle}" />
            <TextBlock Text="A separate WinUI window opens directly in fullscreen. Close it to return here."
                       TextWrapping="Wrap" />
            <Button x:Name="OpenButton" Content="Open fullscreen window"
                    AutomationProperties.Name="Open fullscreen window"
                    AutomationProperties.AutomationId="OpenFullscreenWindow" />
        </StackPanel>
        """;

    const string FullscreenXaml = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              Background="{ThemeResource SolidBackgroundFillColorBaseBrush}">
            <StackPanel Margin="32" Spacing="16" MaxWidth="720"
                        HorizontalAlignment="Center" VerticalAlignment="Center">
                <TextBlock Text="Opened directly in fullscreen"
                           Style="{StaticResource TitleTextBlockStyle}" TextWrapping="Wrap" />
                <TextBlock Text="This is a separate WinUI Window, not the ReproStudio preview."
                           TextWrapping="Wrap" />
                <TextBlock Text="AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);&#10;window.Activate();"
                           FontFamily="Consolas" TextWrapping="Wrap" IsTextSelectionEnabled="True" />
                <TextBlock Text="The presenter is set before the first Activate call. No maximization or manual monitor sizing."
                           TextWrapping="Wrap" />
                <Button x:Name="CloseButton" Content="Close fullscreen window (Esc)"
                        AutomationProperties.Name="Close fullscreen window"
                        AutomationProperties.AutomationId="CloseFullscreenWindow" />
            </StackPanel>
        </Grid>
        """;

    static void Setup(FrameworkElement root)
    {
        var openButton = (Button)root.FindName("OpenButton");
        Window fullscreenWindow = null;

        void OpenFullscreen()
        {
            var content = (FrameworkElement)XamlReader.Load(FullscreenXaml);
            content.RequestedTheme = root.ActualTheme;
            var window = new Window
            {
                Title = "Fullscreen startup repro",
                Content = content,
            };
            fullscreenWindow = window;
            openButton.IsEnabled = false;
            window.Closed += (_, _) =>
            {
                fullscreenWindow = null;
                openButton.IsEnabled = true;
                Log("Fullscreen window closed.");
            };

            var closeButton = (Button)content.FindName("CloseButton");
            closeButton.Click += (_, _) => window.Close();
            var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
            escape.Invoked += (_, args) =>
            {
                args.Handled = true;
                window.Close();
            };
            content.KeyboardAccelerators.Add(escape);

            // The order is the repro: configure the hidden window, then show it.
            window.AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            Log($"Before Activate: presenter={window.AppWindow.Presenter.Kind}, visible={window.AppWindow.IsVisible}");
            window.Activate();
        }

        openButton.Click += (_, _) => OpenFullscreen();
        root.Loaded += (_, _) => OpenFullscreen();
        // Hot reload replaces the preview root; do not leave its window behind.
        root.Unloaded += (_, _) => fullscreenWindow?.Close();
    }
}
