using NuGet.Protocol.Core.Types;
using ReproStudio.Shared;

namespace ReproStudio_Cli;

internal static class WasdkVersionList
{
    public static bool IsExpectedFailure(Exception exception) =>
        exception is HttpRequestException or IOException or UnauthorizedAccessException
            or InvalidOperationException or OperationCanceledException or NuGetProtocolException;

    public static void Print(
        IReadOnlyList<string> versions,
        string cacheRoot,
        bool includePrerelease,
        string? currentVersion = null)
    {
        string provisionedRoot = Path.Combine(cacheRoot, "versions");
        HashSet<string> provisioned = Directory.Exists(provisionedRoot)
            ? Directory.GetDirectories(provisionedRoot)
                .Select(d => RunnerPairManifest.Read(d)?.Pair)
                .Select(pair => pair?.NativeWinAppRuntimeVersion ?? pair?.NativeWasdkVersion)
                .OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];

        Log.Step("WinAppRuntime versions" + (includePrerelease ? " (including prerelease)" : string.Empty));
        if (versions.Count == 0)
        {
            Log.Warn("No WinAppRuntime versions were returned by the configured NuGet feeds.");
            return;
        }

        foreach (string version in versions)
        {
            string? note = string.Equals(version, currentVersion, StringComparison.OrdinalIgnoreCase)
                ? "current"
                : provisioned.Contains(version) ? "on disk" : null;
            Log.Field(string.Empty, version, note);
        }

        Log.Blank();
        Log.Detail(versions.Count + " versions. Set '// winapp-runtime: 2.2' in your repro for the newest 2.2, "
            + "or copy an exact version from this list.");
    }
}
