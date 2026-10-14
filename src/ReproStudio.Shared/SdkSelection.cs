using NuGet.Versioning;

namespace ReproStudio.Shared;

/// <summary>API selection is independent of the native runtime selection.</summary>
public static class SdkSelection
{
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Equals("default", StringComparison.OrdinalIgnoreCase)
            || value.Equals("latest", StringComparison.OrdinalIgnoreCase))
            return "latest";
        if (value.Equals("match", StringComparison.OrdinalIgnoreCase)) return "match";
        if (value.Equals("base", StringComparison.OrdinalIgnoreCase)) return "base";
        if (value.Equals("from-winui", StringComparison.OrdinalIgnoreCase)) return "from-winui";
        if (value != value.Trim() || value.Any(char.IsControl) || !NuGetVersion.TryParse(value, out _))
            throw new ArgumentException("WinAppSDK must be latest, from-winui (follow WinUI SDK dependencies), match (follow WinAppRuntime), base, or a WinAppSDK version.");
        return value;
    }

    public static async Task<string> ResolveAsync(
        string? value, Func<Task<IReadOnlyList<string>>> getVersions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(getVersions);
        string sdk = Normalize(value);
        ct.ThrowIfCancellationRequested();
        if (sdk is "match" or "base" or "from-winui" || sdk.Count(c => c == '.') >= 2) return sdk;
        // The host may share its lookup task; cancel this wait without cancelling
        // that lookup for other consumers.
        IReadOnlyList<string> versions = await getVersions().WaitAsync(ct).ConfigureAwait(false);
        if (sdk == "latest")
            return versions.FirstOrDefault()
                ?? throw new InvalidOperationException("No WinAppSDK versions are available. Pin a WinAppSDK version or check the package sources.");
        return VersionResolver.Resolve(sdk, versions);
    }
}

/// <summary>Verified provisioning metadata, not a claim based on the requested version.</summary>
public sealed class RunnerPairInfo
{
    public string Key { get; set; } = "";
    public string Sdk { get; set; } = "match";
    public string ApiLabel { get; set; } = "";
    public string NativeLabel { get; set; } = "";
    public string? NativeWasdkVersion { get; set; }
    public string? SdkWinUiToken { get; set; }
    public string? NativeWinUiToken { get; set; }
    /// <summary>The requested native WinUI mode, separate from its resolved package source.</summary>
    public string? NativeWinUiSelection { get; set; }
    public string? SdkWinAppSdkVersion { get; set; }
    public string? SdkWinUiVersion { get; set; }
    /// <summary>The Microsoft.WindowsAppSDK metapackage resolved for the native graph.</summary>
    public string? NativeWinAppRuntimeVersion { get; set; }
    public string? NativeWinUiVersion { get; set; }
    public string RuntimeIdentifier { get; set; } = "";
    public string TargetFramework { get; set; } = "";
    public string WinUiAssemblyIdentity { get; set; } = "";
    public string WinUiFileVersion { get; set; } = "";
    public string WinUiSha256 { get; set; } = "";

    public string Describe() => $"API: {ApiLabel}; native: {NativeLabel}; {RuntimeIdentifier}";
}
