using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using ReproStudio.Shared;
using ReproStudio_Runner.Services;

namespace ReproStudio_Runner;

public sealed partial class MainWindow
{
    private readonly AppBarToggleButton _pinButton = new() { Icon = new SymbolIcon(Symbol.Pin), Label = "Pin", IsEnabled = false };
    private readonly AppBarButton _codeButton = new() { Icon = new SymbolIcon(Symbol.Edit), Label = "Open in VS Code", IsEnabled = false };
    private readonly AppBarButton _runtimeButton = new() { Icon = new SymbolIcon(Symbol.Refresh), Label = "Versions", IsEnabled = false };
    private readonly AppBarButton _settingsButton = new() { Icon = new SymbolIcon(Symbol.Setting), Label = "Settings", IsEnabled = false };
    private readonly InfoBar _toolbarErrorBar = new() { IsClosable = true, Severity = InfoBarSeverity.Error };
    private readonly CancellationTokenSource _toolbarLifetime = new();
    private DispatcherQueueTimer? _hostTimer;
    private Snippet? _toolbarSnippet;
    private string? _preferencesPath;
    private bool _preferencesInitialized;
    private RuntimeWindow? _runtimeWindow;
    private SettingsDialog? _settingsDialog;
    private bool _isSettingsOpening;
    private bool _isCodeOpening;
    private bool _isLoadingPreferences;

    private bool HasToolbarDialog => _settingsDialog is not null || _isSettingsOpening;

    private CommandBar BuildToolbar()
    {
        SetControlIdentity(_pinButton, "RunnerPin", "Keep Runner on top");
        SetControlIdentity(_codeButton, "RunnerOpenCode", "Open original repro in Visual Studio Code");
        SetControlIdentity(_runtimeButton, "RunnerRuntime", "Versions: choose SDK APIs and native runtime versions");
        SetControlIdentity(_settingsButton, "RunnerSettings", "Configure editor settings");
        SetControlIdentity(_toolbarErrorBar, "RunnerToolbarError", "Runner control error");
        AutomationProperties.SetLiveSetting(_toolbarErrorBar, AutomationLiveSetting.Polite);
        ToolTipService.SetToolTip(_pinButton, "Keep this window above other windows. Remembered across launches; never changes the repro.");
        _pinButton.Click += PinClickedAsync;
        _codeButton.Click += CodeClickedAsync;
        _runtimeButton.Click += RuntimeClicked;
        _settingsButton.Click += SettingsClickedAsync;
        var bar = new CommandBar { DefaultLabelPosition = CommandBarDefaultLabelPosition.Right };
        AutomationProperties.SetAutomationId(bar, "RunnerToolbar");
        bar.PrimaryCommands.Add(_pinButton);
        bar.PrimaryCommands.Add(_codeButton);
        bar.PrimaryCommands.Add(_runtimeButton);
        bar.PrimaryCommands.Add(_settingsButton);
        _hostTimer = DispatcherQueue.CreateTimer();
        _hostTimer.Interval = TimeSpan.FromSeconds(1);
        _hostTimer.Tick += HostTimerTick;
        _hostTimer.Start();
        return bar;
    }

    internal static void SetControlIdentity(DependencyObject control, string id, string name)
    {
        AutomationProperties.SetAutomationId(control, id);
        AutomationProperties.SetName(control, name);
    }

    private void UpdateToolbar(Snippet snippet)
    {
        _toolbarSnippet = snippet;
        _runtimeWindow?.UpdateSnapshot(snippet);
        ToolTipService.SetToolTip(_codeButton, snippet.SourcePath ?? "Original source path unavailable; run with a current host.");
        _apiText.Text = "Build against: " + LoadedSdk.Describe(snippet)
            + "\nRun against: " + LoadedSdk.DescribeRuntime(snippet);
        ToolTipService.SetToolTip(_apiText, LoadedSdk.Context(snippet));
        if (!_preferencesInitialized)
        {
            _preferencesInitialized = true;
            _preferencesPath = snippet.PreferencesPath;
            _isLoadingPreferences = true;
            _ = LoadPreferencesAsync();
        }
        UpdateRuntimeAvailability();
    }

    private string RequirePreferencesPath()
    {
        if (string.IsNullOrEmpty(_preferencesPath) || !Path.IsPathFullyQualified(_preferencesPath))
            throw new InvalidOperationException("The host did not provide an absolute preference path. Run with a current host.");
        return _preferencesPath;
    }

    private void UpdateEditorLabel(RunnerEditorPreferences editor)
    {
        _codeButton.Label = CodeEditor.ButtonLabel(editor);
        AutomationProperties.SetName(_codeButton, "Open original repro in " + CodeEditor.Describe(editor));
    }

    private async Task LoadPreferencesAsync()
    {
        try
        {
            string preferencesPath = RequirePreferencesPath();
            RunnerPreferences preferences = await Task.Run(() => RunnerPreferences.Load(preferencesPath), _toolbarLifetime.Token);
            if (_closed) return;
            UpdateEditorLabel(preferences.Editor);
            _topmost = preferences.IsPinned;
            SetTopmost(_topmost);
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) when (IsToolbarFailure(ex))
        {
            if (!_closed)
            {
                _codeButton.Label = "Open in configured editor";
                AutomationProperties.SetName(_codeButton, "Open original repro in configured editor; preferences could not be loaded");
                ShowToolbarError("Runner preferences", ex.Message + " (" + _preferencesPath + ")");
            }
        }
        finally
        {
            _isLoadingPreferences = false;
            if (!_closed)
            {
                _pinButton.IsEnabled = !_isHeadless && _preferencesPath is not null
                    && Path.IsPathFullyQualified(_preferencesPath);
                UpdateRuntimeAvailability();
            }
        }
    }

    private bool? ReadTopmost()
    {
        try { return AppWindow.Presenter is OverlappedPresenter presenter ? presenter.IsAlwaysOnTop : null; }
        catch (Exception ex) when (IsToolbarFailure(ex))
        {
            CrashLog.Log("Cannot read current Pin state: " + ex.Message);
            return null;
        }
    }

    private void SetTopmost(bool value)
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter)
            throw new InvalidOperationException("Pin requires a normal overlapped Runner window.");
        bool expected = !_isHeadless && value;
        presenter.IsAlwaysOnTop = expected;
        _pinButton.IsChecked = presenter.IsAlwaysOnTop;
        if (presenter.IsAlwaysOnTop != expected)
            throw new InvalidOperationException("Windows did not apply the requested always-on-top state.");
    }

    private async void PinClickedAsync(object sender, RoutedEventArgs e)
    {
        if (_closed || _isHeadless || _preferencesPath is null) return;
        bool previous = _topmost;
        _pinButton.IsEnabled = false;
        try
        {
            _topmost = _pinButton.IsChecked == true;
            SetTopmost(_topmost);
            bool isPinned = _topmost;
            await Task.Run(() => RunnerPreferences.UpdatePinned(_preferencesPath, isPinned), _toolbarLifetime.Token);
            if (!_closed) AppendLog("Pin " + (_topmost ? "on" : "off") + "; saved to " + _preferencesPath);
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) when (IsToolbarFailure(ex))
        {
            if (_closed) return;
            _topmost = previous;
            try { SetTopmost(previous); }
            catch (Exception rollback) when (IsToolbarFailure(rollback))
            {
                _pinButton.IsChecked = ReadTopmost();
                AppendLog("Could not restore previous Pin state: " + rollback.Message);
            }
            ShowToolbarError("Pin was not saved", ex.Message + " (" + _preferencesPath + ")");
        }
        finally { if (!_closed) _pinButton.IsEnabled = true; }
    }

    private async void CodeClickedAsync(object sender, RoutedEventArgs e)
    {
        if (_closed || _isHeadless || _isCodeOpening) return;
        _isCodeOpening = true;
        UpdateRuntimeAvailability();
        string? path = _toolbarSnippet?.SourcePath;
        RunnerEditorPreferences? editor = null;
        try
        {
            string preferencesPath = RequirePreferencesPath();
            RunnerPreferences preferences = await Task.Run(() => RunnerPreferences.Load(preferencesPath), _toolbarLifetime.Token);
            if (_closed) return;
            editor = preferences.Editor;
            UpdateEditorLabel(editor);
            string executable = await Task.Run(() => CodeEditor.Open(path, editor), _toolbarLifetime.Token);
            if (!_closed) AppendLog("Opened original repro in " + CodeEditor.Describe(editor) + ": " + path
                + " (executable: " + executable + ")");
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) when (IsToolbarFailure(ex))
        {
            if (!_closed) ShowToolbarError("Open in " + (editor is null ? "configured editor" : CodeEditor.Describe(editor)),
                ex.Message + " (source: " + path + "; preferences: " + _preferencesPath + ")");
        }
        finally
        {
            _isCodeOpening = false;
            if (!_closed) UpdateRuntimeAvailability();
        }
    }

    private async void SettingsClickedAsync(object sender, RoutedEventArgs e)
    {
        if (_closed || _isHeadless || HasToolbarDialog) return;
        // Reserve the dialog slot before awaiting the fresh preference read.
        _isSettingsOpening = true;
        UpdateRuntimeAvailability();
        try
        {
            string preferencesPath = RequirePreferencesPath();
            RunnerPreferences preferences = await Task.Run(() => RunnerPreferences.Load(preferencesPath), _toolbarLifetime.Token);
            if (_closed) return;
            UpdateEditorLabel(preferences.Editor);
            _settingsDialog = new SettingsDialog(preferences.Editor, preferencesPath, _hwnd,
                _toolbarLifetime.Token, message => ShowToolbarError("Settings", message))
            {
                XamlRoot = ((FrameworkElement)Content).XamlRoot,
            };
            await _settingsDialog.ShowAsync();
            if (!_closed && _settingsDialog.SavedEditor is { } editor)
            {
                UpdateEditorLabel(editor);
                AppendLog("Saved " + CodeEditor.Describe(editor) + " settings to " + preferencesPath);
            }
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) when (IsToolbarFailure(ex))
        {
            if (!_closed) ShowToolbarError("Settings", ex.Message + " (preferences: " + _preferencesPath + ")");
        }
        finally
        {
            _settingsDialog?.Dispose();
            _settingsDialog = null;
            _isSettingsOpening = false;
            if (!_closed) UpdateRuntimeAvailability();
        }
    }

    private void RuntimeClicked(object sender, RoutedEventArgs e)
    {
        if (_isHeadless) return;
        OpenVersionsWindow();
    }

    private void OpenVersionsWindow()
    {
        if (_closed) return;
        RuntimeWindow? newWindow = null;
        try
        {
            // A second toolbar click only reactivates; it never reloads or replaces the draft.
            if (_runtimeWindow is not null)
            {
                _runtimeWindow.BringForward();
                return;
            }
            if (_toolbarSnippet?.ControlHost?.IsAlive() != true || _requestPath is null) return;
            newWindow = new RuntimeWindow(_toolbarSnippet, new RunnerControlClient(_requestPath),
                this, _toolbarLifetime.Token, message => ShowToolbarError("SDK and runtime versions", message), _isHeadless);
            _runtimeWindow = newWindow;
            _runtimeWindow.Closed += RuntimeWindowClosed;
            UpdateRuntimeAvailability();
            _runtimeWindow.Show();
        }
        catch (Exception ex) when (IsToolbarFailure(ex))
        {
            newWindow?.Dispose();
            CrashLog.Log("Could not open Versions: " + ex);
            if (!_closed) ShowToolbarError("SDK and runtime versions",
                ex.Message.Length == 0 ? $"{ex.GetType().Name} (HRESULT 0x{ex.HResult:X8}). See runner.log." : ex.Message);
        }
    }

    private void RuntimeWindowClosed(object sender, WindowEventArgs args)
    {
        if (_runtimeWindow is not { } window || !ReferenceEquals(sender, window)) return;
        window.Closed -= RuntimeWindowClosed;
        _runtimeWindow = null;
        if (!_closed) UpdateRuntimeAvailability();
    }

    private void HostTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (!_closed) UpdateRuntimeAvailability();
    }

    private void UpdateRuntimeAvailability()
    {
        bool available = _toolbarSnippet?.ControlHost?.IsAlive() == true;
        _runtimeWindow?.UpdateHostAvailability(available);
        bool hasPreferencesPath = _preferencesPath is not null && Path.IsPathFullyQualified(_preferencesPath);
        _codeButton.IsEnabled = !_closed && !_isHeadless && !_isCodeOpening && hasPreferencesPath
            && _toolbarSnippet?.SourcePath is { } sourcePath && Path.IsPathFullyQualified(sourcePath);
        _settingsButton.IsEnabled = !_closed && !_isHeadless && !_isLoadingPreferences && hasPreferencesPath && !HasToolbarDialog;
        _runtimeButton.IsEnabled = !_closed && !_isHeadless && (_runtimeWindow is not null || available);
        ToolTipService.SetToolTip(_settingsButton, hasPreferencesPath
            ? "Choose and save the editor used to open the original repro. No watching host is required."
            : "Editor settings require a preference path from a current host.");
        ToolTipService.SetToolTip(_runtimeButton, _runtimeWindow is not null
            ? VersionStrings.GetString("VersionsReactivateHint")
            : available
            ? LoadedSdk.Context(_toolbarSnippet!) + "\nChoose WinAppSDK and WinUI SDK to build against; WinAppRuntime and WinUI Runtime to run against. Saves headers and restarts after preparation."
            : "SDK and runtime changes require a watching host. Run the repro again without --no-watch.");
    }

    private void ShowToolbarError(string title, string message)
    {
        if (_closed) return;
        _toolbarErrorBar.Title = title;
        _toolbarErrorBar.Message = message;
        _toolbarErrorBar.IsOpen = true;
        var peer = FrameworkElementAutomationPeer.FromElement(_toolbarErrorBar)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(_toolbarErrorBar);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        AppendLog(title + ": " + message);
    }

    internal static bool IsToolbarFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException
            or COMException or NotSupportedException or JsonException or TimeoutException
            or System.ComponentModel.Win32Exception or System.Security.SecurityException;

    private void CloseToolbar()
    {
        _toolbarLifetime.Cancel();
        _runtimeWindow?.Dispose();
        _settingsDialog?.Dispose();
        _toolbarLifetime.Dispose();
        _hostTimer?.Stop();
        if (_hostTimer is not null) _hostTimer.Tick -= HostTimerTick;
        _pinButton.Click -= PinClickedAsync;
        _codeButton.Click -= CodeClickedAsync;
        _runtimeButton.Click -= RuntimeClicked;
        _settingsButton.Click -= SettingsClickedAsync;
    }
}
