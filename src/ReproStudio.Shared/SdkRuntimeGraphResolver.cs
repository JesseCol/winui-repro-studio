using NuGet.Versioning;

namespace ReproStudio.Shared;

internal sealed record SdkRuntimeGraphs(
    string? RuntimeVersion, WinUiOverride? RuntimeWinUi,
    IReadOnlyList<SdkPackage> Native, IReadOnlyList<SdkPackage> Sdk);

/// <summary>Resolves directed SDK/native choices without changing either graph's roots implicitly.</summary>
internal static class SdkRuntimeGraphResolver
{
    private const string Meta = "Microsoft.WindowsAppSDK";
    private const string WinUi = Meta + ".WinUI";

    internal static async Task<SdkRuntimeGraphs> ResolveAsync(
        string sdk, string? runtime, string runtimeWinUiMode,
        WinUiOverride? runtimeWinUi, WinUiOverride? sdkWinUi,
        Func<string?, WinUiOverride?, SdkPackage?, bool, Task<IReadOnlyList<SdkPackage>>> resolve,
        Func<Task<string>> latest, Func<string, string?> bundledVersion)
    {
        RunnerProvisioner.ValidateSdkOverride(sdk, sdkWinUi);
        runtime = RuntimeSelection.NormalizeWinAppRuntime(runtime);
        SdkRuntimeSelection.ValidateRuntimeChoice(runtime, RuntimeSelection.NormalizeWinUiRuntime(runtimeWinUiMode));
        IReadOnlyList<SdkPackage>? dependencyRuntime = null;
        if (runtime == "from-winui")
        {
            if (runtimeWinUi is null)
                throw new ArgumentException("WinAppRuntime from-winui requires a full WinUI Runtime package with dependency metadata.");
            dependencyRuntime = await resolve(null, runtimeWinUi, null, true).ConfigureAwait(false);
            _ = RequireWinUiRoot(dependencyRuntime);
        }
        IReadOnlyList<SdkPackage> nativeGraph;
        IReadOnlyList<SdkPackage> sdkGraph;
        if (sdk == "match")
        {
            // The legacy runtime-first choice needs a concrete anchor, not a
            // match -> match dependency cycle. A supplied component keeps its
            // original dependency-driven behavior.
            string? anchor = dependencyRuntime is not null ? Version(dependencyRuntime, Meta) : runtime == "match"
                ? runtimeWinUi is null ? await latest().ConfigureAwait(false) : null
                : runtime == "latest" ? await latest().ConfigureAwait(false) : runtime;
            nativeGraph = dependencyRuntime ?? await resolve(anchor, runtimeWinUi, null, false).ConfigureAwait(false);
            sdkGraph = await RunnerProvisioner.SelectSdkGraphAsync(sdk, anchor, sdkWinUi, nativeGraph,
                (version, winui) => resolve(version, winui, null, winui is not null)).ConfigureAwait(false);
            if (runtimeWinUiMode == "match" && sdkWinUi is not null)
            {
                SdkPackage root = RequireWinUiRoot(sdkGraph);
                nativeGraph = await resolve(anchor ?? Version(nativeGraph, Meta), null, root, false).ConfigureAwait(false);
                runtimeWinUi = sdkWinUi;
            }
            return new(anchor, runtimeWinUi, nativeGraph, sdkGraph);
        }

        if (sdk == "latest") sdk = await latest().ConfigureAwait(false);
        sdkGraph = sdk == "base" ? []
            : await resolve(sdk == "from-winui" ? null : sdk, sdkWinUi, null, sdkWinUi is not null).ConfigureAwait(false);
        if (dependencyRuntime is not null)
            return new(Version(dependencyRuntime, Meta), runtimeWinUi, dependencyRuntime, sdkGraph);
        string? sdkVersion = sdk == "base" ? bundledVersion(Meta) : Version(sdkGraph, Meta);
        if (sdk == "from-winui" && runtime == "match"
            && (runtimeWinUiMode == "match" || (runtimeWinUiMode == "runtime" && sdkVersion is null)))
        {
            // A component package need not depend on the metapackage. Its complete
            // dependency graph is still a coherent SDK/native pair, not "latest".
            _ = RequireWinUiRoot(sdkGraph);
            return new(sdkVersion, sdkWinUi, sdkGraph, sdkGraph);
        }
        if (runtime == "match")
            runtime = sdkVersion ?? throw new InvalidOperationException(
                sdk == "from-winui"
                    ? "The WinUI SDK dependencies do not identify a WinAppSDK metapackage. Choose --winapp-runtime from-winui to follow the WinUI Runtime package's dependencies, an explicit WinAppRuntime version, or keep the runtimes matching the SDKs."
                    : "Cannot match WinAppRuntime: the selected SDK has no known Microsoft.WindowsAppSDK metapackage identity.");
        else if (runtime == "latest")
            runtime = await latest().ConfigureAwait(false);

        SdkPackage? matchedRoot = null;
        if (runtimeWinUiMode == "match")
        {
            if (sdk == "base")
            {
                string? component = bundledVersion(WinUi);
                if (sdkVersion is null)
                    throw new InvalidOperationException("Cannot match WinUI Runtime: bundled SDK package metadata is unknown.");
                if (component is not null) runtimeWinUi = WinUiOverride.ForVersion(component);
                else RequireMonolithicMatch(sdkVersion, runtime);
            }
            else
            {
                matchedRoot = sdkGraph.SingleOrDefault(p => p.Id.Equals(WinUi, StringComparison.OrdinalIgnoreCase));
                if (matchedRoot is null)
                {
                    if (sdkGraph.Any(p => p.Id.StartsWith(Meta + ".", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("Cannot match WinUI Runtime: the split SDK graph has no WinUI component identity.");
                    if (sdkVersion is null)
                        throw new InvalidOperationException("Cannot match WinUI Runtime: selected SDK WinUI identity is unknown.");
                    RequireMonolithicMatch(sdkVersion, runtime);
                }
                else runtimeWinUi = sdkWinUi;
            }
        }
        nativeGraph = await resolve(runtime, runtimeWinUi, matchedRoot, false).ConfigureAwait(false);
        return new(runtime, runtimeWinUi, nativeGraph, sdkGraph);
    }

    private static SdkPackage RequireWinUiRoot(IReadOnlyList<SdkPackage> graph) =>
        graph.SingleOrDefault(p => p.Id.Equals(WinUi, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Cannot match WinUI Runtime: the selected SDK override has no WinUI package root.");

    private static string? Version(IEnumerable<SdkPackage> graph, string id) =>
        graph.SingleOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Version.ToNormalizedString();

    private static void RequireMonolithicMatch(string sdk, string runtime)
    {
        if (NuGetVersion.Parse(sdk) != NuGetVersion.Parse(runtime))
            throw new InvalidOperationException("Matching WinUI from a monolithic SDK to a different WinAppRuntime is unsupported. "
                + "Match WinAppRuntime too, select a separate WinUI package, or choose WinUI Runtime 'runtime'.");
    }
}
