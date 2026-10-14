using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using ReproStudio.Shared;
using ReproStudio_Runner.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.UI.ViewManagement;
using static ReproStudio_Runner.VersionStrings;

namespace ReproStudio_Runner;

/// <summary>A flat package/version form. The host owns source validation and preparation.</summary>
internal sealed class RuntimeWindow : Window, IDisposable
{
    private sealed record PendingChange(SdkRuntimeSelection Selection, Control ReturnFocus);
    private enum DiscardAction { None, Close, Reload }

    private Snippet _snippet;
    private Snippet _latestSnippet;
    private readonly RunnerControlClient _client;
    private readonly RuntimePickerState _state;
    private readonly Window _owner;
    private readonly bool _isHeadless;
    private readonly AccessibilitySettings _accessibilitySettings = new();
    private readonly UISettings _uiSettings = new();
    private readonly nint _hwnd;
    private readonly Action<string> _reportError;
    private readonly CancellationTokenSource _lifetime;
    private readonly CancellationToken _lifetimeToken;
    private readonly RuntimeVersionChoice _winAppSdk;
    private readonly RuntimeVersionChoice _winUiSdk;
    private readonly RuntimeVersionChoice _winAppRuntime;
    private readonly RuntimeVersionChoice _winUiRuntime;
    private readonly RuntimeVersionChoice[] _choices;
    private readonly ComboBox _buildPackage = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _runPackage = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CheckBox _differentRuntime = new();
    private readonly Expander _details;
    private readonly CheckBox _prerelease = new();
    private readonly ContentControl _buildEditor = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ContentControl _runtimeEditor = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _buildCustom = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly TextBlock _runtimeCustom = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly StackPanel _buildSection = new() { Spacing = 12 };
    private readonly StackPanel _runSection = new() { Spacing = 12 };
    private readonly TextBlock _buildHint = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly TextBlock _runHint = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly TextBlock _selectionContext = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 12 };
    private readonly TextBlock _validation = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly TextBlock _feedStatus = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Visibility = Visibility.Collapsed };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Visibility = Visibility.Collapsed };
    private readonly InfoBar _resetNotice = new() { Severity = InfoBarSeverity.Warning, IsClosable = false };
    private readonly Button _confirmReset;
    private readonly Button _keepChoices;
    private readonly Grid _root = new();
    private readonly Border _footer = new() { Padding = new Thickness(32, 20, 32, 20), BorderThickness = new Thickness(0, 1, 0, 0) };
    private readonly InfoBar _staleNotice = new() { Severity = InfoBarSeverity.Warning, IsClosable = false };
    private readonly TextBlock _hostStatus = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly InfoBar _discardNotice = new() { Severity = InfoBarSeverity.Warning, IsClosable = false };
    private readonly Button _reload;
    private readonly Button _confirmDiscard;
    private readonly Button _keepDraft;
    private readonly Button _save;
    private readonly Button _close;
    private readonly TextBox _arguments = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = new FontFamily("Consolas"),
    };
    private readonly Button _copy;
    private readonly TextBlock _copyStatus = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Visibility = Visibility.Collapsed };
    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Dictionary<string, string> _feedMessages = [];
    private int _preferredHeight;
    private CancellationTokenSource? _wasdkLookup;
    private CancellationTokenSource? _winuiLookup;
    private CancellationTokenSource? _applyCancellation;
    private FrameworkElement? _themeRoot;
    private PendingChange? _pendingChange;
    private DiscardAction _pendingDiscard;
    private bool _isHostAvailable;
    private bool _hasLoaded;
    private bool _canClose;
    private bool _isUpdating;
    private bool _isApplying;
    private bool _isBrowsing;
    private bool _isRestarting;
    private bool _isClosed;

    public RuntimeWindow(Snippet snippet, RunnerControlClient client, Window owner, CancellationToken ct,
        Action<string> reportError, bool isHeadless = false)
    {
        _snippet = _latestSnippet = snippet;
        _client = client;
        _owner = owner;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        nint ownerHwnd = WinRT.Interop.WindowNative.GetWindowHandle(owner);
        // No show/activation precedes this, even when created directly by a headless probe.
        try
        {
            _isHeadless = isHeadless || WindowCaptureInterop.IsAppCloaked(ownerHwnd);
            if (_isHeadless) WindowCaptureInterop.ApplyAppCloak(_hwnd);
            WindowCaptureInterop.SetOwner(_hwnd, ownerHwnd);
            if (AppWindow.Presenter is not OverlappedPresenter presenter)
                throw new InvalidOperationException(GetString("VersionsOverlappedRequired"));
            presenter.IsModal = false;
            presenter.IsAlwaysOnTop = false;
            presenter.IsResizable = true;
            _state = new RuntimePickerState(GetRequestedSelection(snippet), RuntimePickerSnapshot.Capture(snippet));
            SetInitialBounds(ownerHwnd);
        }
        catch (Exception ex) when (MainWindow.IsToolbarFailure(ex))
        {
            // Leave no orphan HWND if ownership/cloaking fails; never show a fallback.
            Close();
            throw;
        }
        _reportError = reportError;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _lifetimeToken = _lifetime.Token;
        _isHostAvailable = snippet.ControlHost?.IsAlive() == true;
        Title = GetString("VersionsTitle");
        MainWindow.SetControlIdentity(_root, "VersionsWindow", GetString("VersionsDialogName"));
        _save = CreateButton("VersionsSave", "VersionsSave");
        _close = CreateButton("VersionsClose", "VersionsClose");
        _reload = CreateButton("VersionsReload", "VersionsReload");
        _confirmDiscard = CreateButton("VersionsDiscard", "VersionsConfirmDiscard");
        _keepDraft = CreateButton("VersionsKeepDraft", "VersionsKeepDraft");
        _save.IsEnabled = false;
        // No default button or Enter accelerator: editable ComboBox Enter only commits text.
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out object accent) && accent is Style style)
            _save.Style = style;
        _staleNotice.Title = GetString("VersionsStaleTitle");
        _staleNotice.Message = GetString("VersionsStaleDescription");
        MainWindow.SetControlIdentity(_staleNotice, "VersionsStaleSnapshot", GetString("VersionsStaleTitle"));
        AutomationProperties.SetLiveSetting(_staleNotice, AutomationLiveSetting.Polite);
        MainWindow.SetControlIdentity(_discardNotice, "VersionsDiscardConfirmation", GetString("VersionsDiscardTitle"));
        AutomationProperties.SetLiveSetting(_discardNotice, AutomationLiveSetting.Polite);
        SetLiveIdentity(_hostStatus, "VersionsHostStatus", "VersionsHostStatusName");

        _winAppSdk = CreateChoice(RuntimeVersionField.WinAppSdk, "VersionsWinAppSdk");
        _winUiSdk = CreateChoice(RuntimeVersionField.WinUiSdk, "VersionsWinUiSdk");
        _winAppRuntime = CreateChoice(RuntimeVersionField.WinAppRuntime, "VersionsWinAppRuntime");
        _winUiRuntime = CreateChoice(RuntimeVersionField.WinUiRuntime, "VersionsWinUiRuntime");
        _choices = [_winAppSdk, _winUiSdk, _winAppRuntime, _winUiRuntime];

        _buildPackage.Header = _runPackage.Header = GetString("VersionsPackage");
        MainWindow.SetControlIdentity(_buildPackage, "VersionsBuildPackage", GetString("VersionsBuildPackageName"));
        MainWindow.SetControlIdentity(_runPackage, "VersionsRunPackage", GetString("VersionsRunPackageName"));
        _differentRuntime.Content = WrappedText("VersionsDifferentRuntime");
        MainWindow.SetControlIdentity(_differentRuntime, "VersionsDifferentRuntime", GetString("VersionsDifferentRuntime"));
        MainWindow.SetControlIdentity(_buildCustom, "VersionsImportedBuild", GetString("VersionsImportedBuildName"));
        MainWindow.SetControlIdentity(_runtimeCustom, "VersionsImportedRuntime", GetString("VersionsImportedRuntimeName"));
        MainWindow.SetControlIdentity(_buildHint, "VersionsBuildHint", GetString("VersionsDependencyHintName"));
        MainWindow.SetControlIdentity(_runHint, "VersionsRunHint", GetString("VersionsDependencyHintName"));
        _details = CreateExpander("VersionsDetails", "VersionsDetails");
        _prerelease.Content = WrappedText("VersionsSuggestionsPrerelease");
        _prerelease.IsChecked = IsPrereleaseResolutionEnabled || _choices.Any(choice =>
            choice.Value is { Length: > 0 } value && char.IsAsciiDigit(value[0]) && value.Contains('-'));
        MainWindow.SetControlIdentity(_prerelease, "VersionsPrerelease", GetString("VersionsSuggestionsPrerelease"));
        ToolTipService.SetToolTip(_prerelease, GetString("VersionsSuggestionsHelp"));
        AutomationProperties.SetHelpText(_prerelease, GetString("VersionsSuggestionsHelp"));
        SetLiveIdentity(_status, "RuntimeStatus", "VersionsStatusName");
        SetLiveIdentity(_validation, "VersionsValidation", "VersionsValidationStatusName");
        SetLiveIdentity(_feedStatus, "VersionsFeedStatus", "VersionsFeedStatusName");
        MainWindow.SetControlIdentity(_selectionContext, "VersionsSelectionContext", GetString("VersionsLoaded"));
        UpdateSelectionContext();

        _resetNotice.Title = GetString("VersionsResetTitle");
        MainWindow.SetControlIdentity(_resetNotice, "VersionsResetConfirmation", GetString("VersionsResetTitle"));
        AutomationProperties.SetLiveSetting(_resetNotice, AutomationLiveSetting.Polite);
        _confirmReset = CreateButton("VersionsConfirmReset", "VersionsConfirmReset");
        _keepChoices = CreateButton("VersionsKeepChoices", "VersionsKeepChoices");
        _copy = CreateButton("VersionsCopy", "VersionsCopyArguments");
        MainWindow.SetControlIdentity(_copy, "VersionsCopyArguments", GetString("VersionsCopyName"));
        MainWindow.SetControlIdentity(_arguments, "VersionsCommandLine", GetString("VersionsArgumentsName"));
        _arguments.PlaceholderText = GetString("VersionsArgumentsIncomplete");
        ScrollViewer.SetHorizontalScrollBarVisibility(_arguments, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_arguments, ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollMode(_arguments, ScrollMode.Disabled);
        ScrollViewer.SetVerticalScrollMode(_arguments, ScrollMode.Disabled);
        SetLiveIdentity(_copyStatus, "VersionsCopyStatus", "VersionsCopyStatusName");
        CreateContent();

        foreach (RuntimeVersionChoice choice in _choices)
        {
            choice.Changed += ChoiceChanged;
            choice.BrowseRequested += BrowseClickedAsync;
        }
        _buildPackage.SelectionChanged += BuildPackageChanged;
        _runPackage.SelectionChanged += RunPackageChanged;
        _differentRuntime.Click += DifferentRuntimeClicked;
        _confirmReset.Click += ConfirmResetClicked;
        _keepChoices.Click += KeepChoicesClicked;
        _copy.Click += CopyClicked;
        _prerelease.Click += PrereleaseChanged;
        _save.Click += RestartClickedAsync;
        _close.Click += CloseClicked;
        _reload.Click += ReloadClicked;
        _confirmDiscard.Click += ConfirmDiscardClicked;
        _keepDraft.Click += KeepDraftClicked;
        _root.Loaded += ContentLoaded;
        _root.ActualThemeChanged += WindowThemeChanged;
        // AccessibilitySettings.HighContrastChanged requires a UWP view.
        _uiSettings.ColorValuesChanged += SystemColorsChanged;
        AppWindow.Closing += WindowClosing;
        Closed += WindowClosed;
        _owner.Closed += OwnerClosed;
        _themeRoot = _owner.Content as FrameworkElement;
        if (_themeRoot is not null)
        {
            _root.RequestedTheme = _themeRoot.ActualTheme;
            _themeRoot.ActualThemeChanged += RootThemeChanged;
        }
        try
        {
            UpdateThemeBrushes();
        }
        catch (Exception ex) when (MainWindow.IsToolbarFailure(ex))
        {
            Dispose();
            throw;
        }
        UpdateHostAvailability(_isHostAvailable);
        UpdateEditorLayout();
        UpdatePrimary();
    }

    private bool IsBusy => _isApplying || _isBrowsing || _isRestarting;
    private bool IsPrereleaseResolutionEnabled => _state.LoadedSnapshot!.IncludePrerelease;

    private RuntimeVersionChoice CreateChoice(RuntimeVersionField field, string id) =>
        new(FieldLabel(field), id, field, RuntimePickerState.GetValue(_state.Selection, field), IsPrereleaseResolutionEnabled);

    private void CreateContent()
    {
        _buildSection.Children.Add(WrappedText("VersionsBuildWith", 20));
        _buildSection.Children.Add(_buildPackage);
        _buildSection.Children.Add(_buildEditor);
        _buildSection.Children.Add(_buildHint);
        _runSection.Children.Add(WrappedText("VersionsRunWith", 20));
        _runSection.Children.Add(_runPackage);
        _runSection.Children.Add(_runtimeEditor);
        _runSection.Children.Add(_runHint);

        var resetActions = new StackPanel { Spacing = 8 };
        resetActions.Children.Add(_confirmReset);
        resetActions.Children.Add(_keepChoices);
        _resetNotice.Content = resetActions;
        var detailsContent = new StackPanel { Spacing = 12 };
        detailsContent.Children.Add(WrappedText("VersionsLoaded", 16));
        detailsContent.Children.Add(_selectionContext);
        detailsContent.Children.Add(WrappedText("VersionsArguments", 16));
        detailsContent.Children.Add(_arguments);
        detailsContent.Children.Add(_copy);
        detailsContent.Children.Add(_copyStatus);
        detailsContent.Children.Add(WrappedText("VersionsSaveExplanation", 12));
        _details.Content = detailsContent;
        var panel = new StackPanel { Spacing = 24 };
        panel.Children.Add(_buildSection);
        panel.Children.Add(_differentRuntime);
        panel.Children.Add(_runSection);
        panel.Children.Add(_prerelease);
        panel.Children.Add(_resetNotice);
        panel.Children.Add(_validation);
        panel.Children.Add(_status);
        panel.Children.Add(_feedStatus);
        panel.Children.Add(_details);
        _body.Content = panel;
        var scroll = new ScrollViewer
        {
            Content = _body,
            Padding = new Thickness(32),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
        };
        MainWindow.SetControlIdentity(scroll, "VersionsScrollContent", GetString("VersionsDialogName"));
        _staleNotice.ActionButton = _reload;
        var heading = new StackPanel { Spacing = 12, Margin = new Thickness(32, 16, 32, 0) };
        heading.Children.Add(_staleNotice);
        heading.Children.Add(_hostStatus);
        var discardActions = new StackPanel { Spacing = 8 };
        discardActions.Children.Add(_confirmDiscard);
        discardActions.Children.Add(_keepDraft);
        _discardNotice.Content = discardActions;
        var footerContent = new StackPanel { Spacing = 16 };
        footerContent.Children.Add(_discardNotice);
        var actions = new Grid { ColumnSpacing = 16 };
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _save.HorizontalAlignment = _close.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(_close, 1);
        actions.Children.Add(_save);
        actions.Children.Add(_close);
        footerContent.Children.Add(actions);
        _footer.Child = footerContent;
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(scroll, 1);
        Grid.SetRow(_footer, 2);
        _root.Children.Add(heading);
        _root.Children.Add(scroll);
        _root.Children.Add(_footer);
        Content = _root;
    }

    private static TextBlock WrappedText(string key, double fontSize = 14) =>
        new() { Text = GetString(key), TextWrapping = TextWrapping.Wrap, FontSize = fontSize };

    private static Button CreateButton(string key, string id)
    {
        var control = new Button { Content = WrappedText(key), HorizontalAlignment = HorizontalAlignment.Left };
        MainWindow.SetControlIdentity(control, id, GetString(key));
        return control;
    }

    private static Expander CreateExpander(string key, string id)
    {
        var control = new Expander
        {
            Header = WrappedText(key),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        MainWindow.SetControlIdentity(control, id, GetString(key));
        return control;
    }

    internal static SdkRuntimeSelection GetRequestedSelection(Snippet snippet) => RuntimePickerState.GetRequestedSelection(snippet);

    internal static string DescribeBuildSelection(Snippet snippet, bool compact = false) =>
        DescribeBuildSelection(GetRequestedSelection(snippet), snippet.IncludePrerelease, compact);

    internal static string DescribeSelection(Snippet snippet, bool compact = false) =>
        DescribeRuntimeSelection(GetRequestedSelection(snippet), snippet.IncludePrerelease, compact);

    private static string DescribeBuildSelection(SdkRuntimeSelection selection, bool includePrerelease, bool compact = false) =>
        Format("VersionsBuildSelection",
            DescribeField(selection, RuntimeVersionField.WinAppSdk, includePrerelease, compact),
            DescribeField(selection, RuntimeVersionField.WinUiSdk, includePrerelease, compact));

    private static string DescribeRuntimeSelection(SdkRuntimeSelection selection, bool includePrerelease, bool compact = false) =>
        Format("VersionsRuntimeSelection",
            DescribeField(selection, RuntimeVersionField.WinAppRuntime, includePrerelease, compact),
            DescribeField(selection, RuntimeVersionField.WinUiRuntime, includePrerelease, compact));

    private static string DescribeField(SdkRuntimeSelection selection, RuntimeVersionField field, bool includePrerelease, bool compact = false)
    {
        string? token = RuntimePickerState.NormalizeValue(field, RuntimePickerState.GetValue(selection, field));
        if (token == string.Empty) return GetString("VersionsNotSelected");
        string? key = (field, token) switch
        {
            (RuntimeVersionField.WinAppSdk or RuntimeVersionField.WinAppRuntime, "latest") =>
                includePrerelease ? "VersionsLatestPrerelease" : "VersionsLatestStable",
            (RuntimeVersionField.WinAppSdk or RuntimeVersionField.WinAppRuntime, "from-winui") => "VersionsFromWinUi",
            (RuntimeVersionField.WinAppSdk, "match") => "VersionsFollowRuntimes",
            (RuntimeVersionField.WinAppSdk, "base") => "VersionsBase",
            (RuntimeVersionField.WinUiSdk, null) => selection.WinAppSdk.Equals("base", StringComparison.OrdinalIgnoreCase)
                ? "VersionsBundledWinUi" : "VersionsIncludedSdk",
            (RuntimeVersionField.WinAppRuntime, "match") => "VersionsMatchWinAppSdk",
            (RuntimeVersionField.WinUiRuntime, "match") => "VersionsMatchWinUiSdk",
            (RuntimeVersionField.WinUiRuntime, "runtime") => "VersionsIncludedRuntime",
            _ => null,
        };
        return key is not null ? GetString(key)
            : compact && token?.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) == true ? GetString("VersionsLocalPackage")
            : token ?? GetString("VersionsNotSelected");
    }

    private static string FieldLabel(RuntimeVersionField field) => GetString(field switch
    {
        RuntimeVersionField.WinAppSdk => "VersionsWinAppSdk",
        RuntimeVersionField.WinUiSdk => "VersionsWinUiSdk",
        RuntimeVersionField.WinAppRuntime => "VersionsWinAppRuntime",
        RuntimeVersionField.WinUiRuntime => "VersionsWinUiRuntime",
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    });

    public void Show()
    {
        if (_isClosed) return;
        if (_isHeadless)
        {
            // Reassert and verify both cloak and WS_EX_NOACTIVATE after presenter/
            // bounds changes and before every show. No visible fallback is allowed.
            WindowCaptureInterop.ApplyAppCloak(_hwnd);
            AppWindow.Show(false);
            WindowCaptureInterop.VerifyAppCloak(_hwnd);
        }
        else
        {
            if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
                presenter.Restore();
            Activate();
        }
    }

    public void BringForward() => Show();

    private void ContentLoaded(object sender, RoutedEventArgs args)
    {
        if (_isClosed || _hasLoaded) return;
        _hasLoaded = true;
        UpdateThemeBrushes();
        _ = LoadVersionsAsync("wasdk");
        _ = LoadVersionsAsync("winui");
    }

    private void RootThemeChanged(FrameworkElement sender, object args) => _root.RequestedTheme = sender.ActualTheme;

    private void WindowThemeChanged(FrameworkElement sender, object args) => UpdateThemeBrushes();

    private void SystemColorsChanged(UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isClosed) UpdateThemeBrushes();
        });

    private void UpdateThemeBrushes()
    {
        if (_accessibilitySettings.HighContrast)
        {
            _root.Background = new SolidColorBrush(_uiSettings.GetColorValue(UIColorType.Background));
            _footer.Background = new SolidColorBrush(_uiSettings.GetColorValue(UIColorType.Background));
            _footer.BorderBrush = new SolidColorBrush(_uiSettings.GetColorValue(UIColorType.Foreground));
            return;
        }
        _root.Background = GetThemeBrush("SolidBackgroundFillColorBase");
        _footer.Background = GetThemeBrush("LayerFillColorDefault");
        _footer.BorderBrush = GetThemeBrush("CardStrokeColorDefault");
    }

    private SolidColorBrush GetThemeBrush(string key)
    {
        string theme = _root.ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        Windows.UI.Color color = FindThemeColor(Application.Current.Resources, key, theme)
            ?? throw new InvalidOperationException(Format("VersionsThemeResourceError", key));
        return new SolidColorBrush(color);
    }

    private static Windows.UI.Color? FindThemeColor(ResourceDictionary resources, string key, string theme)
    {
        // Shared framework brushes can retain the application's Light color even
        // in the Dark dictionary. Read theme-local scalar colors instead.
        bool hasTheme = resources.ThemeDictionaries.TryGetValue(theme, out object? themed);
        // Framework dictionaries historically name the Dark set "Default".
        if (!hasTheme && theme == "Dark")
            hasTheme = resources.ThemeDictionaries.TryGetValue("Default", out themed);
        if (hasTheme && themed is ResourceDictionary dictionary
            && dictionary.TryGetValue(key, out object themedValue) && themedValue is Windows.UI.Color themedColor)
            return themedColor;
        for (int i = resources.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            Windows.UI.Color? color = FindThemeColor(resources.MergedDictionaries[i], key, theme);
            if (color is not null) return color;
        }
        return resources.TryGetValue(key, out object value) && value is Windows.UI.Color direct ? direct : null;
    }

    private void SetInitialBounds(nint ownerHwnd)
    {
        nint monitor = MonitorFromWindow(ownerHwnd, 2); // MONITOR_DEFAULTTONEAREST
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(monitor, ref info))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), GetString("VersionsWorkAreaError"));
        if (!GetWindowRect(ownerHwnd, out NativeRect ownerBounds))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), GetString("VersionsOwnerBoundsError"));
        uint dpi = GetDpiForWindow(ownerHwnd);
        if (dpi == 0) throw new InvalidOperationException(GetString("VersionsDpiError"));
        double scale = dpi / 96.0;
        NativeRect work = info.Work;
        // Width: a dated version plus selector/browse affordances and 64 DIP padding.
        // Height: build fields, the optional-runtime toggle, filter, Details,
        // vertical spacing and the fixed footer. Run fields add about 200 DIPs.
        int width = Math.Min((int)Math.Round(640 * scale), work.Right - work.Left);
        int height = Math.Min((int)Math.Round((_state.RuntimesMatch ? 640 : 840) * scale), work.Bottom - work.Top);
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException(GetString("VersionsWorkAreaError"));
        int x = Math.Clamp(ownerBounds.Left + (ownerBounds.Right - ownerBounds.Left - width) / 2, work.Left, work.Right - width);
        int y = Math.Clamp(ownerBounds.Top + (ownerBounds.Bottom - ownerBounds.Top - height) / 2, work.Top, work.Bottom - height);
        // Outer bounds, in physical pixels; never set a fixed size on the XAML root.
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        _preferredHeight = height;
    }

    private void AdjustHeightForRuntime()
    {
        // Grow/shrink only an automatically sized window, not a height the user
        // chose. Keep their width and location; a smaller work area simply scrolls.
        if (AppWindow.Size.Height != _preferredHeight) return;
        try
        {
            uint dpi = GetDpiForWindow(_hwnd);
            if (dpi == 0) throw new InvalidOperationException(GetString("VersionsDpiError"));
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(MonitorFromWindow(_hwnd, 2), ref info))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), GetString("VersionsWorkAreaError"));
            int height = Math.Min((int)Math.Round((_state.RuntimesMatch ? 640 : 840) * dpi / 96.0),
                info.Work.Bottom - info.Work.Top);
            if (height <= 0) throw new InvalidOperationException(GetString("VersionsWorkAreaError"));
            int y = Math.Clamp(AppWindow.Position.Y, info.Work.Top, info.Work.Bottom - height);
            AppWindow.MoveAndResize(new RectInt32(AppWindow.Position.X, y, AppWindow.Size.Width, height));
            _preferredHeight = height;
        }
        catch (Exception ex) when (MainWindow.IsToolbarFailure(ex))
        {
            ReportError(ex.Message);
        }
    }

    public void UpdateSnapshot(Snippet snippet)
    {
        if (_isClosed) return;
        _latestSnippet = snippet;
        _state.Observe(RuntimePickerSnapshot.Capture(snippet));
        if (_state.IsStale)
        {
            _wasdkLookup?.Cancel();
            _winuiLookup?.Cancel();
            _applyCancellation?.Cancel();
        }
        bool wasStale = _staleNotice.IsOpen;
        _staleNotice.IsOpen = _state.IsStale;
        UpdateSelectionContext();
        UpdateHostAvailability(snippet.ControlHost?.IsAlive() == true);
        if (_state.IsStale && !wasStale) RaiseLiveEvent(_staleNotice);
    }

    public void UpdateHostAvailability(bool isAvailable)
    {
        if (_isClosed) return;
        _isHostAvailable = isAvailable;
        if (!isAvailable)
        {
            _wasdkLookup?.Cancel();
            _winuiLookup?.Cancel();
            _applyCancellation?.Cancel();
        }
        SetLiveText(_hostStatus, isAvailable ? "" : GetString("VersionsHostUnavailable"));
        UpdatePrimary();
    }

    private void UpdateSelectionContext()
    {
        // Live loaded metadata comes from the newest render, not the draft baseline.
        string loaded = _latestSnippet.Pair is null ? GetString("VersionsLoadedUnavailable")
            : Format("VersionsLoadedDetails", LoadedSdk.Describe(_latestSnippet), LoadedSdk.DescribeRuntime(_latestSnippet));
        RuntimePickerSnapshot baseline = _state.LoadedSnapshot!;
        RuntimePickerSnapshot current = _state.LatestSnapshot!;
        _selectionContext.Text = loaded + "\n\n" + Format("VersionsSnapshotDetails",
            baseline.RequestId, baseline.SourceHash, baseline.SourcePath ?? GetString("VersionsSourceUnavailable"),
            current.RequestId, current.SourceHash,
            current.SourcePath ?? GetString("VersionsSourceUnavailable"));
        AutomationProperties.SetName(_selectionContext, _selectionContext.Text);
    }

    private void CloseClicked(object sender, RoutedEventArgs args)
    {
        if (_isClosed || IsBusy) return;
        RequestDiscard(DiscardAction.Close);
    }

    private void ReloadClicked(object sender, RoutedEventArgs args)
    {
        if (_isClosed || IsBusy || !_state.IsStale || !_isHostAvailable) return;
        RequestDiscard(DiscardAction.Reload);
    }

    private void RequestDiscard(DiscardAction action)
    {
        if (!_state.HasChanges)
        {
            CompleteDiscard(action);
            return;
        }
        _pendingDiscard = action;
        _discardNotice.Title = GetString("VersionsDiscardTitle");
        _discardNotice.Message = GetString(action == DiscardAction.Close ? "VersionsDiscardClose" : "VersionsDiscardReload");
        _confirmDiscard.Content = WrappedText(action == DiscardAction.Close ? "VersionsDiscardAndClose" : "VersionsDiscardAndReload");
        AutomationProperties.SetName(_confirmDiscard, GetString(action == DiscardAction.Close ? "VersionsDiscardAndClose" : "VersionsDiscardAndReload"));
        AutomationProperties.SetName(_discardNotice, Format("VersionsHelpWithEntry", _discardNotice.Title, _discardNotice.Message));
        _discardNotice.IsOpen = true;
        UpdatePrimary();
        _keepDraft.Focus(FocusState.Programmatic);
        RaiseLiveEvent(_discardNotice);
    }

    private void ConfirmDiscardClicked(object sender, RoutedEventArgs args)
    {
        if (_isClosed || IsBusy || _pendingDiscard == DiscardAction.None) return;
        if (_pendingDiscard == DiscardAction.Reload && !_isHostAvailable) return;
        CompleteDiscard(_pendingDiscard);
    }

    private void KeepDraftClicked(object sender, RoutedEventArgs args)
    {
        if (_isClosed || IsBusy) return;
        DiscardAction previous = _pendingDiscard;
        _pendingDiscard = DiscardAction.None;
        _discardNotice.IsOpen = false;
        UpdatePrimary();
        (previous == DiscardAction.Reload ? _reload : _close).Focus(FocusState.Programmatic);
    }

    private void CompleteDiscard(DiscardAction action)
    {
        if (action == DiscardAction.Close)
        {
            _canClose = true;
            Close();
            return;
        }
        _wasdkLookup?.Cancel();
        _winuiLookup?.Cancel();
        _pendingDiscard = DiscardAction.None;
        _discardNotice.IsOpen = false;
        _pendingChange = null;
        _resetNotice.IsOpen = false;
        // Use the newest snapshot at confirmation time, not the one that opened the prompt.
        bool didRuntimeMatch = _state.RuntimesMatch;
        _snippet = _latestSnippet;
        _state.Reload(GetRequestedSelection(_snippet), RuntimePickerSnapshot.Capture(_snippet));
        _isUpdating = true;
        try
        {
            foreach (RuntimeVersionChoice choice in _choices)
            {
                choice.SetResolutionPolicy(IsPrereleaseResolutionEnabled);
                choice.SetValue(RuntimePickerState.GetValue(_state.Selection, choice.Role));
                choice.SetVersions([]);
            }
            _details.IsExpanded = false;
            _prerelease.IsChecked = IsPrereleaseResolutionEnabled || _choices.Any(choice =>
                choice.Value is { Length: > 0 } value && char.IsAsciiDigit(value[0]) && value.Contains('-'));
        }
        finally { _isUpdating = false; }
        _feedMessages.Clear();
        UpdateFeedStatus();
        _staleNotice.IsOpen = false;
        SetStatus("");
        UpdateSelectionContext();
        UpdateEditorLayout();
        UpdatePrimary();
        if (didRuntimeMatch != _state.RuntimesMatch) AdjustHeightForRuntime();
        FocusBuildEditor();
        _ = LoadVersionsAsync("wasdk");
        _ = LoadVersionsAsync("winui");
    }

    private void UpdateEditorLayout()
    {
        _isUpdating = true;
        try
        {
            UpdatePackageChoices(_buildPackage, "VersionsWinAppSdk", _state.HasCustomBuildChoice, _state.BuildFamily);
            UpdatePackageChoices(_runPackage, "VersionsWinAppRuntime", _state.HasCustomRuntimeChoice, _state.RuntimeFamily);
            _differentRuntime.IsChecked = !_state.RuntimesMatch;
            _buildCustom.Text = Format("VersionsImportedBuild", DescribeBuildSelection(_state.Selection, IsPrereleaseResolutionEnabled));
            _runtimeCustom.Text = Format("VersionsImportedRuntime", DescribeRuntimeSelection(_state.Selection, IsPrereleaseResolutionEnabled));
            AutomationProperties.SetName(_buildCustom, _buildCustom.Text);
            AutomationProperties.SetName(_runtimeCustom, _runtimeCustom.Text);
            object buildContent = GetBuildChoice()?.Content ?? (object)_buildCustom;
            object runtimeContent = GetRuntimeChoice()?.Content ?? (object)_runtimeCustom;
            // Typing must not detach its own focused editor or move the caret.
            if (!ReferenceEquals(_buildEditor.Content, buildContent)) _buildEditor.Content = buildContent;
            if (!ReferenceEquals(_runtimeEditor.Content, runtimeContent)) _runtimeEditor.Content = runtimeContent;
            _runSection.Visibility = _state.RuntimesMatch ? Visibility.Collapsed : Visibility.Visible;
            _buildHint.Text = GetString(_state.BuildFamily == RuntimePickerFamily.WinUi ? "VersionsBuildWinUiHint" : "VersionsBuildWinAppHint");
            _runHint.Text = GetString(_state.RuntimeFamily == RuntimePickerFamily.WinUi ? "VersionsRunWinUiHint" : "VersionsRunWinAppHint");
            _buildHint.Visibility = _state.IsBuildCustom ? Visibility.Collapsed : Visibility.Visible;
            _runHint.Visibility = _state.IsRuntimeCustom ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(_buildHint, _buildHint.Text);
            AutomationProperties.SetName(_runHint, _runHint.Text);
        }
        finally { _isUpdating = false; }
        UpdateFeedStatus();
    }

    private static void UpdatePackageChoices(ComboBox combo, string firstKey, bool hasCustomChoice, RuntimePickerFamily family)
    {
        if (combo.Items.Count == 0)
        {
            combo.Items.Add(GetString(firstKey));
            combo.Items.Add(GetString("VersionsWinUi"));
        }
        if (hasCustomChoice && combo.Items.Count == 2) combo.Items.Add(GetString("VersionsCustomPackage"));
        if (!hasCustomChoice && combo.Items.Count == 3) combo.Items.RemoveAt(2);
        combo.SelectedIndex = family == RuntimePickerFamily.Custom ? hasCustomChoice ? 2 : -1 : (int)family;
    }

    private static RuntimePickerFamily SelectedFamily(ComboBox combo) =>
        combo.SelectedIndex == 2 ? RuntimePickerFamily.Custom : (RuntimePickerFamily)combo.SelectedIndex;

    private void ChoiceChanged(RuntimeVersionChoice choice)
    {
        if (_isUpdating || _isClosed || !IsActiveChoice(choice)) return;
        _state.SetValue(choice.Role, choice.Value);
        UpdateEditorLayout();
        UpdatePrimary();
    }

    private void BuildPackageChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!CanChangeFamily || _buildPackage.SelectedIndex < 0) return;
        var family = SelectedFamily(_buildPackage);
        RequestSelection(_state.ProposeBuildFamily(family), _buildPackage,
            _state.IsBuildFamilyConfirmationRequired(family));
    }

    private void RunPackageChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!CanChangeFamily || _state.RuntimesMatch || _runPackage.SelectedIndex < 0) return;
        var family = SelectedFamily(_runPackage);
        RequestSelection(_state.ProposeRuntimeFamily(family), _runPackage,
            _state.IsRuntimeFamilyConfirmationRequired(family));
    }

    private bool CanChangeFamily => !_isUpdating && !_isClosed && !IsBusy
        && _pendingChange is null && _pendingDiscard == DiscardAction.None;

    private void DifferentRuntimeClicked(object sender, RoutedEventArgs args)
    {
        if (!CanChangeFamily) return;
        bool isSameAsBuild = _differentRuntime.IsChecked != true;
        RequestSelection(_state.ProposeRuntimePolicy(isSameAsBuild), _differentRuntime,
            _state.IsRuntimePolicyConfirmationRequired(isSameAsBuild));
    }

    private void RequestSelection(SdkRuntimeSelection selection, Control returnFocus,
        bool isConfirmationRequired = false)
    {
        RuntimeVersionField[] resets = _state.GetResetFields(selection);
        var change = new PendingChange(selection, returnFocus);
        // Ordinary switches retain drafts and need no destructive-reset prompt.
        // Only replacing an imported expert side requires explicit confirmation.
        if (!isConfirmationRequired)
        {
            ApplySelection(change);
            return;
        }
        _pendingChange = change;
        _resetNotice.Message = resets.Length == 0
            ? Format("VersionsSimplifyDescription",
                DescribeBuildSelection(_state.Selection, IsPrereleaseResolutionEnabled),
                DescribeRuntimeSelection(_state.Selection, IsPrereleaseResolutionEnabled))
            : Format("VersionsResetDescription", string.Join("\n", resets.Select(field =>
            Format("VersionsResetField", FieldLabel(field),
                DescribeField(_state.Selection, field, IsPrereleaseResolutionEnabled),
                DescribeField(selection, field, IsPrereleaseResolutionEnabled)))));
        AutomationProperties.SetName(_resetNotice, Format("VersionsHelpWithEntry", _resetNotice.Title, _resetNotice.Message));
        _resetNotice.IsOpen = true;
        UpdateEditorLayout();
        UpdatePrimary();
        _resetNotice.StartBringIntoView();
        _keepChoices.Focus(FocusState.Programmatic);
        RaiseLiveEvent(_resetNotice);
    }

    private void ApplySelection(PendingChange change)
    {
        bool didRuntimeMatch = _state.RuntimesMatch;
        _pendingChange = null;
        _resetNotice.IsOpen = false;
        _isUpdating = true;
        try
        {
            _state.Replace(change.Selection);
            foreach (RuntimeVersionChoice choice in _choices)
            {
                string? value = RuntimePickerState.GetValue(_state.Selection, choice.Role);
                if (!string.Equals(choice.Value, value, StringComparison.OrdinalIgnoreCase))
                    choice.SetValue(value);
            }
        }
        finally { _isUpdating = false; }
        UpdateEditorLayout();
        UpdatePrimary();
        if (didRuntimeMatch != _state.RuntimesMatch) AdjustHeightForRuntime();
        if (ReferenceEquals(change.ReturnFocus, _buildPackage) && GetBuildChoice() is { } build) build.Focus();
        else if ((ReferenceEquals(change.ReturnFocus, _runPackage) || ReferenceEquals(change.ReturnFocus, _differentRuntime))
            && GetRuntimeChoice() is { } run) run.Focus();
        else change.ReturnFocus.Focus(FocusState.Programmatic);
    }

    private RuntimeVersionChoice? GetBuildChoice() => _state.BuildFamily switch
    {
        RuntimePickerFamily.WinApp => _winAppSdk,
        RuntimePickerFamily.WinUi => _winUiSdk,
        _ => null,
    };

    private RuntimeVersionChoice? GetRuntimeChoice() => _state.RuntimesMatch ? null : _state.RuntimeFamily switch
    {
        RuntimePickerFamily.WinApp => _winAppRuntime,
        RuntimePickerFamily.WinUi => _winUiRuntime,
        _ => null,
    };

    private bool IsActiveChoice(RuntimeVersionChoice choice) =>
        ReferenceEquals(choice, GetBuildChoice()) || ReferenceEquals(choice, GetRuntimeChoice());

    private void FocusBuildEditor()
    {
        if (GetBuildChoice() is { } choice) choice.Focus();
        else _buildPackage.Focus(FocusState.Programmatic);
    }

    private void ConfirmResetClicked(object sender, RoutedEventArgs args)
    {
        if (_pendingChange is { } change && !IsBusy && _pendingDiscard == DiscardAction.None) ApplySelection(change);
    }

    private void KeepChoicesClicked(object sender, RoutedEventArgs args)
    {
        if (_pendingChange is not { } change || IsBusy || _pendingDiscard != DiscardAction.None) return;
        _pendingChange = null;
        _resetNotice.IsOpen = false;
        UpdatePrimary();
        change.ReturnFocus.Focus(FocusState.Programmatic);
    }

    private void PrereleaseChanged(object sender, RoutedEventArgs args)
    {
        if (_isClosed || IsBusy || _state.IsStale || !_isHostAvailable || _pendingDiscard != DiscardAction.None) return;
        _ = LoadVersionsAsync("wasdk");
        _ = LoadVersionsAsync("winui");
    }

    private async Task LoadVersionsAsync(string kind)
    {
        if (_isClosed || IsBusy || _state.IsStale || !_isHostAvailable) return;
        if (kind == "wasdk") _wasdkLookup?.Cancel();
        else _winuiLookup?.Cancel();
        using var lookup = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        if (kind == "wasdk") _wasdkLookup = lookup;
        else _winuiLookup = lookup;
        string label = GetString(kind == "wasdk" ? "VersionsWinAppSdk" : "VersionsWinUi");
        foreach (RuntimeVersionChoice choice in _choices.Where(choice => choice.Kind == kind)) choice.SetLoading(true);
        _feedMessages[kind] = Format("VersionsFeedLoading", label);
        UpdateFeedStatus();
        try
        {
            bool isPrereleaseSuggestionsEnabled = _prerelease.IsChecked == true;
            // A saved latest policy must still display the right concrete package
            // when prerelease suggestions are hidden. Filtering the UI is separate.
            var details = await _client.ListVersionDetailsAsync(
                _snippet, kind, isPrereleaseSuggestionsEnabled || IsPrereleaseResolutionEnabled, lookup.Token);
            if (_isClosed || lookup.IsCancellationRequested) return;
            foreach (RuntimeVersionChoice choice in _choices.Where(choice => choice.Kind == kind))
                choice.SetVersions(details.Versions, isPrereleaseSuggestionsEnabled);
            if (!string.IsNullOrWhiteSpace(details.Warning))
                _feedMessages[kind] = Format("VersionsFeedDateWarning", label, details.Warning);
            else if (details.Versions.Length == 0)
                _feedMessages[kind] = Format("VersionsFeedEmpty", label);
            else
                _feedMessages.Remove(kind);
            UpdateFeedStatus();
        }
        catch (OperationCanceledException) when (lookup.IsCancellationRequested) { }
        catch (Exception ex) when (MainWindow.IsToolbarFailure(ex))
        {
            if (!_isClosed && !lookup.IsCancellationRequested)
            {
                string message = Format("VersionsFeedUnavailable", label, ex.Message);
                _feedMessages[kind] = message;
                UpdateFeedStatus();
                _reportError(message);
            }
        }
        finally
        {
            bool isCurrent = kind == "wasdk" ? _wasdkLookup == lookup : _winuiLookup == lookup;
            if (isCurrent)
            {
                if (kind == "wasdk") _wasdkLookup = null;
                else _winuiLookup = null;
                if (!_isClosed)
                {
                    foreach (RuntimeVersionChoice choice in _choices.Where(choice => choice.Kind == kind)) choice.SetLoading(false);
                    if (_state.IsBuildCustom || _state.IsRuntimeCustom) UpdateEditorLayout();
                }
                if (!_isClosed && lookup.IsCancellationRequested)
                {
                    _feedMessages[kind] = Format("VersionsFeedCanceled", label);
                    UpdateFeedStatus();
                }
            }
        }
    }

    private void UpdateFeedStatus() =>
        SetLiveText(_feedStatus, string.Join("\n", new[] { "wasdk", "winui" }
            .Where(kind => _feedMessages.ContainsKey(kind) && (_state.IsBuildCustom || GetBuildChoice()?.Kind == kind
                || (!_state.RuntimesMatch && (_state.IsRuntimeCustom || GetRuntimeChoice()?.Kind == kind))))
            .Select(kind => _feedMessages[kind])));

    private async void BrowseClickedAsync(RuntimeVersionChoice choice)
    {
        if (_isClosed || _isHeadless || IsBusy || _pendingChange is not null || _pendingDiscard != DiscardAction.None
            || !IsActiveChoice(choice)) return;
        _isBrowsing = true;
        UpdateBusyState();
        try
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".nupkg");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
            var file = await picker.PickSingleFileAsync().AsTask(_lifetimeToken);
            if (_isClosed || file is null) return;
            choice.SetLocalPath(file.Path);
            SetStatus("");
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception ex) when (MainWindow.IsToolbarFailure(ex))
        {
            if (!_isClosed) ReportError(Format("VersionsBrowseError", ex.Message));
        }
        finally
        {
            _isBrowsing = false;
            if (!_isClosed) UpdateBusyState();
        }
    }

    private SdkRuntimeSelection GetSelection()
    {
        foreach (RuntimeVersionChoice choice in _choices) choice.GetValue();
        return _state.Selection.Normalize();
    }

    private void UpdatePrimary()
    {
        if (_isClosed) return;
        bool isValid = false;
        bool hasFieldError = false;
        foreach (RuntimeVersionChoice choice in _choices)
        {
            try
            {
                choice.GetValue();
                choice.SetValidation("");
            }
            catch (ArgumentException ex)
            {
                choice.SetValidation(ex.Message);
                hasFieldError = true;
            }
        }
        string arguments = string.Empty;
        try
        {
            if (hasFieldError) throw new ArgumentException(GetString("VersionsCheckFields"));
            SdkRuntimeSelection selection = _state.Selection.Normalize();
            arguments = selection.ToPowerShellArguments(IsPrereleaseResolutionEnabled);
            SetLiveText(_validation, "");
            isValid = true;
        }
        catch (ArgumentException ex)
        {
            SetLiveText(_validation, ex.Message);
        }
        if (_arguments.Text != arguments)
        {
            _arguments.Text = arguments;
            SetLiveText(_copyStatus, "");
        }
        UpdateMatchingHelp();
        // Closed inline notices must not leave form-section spacing behind.
        _resetNotice.Visibility = _resetNotice.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        _staleNotice.Visibility = _staleNotice.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        _discardNotice.Visibility = _discardNotice.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        bool canEdit = !IsBusy && _pendingChange is null && _pendingDiscard == DiscardAction.None;
        _buildPackage.IsEnabled = _runPackage.IsEnabled = _differentRuntime.IsEnabled = canEdit;
        _prerelease.IsEnabled = canEdit && !_state.IsStale && _isHostAvailable;
        _confirmReset.IsEnabled = _keepChoices.IsEnabled = !IsBusy && _pendingDiscard == DiscardAction.None;
        _copy.IsEnabled = canEdit && isValid;
        _save.IsEnabled = canEdit && isValid && !_state.IsStale && _isHostAvailable;
        _close.IsEnabled = !IsBusy;
        _reload.IsEnabled = !IsBusy && _pendingDiscard == DiscardAction.None && _state.IsStale && _isHostAvailable;
        _confirmDiscard.IsEnabled = !IsBusy && (_pendingDiscard != DiscardAction.Reload || _isHostAvailable);
        _keepDraft.IsEnabled = !IsBusy;
        foreach (RuntimeVersionChoice choice in _choices)
        {
            choice.SetEditingEnabled(canEdit && IsActiveChoice(choice));
            choice.SetBrowsingEnabled(canEdit && !_isHeadless && IsActiveChoice(choice));
        }
    }

    private void UpdateMatchingHelp()
    {
        SdkRuntimeSelection selection = _state.Selection;
        string latestHelp = GetString(IsPrereleaseResolutionEnabled ? "VersionsHelpLatestPrerelease" : "VersionsHelpLatestStable");
        _winAppSdk.SetHelp(selection.WinAppSdk == "latest" ? latestHelp : GetString("VersionsBuildWinAppHint"));
        _winUiSdk.SetHelp(GetString("VersionsBuildWinUiHint"));
        _winAppRuntime.SetHelp(selection.WinAppRuntime == "latest" ? latestHelp : GetString("VersionsRunWinAppHint"));
        _winUiRuntime.SetHelp(GetString("VersionsRunWinUiHint"));
    }

    private void CopyClicked(object sender, RoutedEventArgs args)
    {
        if (_isClosed || !_copy.IsEnabled) return;
        try
        {
            var package = new DataPackage();
            package.SetText(_arguments.Text);
            Clipboard.SetContent(package);
            Clipboard.Flush();
            SetLiveText(_copyStatus, GetString("VersionsCopied"));
        }
        catch (Exception ex) when (MainWindow.IsToolbarFailure(ex))
        {
            string message = Format("VersionsCopyError", ex.Message);
            SetLiveText(_copyStatus, message);
            _reportError(message);
        }
    }

    private void UpdateBusyState()
    {
        _body.IsEnabled = !IsBusy;
        UpdatePrimary();
    }

    private async void RestartClickedAsync(object sender, RoutedEventArgs args)
    {
        if (_isClosed || !_save.IsEnabled || IsBusy || _state.IsStale || !_isHostAvailable) return;
        using var apply = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        _applyCancellation = apply;
        _isApplying = true;
        UpdateBusyState();
        _wasdkLookup?.Cancel();
        _winuiLookup?.Cancel();
        SetStatus(GetString("VersionsPreparing"));
        try
        {
            SdkRuntimeSelection selection = GetSelection();
            RunnerControlResponse result = await _client.SendAsync(
                _snippet, "apply", "wasdk", false, null, apply.Token, selection: selection);
            if (!_isClosed)
            {
                if (!result.IsRestarting)
                    throw new InvalidOperationException(GetString("VersionsRestartNotConfirmed"));
                _isRestarting = true;
                SetStatus(GetString("VersionsRestarting"));
            }
        }
        catch (OperationCanceledException) when (apply.IsCancellationRequested)
        {
            if (!_isClosed && !_lifetimeToken.IsCancellationRequested)
                SetStatus(GetString(_state.IsStale ? "VersionsApplyStale" : "VersionsHostUnavailable"));
        }
        catch (Exception ex) when (MainWindow.IsToolbarFailure(ex))
        {
            if (!_isClosed) ReportError(ex.Message);
        }
        finally
        {
            _applyCancellation = null;
            _isApplying = false;
            if (!_isClosed) UpdateBusyState();
        }
    }

    private static void SetLiveIdentity(TextBlock control, string id, string nameKey)
    {
        MainWindow.SetControlIdentity(control, id, GetString(nameKey));
        AutomationProperties.SetLiveSetting(control, AutomationLiveSetting.Polite);
    }

    private static void RaiseLiveEvent(FrameworkElement control)
    {
        var peer = FrameworkElementAutomationPeer.FromElement(control)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(control);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void SetLiveText(TextBlock control, string message)
    {
        if (_isClosed || control.Text == message) return;
        control.Text = message;
        AutomationProperties.SetName(control, message);
        control.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RaiseLiveEvent(control);
    }

    private void SetStatus(string message)
    {
        SetLiveText(_status, message);
        if (!_isClosed && message.Length > 0) _status.StartBringIntoView();
    }

    private void ReportError(string message)
    {
        SetStatus(message);
        _reportError(message);
    }

    private void WindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_isClosed || _canClose) return;
        if (IsBusy)
        {
            args.Cancel = true;
            return;
        }
        if (_state.HasChanges)
        {
            args.Cancel = true;
            RequestDiscard(DiscardAction.Close);
        }
    }

    private void OwnerClosed(object sender, WindowEventArgs args) => Dispose();

    private void WindowClosed(object sender, WindowEventArgs args) => ReleaseResources();

    // Preview exit/restart is authoritative and never prompts to discard a draft.
    public void Dispose()
    {
        if (_isClosed) return;
        _canClose = true;
        Close();
    }

    private void ReleaseResources()
    {
        if (_isClosed) return;
        _isClosed = true;
        _lifetime.Cancel();
        _wasdkLookup?.Cancel();
        _winuiLookup?.Cancel();
        _applyCancellation?.Cancel();
        _lifetime.Dispose();
        if (_themeRoot is not null) _themeRoot.ActualThemeChanged -= RootThemeChanged;
        foreach (RuntimeVersionChoice choice in _choices) choice.Dispose();
        _buildPackage.SelectionChanged -= BuildPackageChanged;
        _runPackage.SelectionChanged -= RunPackageChanged;
        _differentRuntime.Click -= DifferentRuntimeClicked;
        _confirmReset.Click -= ConfirmResetClicked;
        _keepChoices.Click -= KeepChoicesClicked;
        _copy.Click -= CopyClicked;
        _prerelease.Click -= PrereleaseChanged;
        _save.Click -= RestartClickedAsync;
        _close.Click -= CloseClicked;
        _reload.Click -= ReloadClicked;
        _confirmDiscard.Click -= ConfirmDiscardClicked;
        _keepDraft.Click -= KeepDraftClicked;
        _root.Loaded -= ContentLoaded;
        _root.ActualThemeChanged -= WindowThemeChanged;
        _uiSettings.ColorValuesChanged -= SystemColorsChanged;
        AppWindow.Closing -= WindowClosing;
        Closed -= WindowClosed;
        _owner.Closed -= OwnerClosed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out NativeRect bounds);
}
