using System;
using System.Diagnostics;
using System.IO;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using ReproStudio.Shared;
using ReproStudio_Runner.Services;
using Windows.Graphics;

namespace ReproStudio_Runner;

/// <summary>
/// The preview window, built entirely in code (no XAML) so the runner carries no
/// WASDK version stamp. It reads a snippet file, renders it on the stage, and
/// watches the file so edits from the host hot-reload without a relaunch.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly string? _requestPath;
    private readonly bool _isHeadless;
    private readonly string? _screenshotPath;
    private readonly nint _hwnd;
    private readonly ScreenshotCapture? _screenshotCapture;
    private readonly RenderEngine _engine = new();
    private readonly DispatcherQueueTimer _debounceTimer;
    private readonly ContentControl _stage;
    private readonly TextBlock _logText;
    private readonly ScrollViewer _logScroller;
    private readonly InfoBar _errorBar;
    private readonly TextBlock _apiText = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private FileSystemWatcher? _watcher;
    private bool _topmost;
    private bool _closed;
    private long _renderGeneration;
    private CancellationTokenSource? _requestCancellation;
    private Task? _requestTask;

    public MainWindow(string? requestPath, RunnerBounds? bounds, bool isHeadless = false, string? screenshotPath = null)
    {
        _requestPath = requestPath;
        _isHeadless = isHeadless;
        _screenshotPath = screenshotPath;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (_isHeadless)
        {
            // Must precede even snippet Setup: it can call window.Activate itself.
            // Throw on failure so App exits without ever showing this window.
            WindowCaptureInterop.ApplyAppCloak(_hwnd);
        }

        Title = "Repro preview";

        if (bounds is RunnerBounds b)
        {
            // Place the runner where the host asked (flush to its right, same height).
            AppWindow.MoveAndResize(new RectInt32(b.X, b.Y, b.Width, b.Height));
        }

        _stage = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        AutomationProperties.SetName(_stage, "Repro preview stage");

        _logText = new TextBlock
        {
            Padding = new Thickness(8),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.Wrap,
        };
        AutomationProperties.SetName(_logText, "Repro log");

        _logScroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _logText,
        };

        _errorBar = new InfoBar
        {
            IsClosable = false,
            IsOpen = false,
            Severity = InfoBarSeverity.Error,
        };

        Content = BuildLayout();
        if (_screenshotPath is not null) _screenshotCapture = new ScreenshotCapture(_hwnd);

        _debounceTimer = DispatcherQueue.CreateTimer();
        _debounceTimer.Interval = TimeSpan.FromMilliseconds(150);
        _debounceTimer.IsRepeating = false;
        _debounceTimer.Tick += (s, e) => LoadAndRender();

        ReproApi.LogSink = AppendLog;
        Closed += (s, e) =>
        {
            _closed = true;
            CloseToolbar();
            Activated -= OnActivated;
            _requestCancellation?.Cancel();
            _debounceTimer.Stop();
            _watcher?.Dispose();
            ReproApi.LogSink = null;
            _ = CloseRequestResourcesAsync();
        };

        // Setting IsAlwaysOnTop before the window is shown doesn't stick, so re-apply
        // it whenever the window activates - this is what makes a freshly launched
        // runner honor a persisted "keep on top" choice.
        Activated += OnActivated;

        if (string.IsNullOrEmpty(_requestPath))
        {
            ShowError("startup", "No --request file was provided.");
            return;
        }

        StartWatching(_requestPath);
        // OnLaunched shows the Window after this constructor returns. Defer the
        // first request so a probe can reliably await a loaded, attached root.
        DispatcherQueue.TryEnqueue(LoadAndRender);
    }

    private Grid BuildLayout()
    {
        var logHeader = new TextBlock { Text = "Log", Margin = new Thickness(8, 4, 8, 2) };
        TrySetStyle(logHeader, "CaptionTextBlockStyle");

        var logBorder = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Background = TryGetBrush("LayerFillColorDefaultBrush"),
            BorderBrush = TryGetBrush("CardStrokeColorDefaultBrush"),
            Child = _logScroller,
        };
        Grid.SetRow(logBorder, 1);

        var logGrid = new Grid { Height = 140 };
        logGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        logGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        logGrid.Children.Add(logHeader);
        logGrid.Children.Add(logBorder);
        Grid.SetRow(logGrid, 2);

        Grid.SetRow(_errorBar, 3);

        var versionText = new TextBlock
        {
            Text = "WinUI Runtime loaded: " + GetLoadedWinUiVersion(),
            Margin = new Thickness(8, 2, 8, 4),
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        TrySetStyle(versionText, "CaptionTextBlockStyle");
        AutomationProperties.SetName(versionText, "Loaded native WinUI Runtime file version");
        AutomationProperties.SetAutomationId(versionText, "RunnerNativeVersion");
        AutomationProperties.SetAutomationId(_apiText, "RunnerApiVersion");
        AutomationProperties.SetName(_apiText, "Effective build SDK and native runtime graphs");
        TrySetStyle(_apiText, "CaptionTextBlockStyle");
        _apiText.Margin = new Thickness(8, 4, 8, 0);
        var versions = new StackPanel();
        versions.Children.Add(_apiText);
        versions.Children.Add(versionText);
        Grid.SetRow(versions, 4);

        var controls = new Grid
        {
            Background = TryGetBrush("LayerFillColorDefaultBrush"),
        };
        AutomationProperties.SetName(controls, "ReproStudio controls");
        controls.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        controls.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        controls.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        controls.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        controls.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var toolbar = BuildToolbar();
        controls.Children.Add(toolbar);
        Grid.SetRow(_toolbarErrorBar, 1);
        controls.Children.Add(_toolbarErrorBar);
        controls.Children.Add(logGrid);
        controls.Children.Add(_errorBar);
        controls.Children.Add(versions);

        var controlsBorder = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = TryGetBrush("CardStrokeColorDefaultBrush"),
            Child = controls,
        };
        AutomationProperties.SetName(controlsBorder, "Built-in ReproStudio controls");
        Grid.SetRow(controlsBorder, 1);

        var root = new Grid { Background = TryGetBrush("ApplicationPageBackgroundThemeBrush") };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(_stage);
        root.Children.Add(controlsBorder);
        return root;
    }

    /// <summary>
    /// Reads the version of the Microsoft.ui.xaml.dll actually loaded into this
    /// process. This is the whole point of the tool - it shows which WASDK/WinUI
    /// build is really running, so a wrong overlay is obvious at a glance.
    /// </summary>
    private static string GetLoadedWinUiVersion()
    {
        const string dll = "Microsoft.ui.xaml.dll";
        try
        {
            foreach (ProcessModule module in Process.GetCurrentProcess().Modules)
            {
                if (string.Equals(module.ModuleName, dll, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrEmpty(module.FileName))
                {
                    return Describe(module.FileName);
                }
            }

            string local = Path.Combine(AppContext.BaseDirectory, dll);
            if (File.Exists(local))
            {
                return Describe(local);
            }
        }
#pragma warning disable CA1031 // A diagnostic readout must never take down the runner.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            CrashLog.Log("WinUI version probe failed: " + ex);
        }

        return dll + ": not loaded";

        static string Describe(string path)
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
            return $"{dll}  {info.FileVersion}";
        }
    }

    private static Brush? TryGetBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out object value) && value is Brush brush
            ? brush
            : null;

    private static void TrySetStyle(FrameworkElement element, string key)
    {
        if (Application.Current.Resources.TryGetValue(key, out object value) && value is Style style)
        {
            element.Style = style;
        }
    }

    private void StartWatching(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        string file = Path.GetFileName(path);
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }

        _watcher = new FileSystemWatcher(dir, file)
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };
        _watcher.Changed += OnRequestFileChanged;
        _watcher.Created += OnRequestFileChanged;
        _watcher.Renamed += OnRequestFileChanged;
    }

    private void OnRequestFileChanged(object sender, FileSystemEventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            _requestCancellation?.Cancel();
            _debounceTimer.Stop();
            _debounceTimer.Start();
        });
    }

    private void LoadAndRender()
    {
        if (_closed || string.IsNullOrEmpty(_requestPath))
        {
            return;
        }

        Snippet? snippet = SnippetIo.TryRead(_requestPath);
        if (snippet is null)
        {
            // Mid-write or missing; the watcher fires again when the file is whole.
            return;
        }

        UpdateToolbar(snippet);
        _requestCancellation?.Cancel();
        long generation = ++_renderGeneration;
        if (_isHeadless && !VerifyHeadlessMode()) return;
        var cancellation = new CancellationTokenSource();
        _requestCancellation = cancellation;
        _requestTask = ExecuteRequestAsync(snippet, generation, cancellation, _requestTask);
    }

    private async Task<RunnerResult> RenderSnippetAsync(
        Snippet snippet, CancellationToken cancellationToken)
    {
        var response = new RunnerResult
        {
            RequestId = snippet.RequestId,
            ExecutionKind = "Interactive",
        };
        try
        {
            ClearLog();
            if (!LoadedSdk.Matches(snippet))
                throw new InvalidOperationException("The loaded managed projection does not match the prepared build SDK graph. Restart using the host; refusing to compile against a different SDK.");
            ApplyWindowOptions(snippet);
            RenderResult result = _engine.Render(snippet, this);
            response.ExecutionKind = result.IsProbe ? "Probe" : "Interactive";
            if (result.Success)
            {
                ApplyHostOptions(snippet, result.Root);
                _stage.Content = result.Root;
                HideError();
                response.RenderSucceeded = true;
                if (result.IsProbe)
                {
                    try
                    {
                        await WaitForProbeReadyAsync(
                            (FrameworkElement)result.Root!, cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        return FailExecution(response, "Load", ex);
                    }

                    try
                    {
                        response.ProbeSucceeded = false;
                        await _engine.RunProbeAsync(result, cancellationToken);
                        response.ProbeSucceeded = true;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        response.ProbeError = RenderEngine.DescribeException(ex);
                        return FailExecution(response, "Probe", ex);
                    }
                }

                response.ExecutionSucceeded = true;
            }
            else
            {
                CrashLog.Log(
                    $"Render failed ({result.Phase}): "
                    + (result.Diagnostic ?? result.Error ?? "Unknown error.") + "\n" + LoadedSdk.Context(snippet));
                // Do not show an old preview underneath a screenshot of a new error.
                if (_screenshotPath is not null) _stage.Content = null;
                string detail = (result.Error ?? "Unknown error.") + "\n" + LoadedSdk.Context(snippet);
                ShowError(result.Phase, detail);
                response.RenderError = $"{result.Phase}: {detail}";
                response.FailureKind = result.Phase switch
                {
                    "xaml" => "Xaml",
                    "csharp-compile" => "Compile",
                    "contract" => "Contract",
                    "setup" => "Setup",
                    _ => "Runtime",
                };
                response.ExecutionError = response.RenderError;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Last-resort guard: a reload must never crash the runner.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            CrashLog.Log("LoadAndRender failed: " + ex);
            if (_screenshotPath is not null) _stage.Content = null;
            ShowError("runtime", ex.Message + "\n" + LoadedSdk.Context(snippet));
            response.RenderError = "runtime: " + ex.Message + "\n" + LoadedSdk.Context(snippet);
            response.FailureKind = "Runtime";
            response.ExecutionError = response.RenderError;
        }

        return response;
    }

    private async Task ExecuteRequestAsync(
        Snippet snippet, long generation, CancellationTokenSource cancellation, Task? previousRequest)
    {
        Guid requestId = snippet.RequestId;
        string? temporaryPath = null;
        RunnerResult? result = null;
        bool isPublishingResult = false;
        try
        {
            // Never let two generated assemblies mutate the same Window concurrently.
            if (previousRequest is not null) await previousRequest;
            previousRequest = null;
            cancellation.Token.ThrowIfCancellationRequested();
            if (_screenshotCapture is not null)
            {
                // Keep WGC running before the repro changes the scene.
                await _screenshotCapture.PrepareForRenderAsync(
                    Content as FrameworkElement, cancellation.Token);
            }

            if (!IsCurrentRequest(requestId, generation)) return;
            if (_isHeadless && !VerifyHeadlessMode()) return;
            using (var reportSession = new ProbeReportSession(snippet, cancellation.Token))
            {
                string? runtimeReportingError = null;
                try
                {
                    // XAML is initialized and this serialized request now owns the
                    // render context. Metadata must precede any Setup/Probe records.
                    ProbeRuntimeMetadata.Record(snippet);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                    or InvalidOperationException or ArgumentException or NotSupportedException
                    or System.ComponentModel.Win32Exception)
                {
                    runtimeReportingError = "Runtime reporting failed: " + RenderEngine.DescribeException(ex);
                    CrashLog.Log(runtimeReportingError);
                }

                result = await RenderSnippetAsync(snippet, cancellation.Token);
                ApplyReportSummary(result, reportSession.Seal(), runtimeReportingError);
            }

            // The scope is sealed and restored before capture: detached snippet
            // tasks retain the old, sealed scope rather than adopting a newer one.
            cancellation.Token.ThrowIfCancellationRequested();
            if (!IsCurrentRequest(requestId, generation)) return;

            Screenshot? screenshot = null;
            if (_screenshotCapture is not null)
            {
                try
                {
                    if (_isHeadless && !VerifyHeadlessMode()) return;
                    if (Content is not FrameworkElement root)
                    {
                        throw new InvalidOperationException("Runner Window.Content is not a FrameworkElement.");
                    }

                    screenshot = await _screenshotCapture.CaptureAsync(root, cancellation.Token);
                }
                catch (Exception ex) when (CaptureFailures.IsExpected(ex))
                {
                    result.CaptureError = CaptureFailures.Describe(ex);
                    if (result.ExecutionSucceeded)
                    {
                        result.ExecutionSucceeded = false;
                        result.FailureKind = "Capture";
                        result.ExecutionError = result.CaptureError;
                    }
                }
            }

            cancellation.Token.ThrowIfCancellationRequested();
            if (!IsCurrentRequest(requestId, generation)) return;
            if (screenshot is not null)
            {
                result.CaptureWarning = screenshot.Warning;
                try
                {
                    // Write bytes asynchronously to a sibling file; only the final rename
                    // and result publication run on the UI thread, without an intervening
                    // await. A newer render can never interleave with this commit.
                    temporaryPath = _screenshotPath + ".tmp-" + Guid.NewGuid().ToString("N");
                    await File.WriteAllBytesAsync(temporaryPath, screenshot.Png, cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (!IsCurrentRequest(requestId, generation)) return;
                    if (_isHeadless && !VerifyHeadlessMode()) return;
                    File.Move(temporaryPath, _screenshotPath!, overwrite: true);
                    temporaryPath = null;
                    result.ScreenshotPath = _screenshotPath;
                    result.CaptureMethod = screenshot.Method;
                }
                catch (Exception ex) when (CaptureFailures.IsExpected(ex))
                {
                    // A bad output path is not a WGC failure. Never recapture with RTB.
                    result.CaptureError = "PNG output failed: " + CaptureFailures.Describe(ex);
                    if (result.ExecutionSucceeded)
                    {
                        result.ExecutionSucceeded = false;
                        result.FailureKind = "Capture";
                        result.ExecutionError = result.CaptureError;
                    }
                }
            }

            if (!IsCurrentRequest(requestId, generation)) return;
            isPublishingResult = true;
            if (!await PublishResultAsync(result, generation, cancellation.Token)) return;
            CrashLog.Log(result.ExecutionSucceeded
                ? $"Request {requestId}: {result.ExecutionKind} completed."
                : $"Request {requestId}: {result.FailureKind} failed: {result.ExecutionError}");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            CrashLog.Log($"Request {requestId}: superseded or Runner closed; no result published.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidOperationException or ArgumentException or NotSupportedException or FormatException
            or System.Text.Json.JsonException or System.ComponentModel.Win32Exception
            or System.Runtime.InteropServices.COMException)
        {
            if (isPublishingResult)
            {
                CrashLog.Log($"Request {requestId}: cannot publish result: {ex}");
            }
            else if (IsCurrentRequest(requestId, generation))
            {
                result ??= new RunnerResult { RequestId = requestId };
                result.ReportSummary ??= new ProbeReportSummary();
                if (result.FailureKind is null)
                {
                    FailExecution(result, "Runtime", ex);
                }
                else
                {
                    // A finalization failure must not erase an earlier repro or
                    // reporting failure, nor make an already-failed request pass.
                    result.ExecutionSucceeded = false;
                    result.ExecutionError += "\nRequest finalization failed: " + RenderEngine.DescribeException(ex);
                    CrashLog.Log($"Request {requestId}: finalization failed: {ex}");
                }

                try
                {
                    await PublishResultAsync(result, generation, cancellation.Token);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    CrashLog.Log($"Request {requestId}: superseded or Runner closed; no result published.");
                }
                catch (Exception publicationError) when (publicationError is IOException
                    or UnauthorizedAccessException or InvalidOperationException or ArgumentException
                    or NotSupportedException or System.Text.Json.JsonException)
                {
                    CrashLog.Log($"Request {requestId}: cannot publish failure result: {publicationError}");
                }
            }
        }
        finally
        {
            if (temporaryPath is not null)
            {
                try
                {
                    if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    CrashLog.Log("Cannot remove incomplete screenshot: " + ex.Message);
                }
            }

            if (ReferenceEquals(_requestCancellation, cancellation)) _requestCancellation = null;
            cancellation.Dispose();
        }
    }

    private void ApplyReportSummary(
        RunnerResult result, ProbeReportSummary summary, string? runtimeReportingError)
    {
        if (runtimeReportingError is not null)
        {
            // Preserve the session's stable sealed summary. Runtime metadata is
            // Runner-owned, so merge its failure into the IPC summary separately.
            summary = new ProbeReportSummary
            {
                CaseCount = summary.CaseCount,
                PassedCaseCount = summary.PassedCaseCount,
                FailedCaseCount = summary.FailedCaseCount,
                ObservedCaseCount = summary.ObservedCaseCount,
                CheckCount = summary.CheckCount,
                PassedCheckCount = summary.PassedCheckCount,
                FailedCheckCount = summary.FailedCheckCount,
                ObservationCount = summary.ObservationCount,
                FailureDetails = summary.FailureDetails,
                ReportingError = summary.ReportingError is null
                    ? runtimeReportingError
                    : summary.ReportingError + "\n" + runtimeReportingError,
            };
        }

        result.ReportSummary = summary;
        if (summary.ReportingError is null && summary.FailedCheckCount == 0) return;

        string error = $"Structured report failed: {summary.CaseCount} case(s), "
            + $"{summary.CheckCount} check(s) ({summary.PassedCheckCount} passed, "
            + $"{summary.FailedCheckCount} failed), {summary.ObservationCount} observation(s).";
        if (summary.FailureDetails.Length > 0)
        {
            error += "\n" + string.Join("\n", summary.FailureDetails);
        }

        if (summary.ReportingError is not null)
        {
            error += "\nReporting error: " + summary.ReportingError;
        }

        result.ExecutionSucceeded = false;
        if (result.FailureKind is null)
        {
            result.FailureKind = "Report";
            result.ExecutionError = error;
            ShowError("report", error);
        }
        else
        {
            // Keep an existing render/load/probe exception as the primary failure,
            // but retain the collected report diagnostics in the terminal result.
            result.ExecutionError += "\n" + error;
        }

        if (result.ExecutionKind == "Probe")
        {
            result.ProbeSucceeded = false;
            result.ProbeError ??= result.ExecutionError;
        }

        CrashLog.Log($"Request {result.RequestId}: {error}");
    }

    private async Task<bool> PublishResultAsync(RunnerResult result, long generation, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsCurrentRequest(result.RequestId, generation)) return false;
            try
            {
                RunnerResultIo.WriteAtomic(RunnerResultIo.GetPath(_requestPath!), result);
                return true;
            }
            catch (Exception ex) when (attempt < 10 && (ex is IOException or UnauthorizedAccessException))
            {
                // A polling reader without FILE_SHARE_DELETE can briefly prevent
                // atomic replacement. Retry publication only, never render/recapture.
                await Task.Delay(50, cancellationToken);
            }
        }
    }

    private async Task CloseRequestResourcesAsync()
    {
        try
        {
            try
            {
                if (_requestTask is not null) await _requestTask;
            }
            finally
            {
                if (_screenshotCapture is not null)
                {
                    await _screenshotCapture.CloseAsync();
                }
            }
        }
        catch (Exception ex) when (CaptureFailures.IsExpected(ex))
        {
            CrashLog.Log("Capture resource cleanup: " + ex.Message);
        }
    }

    private bool IsCurrentRequest(Guid requestId, long generation) =>
        !_closed && generation == _renderGeneration && SnippetIo.TryRead(_requestPath!)?.RequestId == requestId;

    private static async Task WaitForProbeReadyAsync(
        FrameworkElement root, CancellationToken cancellationToken)
    {
        await Task.Yield();
        var elapsed = Stopwatch.StartNew();
        while (!root.IsLoaded || root.XamlRoot is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (elapsed.Elapsed > TimeSpan.FromSeconds(10))
            {
                throw new TimeoutException(
                    "The repro root did not become loaded with a XamlRoot within 10 seconds.");
            }

            await Task.Delay(30, cancellationToken);
        }

        root.UpdateLayout();
    }

    private RunnerResult FailExecution(
        RunnerResult result, string failureKind, Exception exception)
    {
        string error = RenderEngine.DescribeException(exception);
        result.ExecutionSucceeded = false;
        result.FailureKind = failureKind;
        result.ExecutionError = error;
        CrashLog.Log($"{failureKind} failed: {exception}");
        ShowError(failureKind.ToLowerInvariant(), error);
        return result;
    }

    private bool VerifyHeadlessMode()
    {
        try
        {
            WindowCaptureInterop.VerifyAppCloak(_hwnd);
            return true;
        }
        catch (Exception ex) when (CaptureFailures.IsExpected(ex))
        {
            CrashLog.Log("Headless cloak was lost; closing Runner rather than continuing visibly: " + ex.Message);
            Environment.ExitCode = 1;
            Close();
            return false;
        }
    }

    private static void ApplyHostOptions(Snippet snippet, object? root)
    {
        if (root is not FrameworkElement fe)
        {
            return;
        }

        fe.RequestedTheme = snippet.Theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        fe.FlowDirection = string.Equals(snippet.FlowDirection, "RightToLeft", StringComparison.OrdinalIgnoreCase)
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
    }

    /// <summary>
    /// Applies window-level options that don't depend on the rendered tree, so they
    /// still take effect when the XAML fails to parse. Currently just keep-on-top.
    /// </summary>
    private void ApplyWindowOptions(Snippet snippet)
    {
        ApplyTopmost();
    }

    private void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        // Activated also fires when the window *de*activates, including the deactivation
        // that happens while it is being torn down. Only re-apply on the way in.
        if (e.WindowActivationState != WindowActivationState.Deactivated)
        {
            ApplyTopmost();
        }
    }

    private void ApplyTopmost()
    {
        if (_closed)
        {
            return;
        }

        try { SetTopmost(_topmost); }
        catch (Exception ex) when (IsToolbarFailure(ex))
        {
            _pinButton.IsChecked = ReadTopmost();
            ShowToolbarError("Pin", ex.Message);
        }
    }

    private void ShowError(string phase, string? message)
    {
        _errorBar.Title = phase + " error";
        _errorBar.Message = message ?? "Unknown error.";
        _errorBar.IsOpen = true;
    }

    private void HideError()
    {
        _errorBar.IsOpen = false;
    }

    private void AppendLog(string message)
    {
        // Mirror to the log file as well as the in-window panel. A repro's Log()
        // output is often the measurement itself, and a number you can only read
        // by looking at a window is one you can't script, capture, or paste into
        // a bug. Probes in particular are usually run on some other machine.
        CrashLog.Log(message);

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            _logText.Text = _logText.Text.Length == 0 ? message : _logText.Text + "\n" + message;
            _logScroller.UpdateLayout();
            _logScroller.ChangeView(null, _logScroller.ScrollableHeight, null, true);
        });
    }

    private void ClearLog() => _logText.Text = string.Empty;
}
