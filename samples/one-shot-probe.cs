// repro: Awaitable one-shot probe
// wasdk: 2.2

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

    static void Setup(ReproContext context)
    {
        Log($"Setup: loaded={context.Root.IsLoaded}");
    }

    static async Task ProbeAsync(
        ReproContext context,
        CancellationToken cancellationToken)
    {
        Log($"ProbeAsync: loaded={context.Root.IsLoaded}, xamlRoot={context.Root.XamlRoot is not null}");
        await Task.Delay(500, cancellationToken);

        var status = (TextBlock)context.Root.FindName("Status");
        status.Text = "Probe complete";
        ((Grid)context.Root).Background = new SolidColorBrush(
            Microsoft.UI.ColorHelper.FromArgb(255, 34, 102, 204));
        Log("ProbeAsync completed.");
    }
}
