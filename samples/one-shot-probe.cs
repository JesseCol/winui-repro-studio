// repro: Awaitable one-shot probe
// winappsdk: 2.2

class Repro
{
    const string Xaml = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              Padding="24" Background="#662244">
            <TextBlock x:Name="Status"
                       Text="Waiting for ProbeAsync..."
                       Foreground="White"
                       FontSize="28"
                       TextWrapping="Wrap"
                       HorizontalAlignment="Center"
                       VerticalAlignment="Center" />
        </Grid>
        """;

    static void Setup(FrameworkElement root, Window window)
    {
        window.Title = "One-shot probe";
        Log($"Setup: loaded={root.IsLoaded}");
    }

    static async Task ProbeAsync(
        FrameworkElement root,
        Window window,
        CancellationToken cancellationToken)
    {
        Log($"ProbeAsync: loaded={root.IsLoaded}, xamlRoot={root.XamlRoot is not null}, uiThread={window.DispatcherQueue.HasThreadAccess}");
        Log("@result " + System.Text.Json.JsonSerializer.Serialize(new
        {
            @case = "layout",
            step = "ready",
            passed = root.IsLoaded && root.XamlRoot is not null,
            observations = new { width = root.ActualWidth, height = root.ActualHeight }
        }));
        await Task.Delay(500, cancellationToken);

        var status = (TextBlock)root.FindName("Status");
        status.Text = "Probe complete";
        ((Grid)root).Background = new SolidColorBrush(
            Microsoft.UI.ColorHelper.FromArgb(255, 34, 102, 204));
        Log("""@result {"case":"greeting","step":"updated","passed":true,"observations":{"text":"Probe complete"}}""");
        Log("ProbeAsync completed.");
    }
}
