using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace ReproStudio_Runner;

/// <summary>Stable Runner services supplied to a repro lifecycle method.</summary>
public sealed class ReproContext
{
    internal ReproContext(FrameworkElement root, Window window, Guid requestId)
    {
        Root = root ?? throw new ArgumentNullException(nameof(root));
        Window = window ?? throw new ArgumentNullException(nameof(window));
        RequestId = requestId;
        DispatcherQueue = window.DispatcherQueue;
    }

    public FrameworkElement Root { get; }

    public Window Window { get; }

    public DispatcherQueue DispatcherQueue { get; }

    public Guid RequestId { get; }
}
