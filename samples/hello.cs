// repro: Hello, world
// theme: Default
// flow:  LeftToRight

/*
HELLO WORLD TOUR

This file shows the basic ReproStudio shape:

- Xaml declares the UI.
- Setup receives the parsed XAML root and the Runner Window directly.
- FindName connects C# to named controls.
- Events update the UI, await work, and write to Log.

Change the greeting or a control, then save. The Runner refreshes without a
project rebuild. Each save starts the snippet's state over.

The bordered control section below the app belongs to ReproStudio, not this
repro. Pin keeps the Runner on top, Open launches your editor, Settings chooses
the editor, and Versions changes the SDK and native runtime.

Optional headers go above this comment. For example:
  // winappsdk: 2.2
  // winapp-runtime: match
  // winui-runtime: match
  // payload: D:\my-winui-build
  // packaged: yes
  // theme: Light
  // flow: RightToLeft

Use --headless --no-watch to save ReproStudio.png and exit. See
samples\full-header.cs for all headers, samples\cswin32.cs for generated Win32
bindings, and docs\guide.md for the full workflow. Only run repro files you trust.
*/

class Repro
{
    const string Xaml = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              Padding="20"
              Background="{ThemeResource ApplicationPageBackgroundThemeBrush}">
            <Border MaxWidth="640"
                    Padding="20"
                    HorizontalAlignment="Center"
                    VerticalAlignment="Top"
                    Background="{ThemeResource CardBackgroundFillColorDefaultBrush}"
                    BorderBrush="{ThemeResource CardStrokeColorDefaultBrush}"
                    BorderThickness="1"
                    CornerRadius="{ThemeResource ControlCornerRadius}">
                <StackPanel Spacing="12">
                    <TextBlock Text="Hello, world!"
                               Style="{StaticResource TitleTextBlockStyle}" />
                    <TextBlock Text="Edit this file and save. The preview updates without rebuilding a project."
                               TextWrapping="Wrap" />
                    <TextBlock Text="Who should we greet?"
                               Style="{StaticResource CaptionTextBlockStyle}" />
                    <Grid ColumnSpacing="8">
                        <Grid.ColumnDefinitions>
                            <ColumnDefinition Width="*" />
                            <ColumnDefinition Width="Auto" />
                            <ColumnDefinition Width="Auto" />
                        </Grid.ColumnDefinitions>
                        <TextBox x:Name="NameBox"
                                 Text="World"
                                 AutomationProperties.Name="Who should we greet?"
                                 AutomationProperties.AutomationId="HelloName" />
                        <Button x:Name="HelloButton"
                                Grid.Column="1"
                                Content="Say hello"
                                AutomationProperties.AutomationId="HelloButton" />
                        <ProgressRing x:Name="GreetingProgress"
                                      Grid.Column="2"
                                      Width="20"
                                      Height="20"
                                      IsActive="False"
                                      VerticalAlignment="Center" />
                    </Grid>
                    <TextBlock x:Name="GreetingText"
                               Text="Hello, World!"
                               FontSize="28"
                               TextWrapping="Wrap" />
                    <Grid ColumnSpacing="12">
                        <Grid.ColumnDefinitions>
                            <ColumnDefinition Width="Auto" />
                            <ColumnDefinition Width="*" />
                        </Grid.ColumnDefinitions>
                        <TextBlock Text="Greeting size"
                                   VerticalAlignment="Center" />
                        <Slider x:Name="SizeSlider"
                                Grid.Column="1"
                                Minimum="20"
                                Maximum="40"
                                StepFrequency="2"
                                Value="28"
                                AutomationProperties.Name="Greeting size"
                                AutomationProperties.AutomationId="GreetingSize" />
                    </Grid>
                </StackPanel>
            </Border>
        </Grid>
        """;

    static void Setup(FrameworkElement root, Window window)
    {
        window.Title = "Hello, ReproStudio!";

        var nameBox = (TextBox)root.FindName("NameBox");
        var button = (Button)root.FindName("HelloButton");
        var progress = (ProgressRing)root.FindName("GreetingProgress");
        var greeting = (TextBlock)root.FindName("GreetingText");
        var size = (Slider)root.FindName("SizeSlider");

        size.ValueChanged += (_, _) => greeting.FontSize = size.Value;
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            progress.IsActive = true;
            await Task.Delay(300);

            string who = string.IsNullOrWhiteSpace(nameBox.Text)
                ? "World"
                : nameBox.Text.Trim();
            greeting.Text = $"Hello, {who}!";
            Log($"Greeted {who}. The event resumed on the XAML thread.");

            progress.IsActive = false;
            button.IsEnabled = true;
        };

        Log("Hello sample ready. Change the name, click the button, or move the slider.");
    }

    // OPTIONAL LIFECYCLE HOOKS
    // Uncomment a whole block to try it. Keep at most one method with each name.

    // Runs once before WinUI starts, not on every save. Editing it restarts the
    // Runner. Configure process-wide state here; there is no Window or XAML yet.
    // static void OnProcessLaunch()
    // {
    //     Log("Process launch: before WinUI initialization.");
    // }

    // The shorter Setup variants can replace the active Setup above.
    // Setup runs on each render, before the root is attached or loaded.
    // static void Setup(FrameworkElement root)
    // {
    //     Log($"Setup: root type = {root.GetType().Name}, loaded = {root.IsLoaded}.");
    // }
    //
    // static void Setup(Window window)
    // {
    //     window.Title = "Hello from Setup!";
    // }
    //
    // static void Setup()
    // {
    //     Log("Setup: no parameters needed.");
    // }
    //
    // static void Setup(FrameworkElement root, Window window)
    // {
    //     window.Title = "Hello from Setup!";
    //     Log($"Setup: loaded = {root.IsLoaded}.");
    // }

    // Runs after the root is loaded, attached to XamlRoot, and initially laid out.
    // This is not a compositor-presentation guarantee. Use cancellation for waits.
    // With --no-watch, completion stops the Runner; screenshots follow completion.
    // In watch mode it runs again on each save and leaves the Runner open.
    // static async Task ProbeAsync(
    //     FrameworkElement root,
    //     Window window,
    //     CancellationToken cancellationToken)
    // {
    //     await Task.Delay(500, cancellationToken);
    //     var greeting = (TextBlock)root.FindName("GreetingText");
    //     greeting.Text = "Hello from ProbeAsync!";
    //     Log($"Probe: size = {root.ActualWidth} x {root.ActualHeight}.");
    //     Log($"UI thread: {window.DispatcherQueue.HasThreadAccess}.");
    //     Log("""@result {"case":"greeting","step":"probe","passed":true,"observations":{"text":"Hello from ProbeAsync!"}}""");
    // }
}
