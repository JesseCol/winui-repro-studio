using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using ReproStudio.Shared;
using static ReproStudio_Runner.VersionStrings;

namespace ReproStudio_Runner;

/// <summary>A single package editor. Annotated suggestions never become persisted values.</summary>
internal sealed class RuntimeVersionChoice : IDisposable
{
    private readonly ComboBox _mode = new()
    {
        IsEditable = true,
        IsTextSearchEnabled = false,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        MaxDropDownHeight = 240,
    };
    private readonly TextBlock _path = new()
    {
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
        IsTabStop = true,
        FontSize = 12,
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock _validation = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Visibility = Visibility.Collapsed };
    private readonly TextBlock _latestStatus = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Visibility = Visibility.Collapsed };
    private readonly Button? _browse;
    private readonly List<RuntimeVersionOption> _options = [];
    private readonly Dictionary<string, string> _knownLabels = new(StringComparer.OrdinalIgnoreCase);
    private bool _includePrerelease;
    private readonly long _textChangedToken;
    private PackageVersionInfo[] _versions = [];
    private string _help = "";
    private bool _isPrereleaseSuggestionsEnabled;
    private bool _hasEditedText;
    private bool _isLoading;
    private bool _isUpdating;

    public RuntimeVersionChoice(string label, string id, RuntimeVersionField role, string? value, bool includePrerelease)
    {
        Role = role;
        _includePrerelease = includePrerelease;
        Value = RuntimePickerState.NormalizeValue(role, value);
        _mode.Header = GetString("VersionsVersion");
        _mode.PlaceholderText = GetString(IsWinUi ? "VersionsPackagePlaceholder" : "VersionsVersionPlaceholder");
        MainWindow.SetControlIdentity(_mode, id + "Mode", Format("VersionsVersionName", label));
        MainWindow.SetControlIdentity(_path, id + "Path", Format("VersionsPathName", label));
        MainWindow.SetControlIdentity(_validation, id + "Validation", Format("VersionsValidationName", label));
        AutomationProperties.SetLiveSetting(_validation, AutomationLiveSetting.Polite);
        MainWindow.SetControlIdentity(_latestStatus, id + "LatestStatus", GetString("VersionsLatestStatusName"));
        AutomationProperties.SetLiveSetting(_latestStatus, AutomationLiveSetting.Polite);
        var entry = new Grid { ColumnSpacing = 8 };
        entry.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        entry.Children.Add(_mode);
        if (IsWinUi)
        {
            _browse = new Button
            {
                Content = new TextBlock { Text = GetString("VersionsBrowse"), TextWrapping = TextWrapping.Wrap },
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            MainWindow.SetControlIdentity(_browse, id + "Browse", Format("VersionsBrowseName", label));
            ToolTipService.SetToolTip(_browse, Format("VersionsBrowseHelp", label));
            _browse.Click += BrowseClicked;
            entry.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_browse, 1);
            entry.Children.Add(_browse);
        }
        Content.Children.Add(entry);
        Content.Children.Add(_latestStatus);
        Content.Children.Add(_path);
        Content.Children.Add(_validation);
        RebuildOptions();
        _mode.SelectionChanged += ModeChanged;
        _mode.TextSubmitted += TextSubmitted;
        _textChangedToken = _mode.RegisterPropertyChangedCallback(ComboBox.TextProperty, TextChanged);
    }

    public StackPanel Content { get; } = new() { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Stretch };
    public RuntimeVersionField Role { get; }
    public string? Value { get; private set; }
    public string LatestStatusText => _latestStatus.Text;
    public string Kind => IsWinUi ? "winui" : "wasdk";
    private bool IsWinUi => Role is RuntimeVersionField.WinUiSdk or RuntimeVersionField.WinUiRuntime;
    public event Action<RuntimeVersionChoice>? Changed;
    public event Action<RuntimeVersionChoice>? BrowseRequested;

    public string? GetValue()
    {
        if (Value is not null && Value.Length == 0)
            throw new ArgumentException(GetString(IsWinUi ? "VersionsEnterPackage" : "VersionsEnterVersion"));
        return Role switch
        {
            RuntimeVersionField.WinAppSdk => SdkSelection.Normalize(Value),
            RuntimeVersionField.WinUiSdk => SdkRuntimeSelection.NormalizeWinUiSdk(Value),
            RuntimeVersionField.WinAppRuntime => RuntimeSelection.NormalizeWinAppRuntime(Value),
            RuntimeVersionField.WinUiRuntime => RuntimeSelection.NormalizeWinUiRuntime(Value),
            _ => throw new ArgumentOutOfRangeException(nameof(Role)),
        };
    }

    public void SetValue(string? value)
    {
        Value = RuntimePickerState.NormalizeValue(Role, value);
        _hasEditedText = false;
        RebuildOptions();
    }

    public void SetHelp(string text)
    {
        _help = text;
        UpdateHelp();
    }

    public void SetValidation(string message)
    {
        if (_validation.Text == message) return;
        _validation.Text = message;
        AutomationProperties.SetName(_validation, message);
        _validation.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var peer = FrameworkElementAutomationPeer.FromElement(_validation)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(_validation);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    public void SetLoading(bool isLoading)
    {
        _isLoading = isLoading;
        RebuildOptions(preserveText: true);
    }

    public void SetVersions(PackageVersionInfo[] versions, bool isPrereleaseSuggestionsEnabled = false)
    {
        _versions = versions;
        _isPrereleaseSuggestionsEnabled = isPrereleaseSuggestionsEnabled;
        _isLoading = false;
        RebuildOptions(preserveText: true);
    }

    public void SetResolutionPolicy(bool includePrerelease)
    {
        if (_includePrerelease == includePrerelease) return;
        _includePrerelease = includePrerelease;
        RebuildOptions();
    }

    public void SetLocalPath(string path)
    {
        SetValue(path);
        Changed?.Invoke(this);
    }

    public void Focus() => _mode.Focus(FocusState.Programmatic);

    public void SetEditingEnabled(bool isEnabled) => _mode.IsEnabled = isEnabled;

    public void SetBrowsingEnabled(bool isEnabled)
    {
        if (_browse is not null) _browse.IsEnabled = isEnabled;
    }

    private void RebuildOptions(bool preserveText = false)
    {
        string text = _mode.Text;
        _isUpdating = true;
        try
        {
            _options.Clear();
            RuntimeVersionOption[] all = RuntimeVersionLabels.CreateOptions(_versions, CultureInfo.CurrentCulture,
                GetString("VersionsPublicationDateFormat"), GetString("VersionsDatedVersion"),
                GetString("VersionsLatestStableVersion"), GetString("VersionsLatestStableDatedVersion"));
            foreach (RuntimeVersionOption option in all)
            {
                // Retain old annotations across refresh/filter changes so pasted or
                // unfinished labels can still resolve to a plain package identity.
                _knownLabels[option.Label] = option.Version;
                if (_isPrereleaseSuggestionsEnabled || !RuntimeVersionLabels.IsPrerelease(option.Version))
                    _options.Add(option);
            }
            bool isLiteral = !string.IsNullOrEmpty(Value) && Value is not ("latest" or "from-winui" or "match" or "base" or "runtime");
            if (isLiteral && _options.All(option => !Same(option.Version, Value)))
                _options.Insert(0, all.FirstOrDefault(option => Same(option.Version, Value)) ?? new(Value!, Value!));
            _mode.Items.Clear();
            foreach (RuntimeVersionOption option in _options) _mode.Items.Add(option.Label);
            int selected = _options.FindIndex(option => Same(option.Version, Value));
            _mode.SelectedIndex = selected;
            bool isLatest = Value == "latest";
            string? displayVersion = isLatest ? RuntimeVersionLabels.ResolveLatest(_versions, _includePrerelease) : Value;
            string display = all.FirstOrDefault(option => Same(option.Version, displayVersion))?.Label
                ?? (isLiteral ? Value! : string.Empty);
            // Editable ComboBox commits matching text on focus loss. A saved
            // symbolic policy must not become a literal just because focus moves.
            // Display its concrete suggestion once, as a placeholder,
            // leaving no selected item until the user explicitly chooses one.
            _mode.Text = isLatest ? string.Empty : preserveText && _hasEditedText ? text : display;
            _mode.PlaceholderText = isLatest && displayVersion is not null ? display
                : GetString(isLatest ? "VersionsLatestUnresolvedPlaceholder"
                    : IsWinUi ? "VersionsPackagePlaceholder" : "VersionsVersionPlaceholder");
            SetLatestStatus(!isLatest ? "" : displayVersion is not null
                ? GetString(_includePrerelease ? "VersionsLatestPrereleasePolicyRetained" : "VersionsLatestStablePolicyRetained")
                : GetString(_isLoading ? "VersionsLatestLoading" : "VersionsLatestUnresolved"));
            UpdatePath();
            UpdateHelp();
        }
        finally { _isUpdating = false; }
    }

    private void SetLatestStatus(string text)
    {
        if (_latestStatus.Text == text) return;
        _latestStatus.Text = text;
        AutomationProperties.SetName(_latestStatus, text);
        _latestStatus.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var peer = FrameworkElementAutomationPeer.FromElement(_latestStatus)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(_latestStatus);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void UpdatePath()
    {
        bool isPackage = IsWinUi && Value?.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) == true;
        _path.Text = isPackage ? Value! : string.Empty;
        AutomationProperties.SetName(_path, _path.Text);
        _path.Visibility = isPackage ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateHelp()
    {
        string entryHelp = GetString(IsWinUi ? "VersionsPackageEntryHelp" : "VersionsVersionEntryHelp");
        string text = _help.Length == 0 ? entryHelp : Format("VersionsHelpWithEntry", _help, entryHelp);
        ToolTipService.SetToolTip(_mode, text);
        AutomationProperties.SetHelpText(_mode, text);
    }

    private void SetEditedValue(string? value)
    {
        value = RuntimePickerState.NormalizeValue(Role, value);
        if (Same(Value, value)) return;
        Value = value;
        UpdatePath();
        if (Value != "latest") SetLatestStatus("");
        Changed?.Invoke(this);
    }

    private string? ParseText(string text)
    {
        return _knownLabels.TryGetValue(text.Trim(), out string? version) ? version
            : RuntimeVersionLabels.ParseEntry(text, _options);
    }

    private void TextChanged(DependencyObject sender, DependencyProperty property)
    {
        if (_isUpdating) return;
        _hasEditedText = true;
        SetEditedValue(ParseText(_mode.Text));
    }

    private void TextSubmitted(ComboBox sender, ComboBoxTextSubmittedEventArgs args)
    {
        // Keep exact/partial versions even if they are absent from (or older than) the feed.
        args.Handled = true;
        if (_isUpdating || !_hasEditedText) return;
        SetEditedValue(ParseText(args.Text));
        _hasEditedText = false;
        RebuildOptions();
    }

    private void ModeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_isUpdating && _mode.SelectedIndex >= 0)
        {
            _hasEditedText = false;
            SetEditedValue(_options[_mode.SelectedIndex].Version);
        }
    }

    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    private void BrowseClicked(object sender, RoutedEventArgs args) => BrowseRequested?.Invoke(this);

    public void Dispose()
    {
        _mode.UnregisterPropertyChangedCallback(ComboBox.TextProperty, _textChangedToken);
        _mode.SelectionChanged -= ModeChanged;
        _mode.TextSubmitted -= TextSubmitted;
        if (_browse is not null) _browse.Click -= BrowseClicked;
        Changed = null;
        BrowseRequested = null;
    }
}
