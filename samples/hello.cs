// repro: Hello, world
// theme: Default
// flow:  LeftToRight

/*
HELLO WORLD TOUR

This file shows the basic ReproStudio shape:

- Xaml declares the UI.
- Setup receives the root and Window through ReproContext.
- FindName connects C# to named controls.
- Events update the UI, await work, and write to Log.

Change the greeting or a control, then save. The Runner refreshes without a
project rebuild. Each save starts the snippet's state over.

The bordered control section below the app belongs to ReproStudio, not this
repro. Pin keeps the Runner on top, Open in VS Code opens this file, and Runtime
changes the selected SDK/API and native runtime.

Optional headers go above this comment. For example:
  // wasdk: 2.2
  // sdk: match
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

    static void Setup(ReproContext context)
    {
        context.Window.Title = "Hello, ReproStudio!";

        var nameBox = (TextBox)context.Root.FindName("NameBox");
        var button = (Button)context.Root.FindName("HelloButton");
        var progress = (ProgressRing)context.Root.FindName("GreetingProgress");
        var greeting = (TextBlock)context.Root.FindName("GreetingText");
        var size = (Slider)context.Root.FindName("SizeSlider");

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
}
