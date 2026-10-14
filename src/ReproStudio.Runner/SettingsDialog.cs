using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using ReproStudio.Shared;
using ReproStudio_Runner.Services;
using Windows.Storage.Pickers;

namespace ReproStudio_Runner;

/// <summary>Local, version-independent editor settings. No watching host is required.</summary>
internal sealed class SettingsDialog : ContentDialog, IDisposable
{
    private readonly string _preferencesPath;
    private readonly nint _hwnd;
    private readonly Action<string> _reportError;
    private readonly CancellationTokenSource _lifetime;
    private readonly RadioButton _stable = new() { Content = "Stable Visual Studio Code (new window)", GroupName = "EditorKind" };
    private readonly RadioButton _custom = new() { Content = "Custom editor", GroupName = "EditorKind" };
    private readonly TextBox _executable = new() { Header = "Editor executable (.exe)" };
    private readonly Button _browse = new() { Content = "Browse for editor..." };
    private readonly TextBox _arguments = new()
    {
        Header = "Arguments - one argument per line",
        AcceptsReturn = true,
        TextWrapping = TextWrapping.NoWrap,
        MinHeight = 96,
        MaxHeight = 160,
    };
    private readonly StackPanel _customPanel = new() { Spacing = 8 };
    private readonly StackPanel _panel = new() { Spacing = 12, MinWidth = 320 };
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };
    private readonly InfoBar _error = new() { Severity = InfoBarSeverity.Error, IsClosable = false };
    private readonly Grid _content = new() { RowSpacing = 8 };
    private bool _isSaving;
    private bool _isBrowsing;
    private bool _isClosed;

    internal RunnerEditorPreferences? SavedEditor { get; private set; }

    public SettingsDialog(RunnerEditorPreferences editor, string preferencesPath, nint hwnd,
        CancellationToken ct, Action<string> reportError)
    {
        _preferencesPath = preferencesPath;
        _hwnd = hwnd;
        _reportError = reportError;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Title = "Settings";
        PrimaryButtonText = "Save";
        CloseButtonText = "Cancel";
        // Enter in the argument editor inserts a line, rather than saving unexpectedly.
        DefaultButton = ContentDialogButton.None;
        MainWindow.SetControlIdentity(this, "RunnerSettingsDialog", "Runner editor settings");
        MainWindow.SetControlIdentity(_stable, "SettingsEditorVsCode", "Stable Visual Studio Code, new window");
        MainWindow.SetControlIdentity(_custom, "SettingsEditorCustom", "Custom editor");
        MainWindow.SetControlIdentity(_executable, "SettingsEditorExecutable", "Editor executable, absolute .exe path");
        MainWindow.SetControlIdentity(_browse, "SettingsEditorBrowse", "Browse for editor executable");
        MainWindow.SetControlIdentity(_arguments, "SettingsEditorArguments", "Editor arguments, one per line, including one standalone file placeholder");
        ScrollViewer.SetVerticalScrollBarVisibility(_arguments, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_arguments, ScrollBarVisibility.Auto);
        AutomationProperties.SetAutomationId(_error, "SettingsEditorError");
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Polite);
        _executable.Text = editor.ExecutablePath ?? string.Empty;
        _arguments.Text = string.Join(Environment.NewLine, editor.Arguments);
        _stable.IsChecked = editor.Kind == RunnerEditorPreferences.VsCode;
        _custom.IsChecked = editor.Kind == RunnerEditorPreferences.Custom;
        _panel.Children.Add(new TextBlock
        {
            Text = "Open original repro in",
            Style = Application.Current.Resources["SubtitleTextBlockStyle"] as Style,
        });
        _panel.Children.Add(_stable);
        _panel.Children.Add(_custom);
        _panel.Children.Add(new TextBlock
        {
            Text = "VS Code starts Code.exe directly with --new-window and -- followed by the original file. No command shim or shell is used.",
            TextWrapping = TextWrapping.Wrap,
        });
        _customPanel.Children.Add(_executable);
        _customPanel.Children.Add(_browse);
        _customPanel.Children.Add(_arguments);
        _customPanel.Children.Add(new TextBlock
        {
            Text = "Use the editor's own fully qualified .exe, not a shell or script. Each line is one literal argument; spaces and quotes are not parsed. Include exactly one line containing {file}, without quotes. It is replaced by the exact original path as one argument. Empty lines are empty arguments; other lines are unchanged. Example: --new-window, --, and {file} on three separate lines. Only run editors you trust.",
            TextWrapping = TextWrapping.Wrap,
        });
        _panel.Children.Add(_customPanel);
        _panel.Children.Add(new TextBlock
        {
            Text = "Saved for all Runner windows and runtime sessions in:\n" + preferencesPath,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        });
        _customPanel.Visibility = _custom.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        _scroll.Content = _panel;
        _content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _content.Children.Add(_scroll);
        var errorScroll = new ScrollViewer
        {
            Content = _error,
            MaxHeight = 120,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Grid.SetRow(errorScroll, 1);
        _content.Children.Add(errorScroll);
        Content = _content;
        _stable.Checked += ModeChanged;
        _custom.Checked += ModeChanged;
        _browse.Click += BrowseClickedAsync;
        Opened += DialogOpened;
        SizeChanged += DialogSizeChanged;
        Closing += DialogClosing;
        Closed += DialogClosed;
        PrimaryButtonClick += SaveClickedAsync;
        try { CodeEditor.Validate(editor); }
        catch (Exception ex) when (MainWindow.IsToolbarFailure(ex))
        {
            ReportError("Saved " + CodeEditor.Describe(editor) + " settings are invalid. " + ex.Message);
        }
    }

    private void DialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args) => UpdateContentHeight();

    private void DialogSizeChanged(object sender, SizeChangedEventArgs args) => UpdateContentHeight();

    private void UpdateContentHeight()
    {
        if (XamlRoot is { } root)
            _content.MaxHeight = Math.Max(160, root.Size.Height - 180);
    }

    private void ModeChanged(object sender, RoutedEventArgs args) =>
        _customPanel.Visibility = _custom.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    private RunnerEditorPreferences ReadEditor()
    {
        if (_stable.IsChecked == true) return new RunnerEditorPreferences();
        if (_custom.IsChecked != true)
            throw new ArgumentException("Choose stable VS Code or Custom editor.");
        return new RunnerEditorPreferences
        {
            Kind = RunnerEditorPreferences.Custom,
            ExecutablePath = _executable.Text,
            Arguments = _arguments.Text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'),
        };
    }

    private async void BrowseClickedAsync(object sender, RoutedEventArgs args)
    {
        if (_isClosed || _isBrowsing || _isSaving) return;
        _isBrowsing = true;
        SetBusy(true);
        try
        {
            // Use the same HWND-initialized Windows picker as RuntimeWindow (1809-compatible).
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".exe");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
            var file = await picker.PickSingleFileAsync().AsTask(_lifetime.Token);
            if (!_isClosed && file is not null) _executable.Text = file.Path;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (MainWindow.IsToolbarFailure(ex))
        {
            if (!_isClosed) ReportError("Could not browse for an editor. Enter its absolute .exe path instead. " + ex.Message);
        }
        finally
        {
            _isBrowsing = false;
            if (!_isClosed) SetBusy(false);
        }
    }

    private async void SaveClickedAsync(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (_isClosed || _isSaving || _isBrowsing) return;
        var deferral = args.GetDeferral();
        _isSaving = true;
        SetBusy(true);
        RunnerEditorPreferences? editor = null;
        try
        {
            editor = ReadEditor();
            await Task.Run(() =>
            {
                CodeEditor.Validate(editor);
                RunnerPreferences.UpdateEditor(_preferencesPath, editor);
            }, _lifetime.Token);
            if (!_isClosed)
            {
                SavedEditor = editor;
                args.Cancel = false;
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (MainWindow.IsToolbarFailure(ex))
        {
            if (!_isClosed) ReportError("Could not save " + (editor is null ? "editor" : CodeEditor.Describe(editor))
                + " settings. " + ex.Message);
        }
        finally
        {
            _isSaving = false;
            if (!_isClosed) SetBusy(false);
            deferral.Complete();
        }
    }

    private void SetBusy(bool isBusy)
    {
        _scroll.IsEnabled = !isBusy;
        IsPrimaryButtonEnabled = !isBusy;
        CloseButtonText = isBusy ? string.Empty : "Cancel";
    }

    private void ReportError(string message)
    {
        _error.Title = "Editor settings";
        _error.Message = message;
        _error.IsOpen = true;
        _reportError(message + " (preferences: " + _preferencesPath + ")");
    }

    private void DialogClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if ((_isSaving || _isBrowsing) && !_isClosed) args.Cancel = true;
    }

    private void DialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args) => Dispose();

    public void Dispose()
    {
        if (_isClosed) return;
        _isClosed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        _stable.Checked -= ModeChanged;
        _custom.Checked -= ModeChanged;
        _browse.Click -= BrowseClickedAsync;
        Opened -= DialogOpened;
        SizeChanged -= DialogSizeChanged;
        Closing -= DialogClosing;
        Closed -= DialogClosed;
        PrimaryButtonClick -= SaveClickedAsync;
    }
}
