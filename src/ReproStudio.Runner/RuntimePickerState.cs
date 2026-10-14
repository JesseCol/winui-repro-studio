using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NuGet.Versioning;
using ReproStudio.Shared;

namespace ReproStudio_Runner;

internal enum RuntimeVersionField { WinAppSdk, WinUiSdk, WinAppRuntime, WinUiRuntime }
internal enum RuntimePickerPreset { Custom = -1, WinAppSdk, WinUi }
internal enum RuntimePickerFamily { Custom = -1, WinApp, WinUi }

internal sealed record RuntimeVersionOption(string Label, string Version);

/// <summary>Display metadata stays separate from the literal package identity sent to the host.</summary>
internal static class RuntimeVersionLabels
{
    public static PackageVersionInfo[] OrderVersions(IEnumerable<PackageVersionInfo> versions) => versions
        .Where(item => NuGetVersion.TryParse(item.Version, out _))
        .GroupBy(item => item.Version, StringComparer.OrdinalIgnoreCase)
        // Preserve the host's source priority, including an honest null date.
        .Select(group => group.First())
        .OrderByDescending(item => NuGetVersion.Parse(item.Version))
        .ToArray();

    public static bool IsPrerelease(string version) =>
        NuGetVersion.TryParse(version, out NuGetVersion? parsed) && parsed.IsPrerelease;

    public static string? ResolveLatest(IEnumerable<PackageVersionInfo> versions, bool includePrerelease) =>
        OrderVersions(versions).FirstOrDefault(item => includePrerelease || !IsPrerelease(item.Version))?.Version;

    public static RuntimeVersionOption[] CreateOptions(
        IEnumerable<PackageVersionInfo> versions, CultureInfo culture, string dateFormat,
        string datedFormat, string latestFormat, string latestDatedFormat)
    {
        PackageVersionInfo[] ordered = OrderVersions(versions);
        string? latestStable = ResolveLatest(ordered, false);
        return ordered.Select(item =>
        {
            // The NuGet timestamp is UTC. Do not let a local offset shift the release month.
            string? date = item.Published is { } published
                ? published.UtcDateTime.ToString(dateFormat, culture) : null;
            bool isLatestStable = string.Equals(item.Version, latestStable, StringComparison.OrdinalIgnoreCase);
            string label = date is not null
                ? string.Format(culture, isLatestStable ? latestDatedFormat : datedFormat, item.Version, date)
                : isLatestStable ? string.Format(culture, latestFormat, item.Version) : item.Version;
            return new RuntimeVersionOption(label, item.Version);
        }).ToArray();
    }

    public static string ParseEntry(string text, IEnumerable<RuntimeVersionOption> options) =>
        options.FirstOrDefault(option => string.Equals(option.Label, text.Trim(), StringComparison.OrdinalIgnoreCase))?.Version
            ?? text;
}

/// <summary>
/// Identity of the submitted request, not a claim about the current bytes on disk.
/// The host still validates the original source transaction before committing.
/// </summary>
internal sealed record RuntimePickerSnapshot(
    Guid RequestId, string SourceHash, string? SourcePath, string SelectionHash,
    bool IncludePrerelease, string? PairKey, Guid? HostSessionId, int? HostProcessId, long? HostStartTime)
{
    public static RuntimePickerSnapshot Capture(Snippet snippet)
    {
        SdkRuntimeSelection selection = RuntimePickerState.GetRequestedSelection(snippet);
        return new(snippet.RequestId,
            Hash(snippet.Xaml, snippet.CSharp, snippet.Title, snippet.Notes,
                snippet.Theme, snippet.FlowDirection, snippet.Background, snippet.Dpi.ToString(CultureInfo.InvariantCulture)),
            snippet.SourcePath,
            Hash(selection.WinAppSdk, selection.WinUiSdk, selection.WinAppRuntime, selection.WinUiRuntime),
            snippet.IncludePrerelease, snippet.Pair?.Key, snippet.ControlHost?.SessionId,
            snippet.ControlHost?.ProcessId, snippet.ControlHost?.StartTimeUtcTicks);
    }

    private static string Hash(params string?[] values)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string? value in values)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
            // Length framing distinguishes null, empty and embedded separators.
            hash.AppendData(BitConverter.GetBytes(value is null ? -1 : bytes.Length));
            hash.AppendData(bytes);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

/// <summary>Active choices and retained per-family drafts, never resolved package identities.</summary>
internal sealed class RuntimePickerState
{
    private SdkRuntimeSelection _loadedSelection;
    private readonly Dictionary<RuntimePickerFamily, SdkRuntimeSelection> _buildDrafts = [];
    private readonly Dictionary<RuntimePickerFamily, SdkRuntimeSelection> _runtimeDrafts = [];
    private RuntimePickerFamily _lastRuntimeFamily;

    public RuntimePickerState(SdkRuntimeSelection requested, RuntimePickerSnapshot? snapshot = null)
    {
        Selection = Copy(requested);
        _loadedSelection = Copy(Selection);
        LoadedSnapshot = LatestSnapshot = snapshot;
        RememberSelection();
    }

    public SdkRuntimeSelection Selection { get; private set; }
    public RuntimePickerSnapshot? LoadedSnapshot { get; private set; }
    public RuntimePickerSnapshot? LatestSnapshot { get; private set; }
    public bool IsStale => LoadedSnapshot != LatestSnapshot;
    public bool RuntimesMatch => Selection.WinAppRuntime == "match" && Selection.WinUiRuntime == "match";
    public bool HasChanges => Enum.GetValues<RuntimeVersionField>()
        .Any(choice => !Same(GetValue(Selection, choice), GetValue(_loadedSelection, choice)));

    public RuntimePickerFamily BuildFamily => Selection.WinAppSdk == "from-winui" && Selection.WinUiSdk is not null
        ? RuntimePickerFamily.WinUi
        : IsPackage(Selection.WinAppSdk) && Selection.WinUiSdk is null ? RuntimePickerFamily.WinApp
        : RuntimePickerFamily.Custom;

    public RuntimePickerFamily RuntimeFamily => RuntimesMatch ? RuntimePickerFamily.Custom
        : Selection.WinAppRuntime == "from-winui" && IsPackage(Selection.WinUiRuntime)
            ? RuntimePickerFamily.WinUi
        : IsPackage(Selection.WinAppRuntime) && Selection.WinUiRuntime == "runtime"
            ? RuntimePickerFamily.WinApp
        : RuntimePickerFamily.Custom;

    public bool IsBuildCustom => BuildFamily == RuntimePickerFamily.Custom;
    public bool IsRuntimeCustom => !RuntimesMatch && RuntimeFamily == RuntimePickerFamily.Custom;
    public bool HasCustomBuildChoice => _buildDrafts.ContainsKey(RuntimePickerFamily.Custom);
    public bool HasCustomRuntimeChoice => _runtimeDrafts.ContainsKey(RuntimePickerFamily.Custom);
    public RuntimePickerPreset Preset => !RuntimesMatch ? RuntimePickerPreset.Custom
        : BuildFamily switch
        {
            RuntimePickerFamily.WinApp => RuntimePickerPreset.WinAppSdk,
            RuntimePickerFamily.WinUi => RuntimePickerPreset.WinUi,
            _ => RuntimePickerPreset.Custom,
        };

    public void SetValue(RuntimeVersionField field, string? value)
    {
        value = NormalizeValue(field, value);
        switch (field)
        {
            case RuntimeVersionField.WinAppSdk: Selection.WinAppSdk = value!; break;
            case RuntimeVersionField.WinUiSdk: Selection.WinUiSdk = value; break;
            case RuntimeVersionField.WinAppRuntime: Selection.WinAppRuntime = value; break;
            case RuntimeVersionField.WinUiRuntime: Selection.WinUiRuntime = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(field));
        }
        RememberSelection();
    }

    public void Replace(SdkRuntimeSelection selection)
    {
        RememberSelection();
        Selection = Copy(selection);
        RememberSelection();
    }

    // Observation never changes the draft or its baseline, even when it is clean.
    public void Observe(RuntimePickerSnapshot snapshot) => LatestSnapshot = snapshot;

    // The UI must confirm before calling this when HasChanges is true.
    public void Reload(SdkRuntimeSelection requested, RuntimePickerSnapshot snapshot)
    {
        Selection = Copy(requested);
        _loadedSelection = Copy(Selection);
        LoadedSnapshot = LatestSnapshot = snapshot;
        // Reload is an explicit discard, including the inactive family's drafts.
        _buildDrafts.Clear();
        _runtimeDrafts.Clear();
        RememberSelection();
    }

    public static SdkRuntimeSelection GetRequestedSelection(Snippet snippet)
    {
        SdkRuntimeSelection? requested = snippet.VersionSelection;
        return new()
        {
            WinAppSdk = requested is null ? snippet.Sdk ?? "latest" : requested.WinAppSdk,
            WinUiSdk = requested is null ? snippet.SdkWinUiToken : requested.WinUiSdk,
            WinAppRuntime = requested is null ? snippet.WasdkVersion : requested.WinAppRuntime,
            WinUiRuntime = requested is null ? snippet.WinUiToken : requested.WinUiRuntime,
        };
    }

    public SdkRuntimeSelection ProposePreset(RuntimePickerPreset preset) => ProposeBuildFamily(preset switch
    {
        RuntimePickerPreset.WinAppSdk => RuntimePickerFamily.WinApp,
        RuntimePickerPreset.WinUi => RuntimePickerFamily.WinUi,
        _ => throw new ArgumentOutOfRangeException(nameof(preset)),
    });

    public SdkRuntimeSelection ProposeBuildFamily(RuntimePickerFamily family)
    {
        var selection = Copy(Selection);
        if ((family == RuntimePickerFamily.Custom || !IsBuildCustom) && _buildDrafts.TryGetValue(family, out var draft))
        {
            selection.WinAppSdk = draft.WinAppSdk;
            selection.WinUiSdk = draft.WinUiSdk;
            return selection;
        }
        switch (family)
        {
            case RuntimePickerFamily.WinApp:
                if (!IsPackage(selection.WinAppSdk)) selection.WinAppSdk = string.Empty;
                selection.WinUiSdk = null;
                break;
            case RuntimePickerFamily.WinUi:
                selection.WinAppSdk = "from-winui";
                // An empty draft asks for a package; it must not invent a WinUI version.
                selection.WinUiSdk ??= string.Empty;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(family));
        }
        // Build-family changes never implicitly reset the independent native side.
        return selection;
    }

    public SdkRuntimeSelection ProposeRuntimeFamily(RuntimePickerFamily family)
    {
        var selection = Copy(Selection);
        if ((family == RuntimePickerFamily.Custom || !IsRuntimeCustom) && _runtimeDrafts.TryGetValue(family, out var draft))
        {
            selection.WinAppRuntime = draft.WinAppRuntime;
            selection.WinUiRuntime = draft.WinUiRuntime;
            return selection;
        }
        switch (family)
        {
            case RuntimePickerFamily.WinApp:
                if (!IsPackage(selection.WinAppRuntime)) selection.WinAppRuntime = string.Empty;
                selection.WinUiRuntime = "runtime";
                break;
            case RuntimePickerFamily.WinUi:
                selection.WinAppRuntime = "from-winui";
                if (!IsPackage(selection.WinUiRuntime)) selection.WinUiRuntime = string.Empty;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(family));
        }
        return selection;
    }

    public SdkRuntimeSelection ProposeRuntimePolicy(bool sameAsBuild)
    {
        var selection = Copy(Selection);
        if (sameAsBuild)
        {
            selection.WinAppRuntime = "match";
            selection.WinUiRuntime = "match";
        }
        else if (RuntimesMatch)
        {
            // Return to the user's native draft, or show an empty version editor
            // for a new family. A build version is not an invented runtime default.
            return ProposeRuntimeFamily(_runtimeDrafts.Count > 0 ? _lastRuntimeFamily
                : BuildFamily == RuntimePickerFamily.WinUi ? RuntimePickerFamily.WinUi : RuntimePickerFamily.WinApp);
        }
        return selection;
    }

    public bool IsBuildFamilyConfirmationRequired(RuntimePickerFamily family) =>
        IsBuildCustom && family != RuntimePickerFamily.Custom;

    public bool IsRuntimeFamilyConfirmationRequired(RuntimePickerFamily family) =>
        IsRuntimeCustom && family != RuntimePickerFamily.Custom;

    public bool IsRuntimePolicyConfirmationRequired(bool sameAsBuild) => sameAsBuild && IsRuntimeCustom;

    private void RememberSelection()
    {
        _buildDrafts[BuildFamily] = Copy(Selection);
        if (!RuntimesMatch)
        {
            _runtimeDrafts[RuntimeFamily] = Copy(Selection);
            _lastRuntimeFamily = RuntimeFamily;
        }
    }

    public RuntimeVersionField[] GetResetFields(SdkRuntimeSelection proposed) =>
        Enum.GetValues<RuntimeVersionField>().Where(field =>
        {
            string? current = GetValue(Selection, field);
            return !string.IsNullOrEmpty(current)
                && !Same(current, GetValue(proposed, field))
                && !Same(current, DefaultValue(field));
        }).ToArray();

    public static string? GetValue(SdkRuntimeSelection selection, RuntimeVersionField field) => field switch
    {
        RuntimeVersionField.WinAppSdk => selection.WinAppSdk,
        RuntimeVersionField.WinUiSdk => selection.WinUiSdk,
        RuntimeVersionField.WinAppRuntime => selection.WinAppRuntime,
        RuntimeVersionField.WinUiRuntime => selection.WinUiRuntime,
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    };

    public static string? NormalizeValue(RuntimeVersionField field, string? value)
    {
        string? token = value?.Trim();
        if (token is null || token.Equals("default", StringComparison.OrdinalIgnoreCase))
            return DefaultValue(field);
        // Keep incomplete/invalid text as a draft, including an empty editor.
        return token.ToLowerInvariant() is "latest" or "from-winui" or "match" or "base" or "runtime"
            ? token.ToLowerInvariant() : token;
    }

    private static string? DefaultValue(RuntimeVersionField field) => field switch
    {
        RuntimeVersionField.WinAppSdk => "latest",
        RuntimeVersionField.WinUiSdk => null,
        RuntimeVersionField.WinAppRuntime or RuntimeVersionField.WinUiRuntime => "match",
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    };

    private static bool IsPackage(string? value) => value is not null and not ("from-winui" or "match" or "base" or "runtime");
    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static SdkRuntimeSelection Copy(SdkRuntimeSelection selection) => new()
    {
        WinAppSdk = NormalizeValue(RuntimeVersionField.WinAppSdk, selection.WinAppSdk)!,
        WinUiSdk = NormalizeValue(RuntimeVersionField.WinUiSdk, selection.WinUiSdk),
        WinAppRuntime = NormalizeValue(RuntimeVersionField.WinAppRuntime, selection.WinAppRuntime),
        WinUiRuntime = NormalizeValue(RuntimeVersionField.WinUiRuntime, selection.WinUiRuntime),
    };
}
