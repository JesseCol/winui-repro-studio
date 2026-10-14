namespace ReproStudio.Shared;

/// <summary>The managed SDK choices and the independent native runtime choices.</summary>
public sealed class SdkRuntimeSelection
{
    public string WinAppSdk { get; set; } = "latest";
    public string? WinUiSdk { get; set; }
    public string? WinAppRuntime { get; set; }
    public string? WinUiRuntime { get; set; }

    public void Validate()
    {
        string sdk = SdkSelection.Normalize(WinAppSdk);
        string runtime = RuntimeSelection.NormalizeWinAppRuntime(WinAppRuntime);
        string runtimeWinUi = RuntimeSelection.NormalizeWinUiRuntime(WinUiRuntime);
        string? winui = NormalizeWinUiSdk(WinUiSdk);
        ValidateSdkChoice(sdk, winui is not null);
        ValidateRuntimeChoice(runtime, runtimeWinUi);
    }

    public SdkRuntimeSelection Normalize()
    {
        Validate();
        return new()
        {
            WinAppSdk = SdkSelection.Normalize(WinAppSdk),
            WinUiSdk = NormalizeWinUiSdk(WinUiSdk),
            WinAppRuntime = RuntimeSelection.NormalizeWinAppRuntime(WinAppRuntime),
            WinUiRuntime = RuntimeSelection.NormalizeWinUiRuntime(WinUiRuntime),
        };
    }

    internal static void ValidateSdkChoice(string sdk, bool hasWinUiSdk)
    {
        if (sdk == "base" && hasWinUiSdk)
            throw new ArgumentException("Bundled WinAppSDK APIs cannot be combined with a WinUI SDK override. Choose latest, from-winui, match or a WinAppSDK version.");
        if (sdk == "from-winui" && !hasWinUiSdk)
            throw new ArgumentException("WinAppSDK from-winui requires --winui-sdk with a published version or a full .nupkg.");
    }

    internal static void ValidateRuntimeChoice(string runtime, string runtimeWinUi)
    {
        if (runtime == "from-winui" && runtimeWinUi is "match" or "runtime")
            throw new ArgumentException("WinAppRuntime from-winui requires --winui-runtime with a published version or a full .nupkg.");
    }

    /// <summary>Explicit defaults keep copied choices independent of existing repro headers.</summary>
    public string[] ToCommandLineArguments(bool includePrerelease = false)
    {
        SdkRuntimeSelection selection = Normalize();
        string[] arguments =
        [
            "--winappsdk", selection.WinAppSdk,
            "--winui-sdk", selection.WinUiSdk ?? "default",
            "--winapp-runtime", selection.WinAppRuntime!,
            "--winui-runtime", selection.WinUiRuntime!,
        ];
        return includePrerelease ? [.. arguments, "--prerelease"] : arguments;
    }

    /// <summary>Quotes literal package paths for pasting into PowerShell, not for shell execution.</summary>
    public string ToPowerShellArguments(bool includePrerelease = false) =>
        string.Join(" ", ToCommandLineArguments(includePrerelease).Select(argument =>
            argument.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
                ? argument : "'" + argument.Replace("'", "''", StringComparison.Ordinal) + "'"));

    public static string? NormalizeWinUiSdk(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Equals("default", StringComparison.OrdinalIgnoreCase))
            return null;
        // SDK choices are package identities. "match" and "runtime" are native modes.
        RuntimeHeaderEdit.ValidateChoice("winui", value, allowRuntimeTokens: false);
        return value;
    }

    /// <summary>Source-relative package paths become absolute before entering IPC.</summary>
    public static SdkRuntimeSelection FromSource(
        ParsedSnippetFile source, string sourcePath, string? winAppSdk = null, string? winUiSdk = null,
        string? winAppRuntime = null, string? winUiRuntime = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        string? Absolute(string? token) => token?.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) == true
            ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(sourcePath))!, token))
            : token;
        return new SdkRuntimeSelection
        {
            WinAppSdk = winAppSdk ?? source.Sdk ?? "latest",
            WinUiSdk = Absolute(winUiSdk ?? source.SdkWinUiToken),
            WinAppRuntime = winAppRuntime ?? source.WasdkVersion,
            WinUiRuntime = Absolute(winUiRuntime ?? source.WinUiToken),
        }.Normalize();
    }
}
