using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Versioning;

namespace ReproStudio.Shared;

public sealed class ProvisionProgress
{
    public required string Message { get; init; }
}

/// <summary>Assembles a portable API/native pair from prebuilt package assets, without a target SDK.</summary>
public sealed class RunnerProvisioner : IDisposable
{
    private const string MetapackageId = "Microsoft.WindowsAppSDK";
    private const string WinUiComponentId = MetapackageId + ".WinUI";
    private readonly NuGetFeed _feed;
    private readonly string _nupkgCache;
    private readonly string _versionsRoot;
    private readonly string _localCache;
    private readonly SemaphoreSlim _provisionGate = new(1, 1);

    public RunnerProvisioner(string cacheRoot, string? settingsRoot = null)
    {
        _feed = new NuGetFeed(settingsRoot);
        _nupkgCache = Path.Combine(cacheRoot, "nupkgs");
        _versionsRoot = Path.Combine(cacheRoot, "versions");
        _localCache = Path.Combine(cacheRoot, "local-winui");
    }

    public IReadOnlyList<string> Sources => _feed.Sources;
    public void Dispose() { _feed.Dispose(); _provisionGate.Dispose(); }
    public Task<IReadOnlyList<string>> ListWasdkVersionsAsync(bool includePrerelease = false, CancellationToken ct = default) =>
        ListPackageVersionsAsync(MetapackageId, includePrerelease, ct);
    public Task<IReadOnlyList<string>> ListWinUiVersionsAsync(bool includePrerelease = false, CancellationToken ct = default) =>
        ListPackageVersionsAsync(WinUiComponentId, includePrerelease, ct);
    public Task<IReadOnlyList<PackageVersionInfo>> ListWasdkVersionMetadataAsync(
        bool includePrerelease = false, CancellationToken ct = default, Action<string>? reportDateWarning = null) =>
        _feed.ListVersionMetadataAsync(MetapackageId, includePrerelease, ct, reportDateWarning);
    public Task<IReadOnlyList<PackageVersionInfo>> ListWinUiVersionMetadataAsync(
        bool includePrerelease = false, CancellationToken ct = default, Action<string>? reportDateWarning = null) =>
        _feed.ListVersionMetadataAsync(WinUiComponentId, includePrerelease, ct, reportDateWarning);
    private async Task<IReadOnlyList<string>> ListPackageVersionsAsync(string id, bool prerelease, CancellationToken ct) =>
        (await _feed.ListVersionsAsync(id, prerelease, ct).ConfigureAwait(false)).Select(v => v.ToNormalizedString()).ToArray();

    public string GetVersionFolder(string version) => Path.Combine(_versionsRoot, version);
    public void ClearProvisionedRunners()
    {
        DeleteWithRetry(_versionsRoot);
        DeleteWithRetry(_localCache);
    }

    /// <summary>Prepares a coherent SDK/native pair. A supplied selection supersedes the legacy choice arguments.</summary>
    public async Task<string> EnsureRunnerAsync(
        string? version, string baseRunnerDir, WinUiOverride? winui = null,
        RunnerPayload? payload = null, IProgress<ProvisionProgress>? progress = null,
        CancellationToken ct = default, string? sdk = null, WinUiOverride? sdkWinui = null,
        SdkRuntimeSelection? selection = null, bool includePrerelease = false)
    {
        bool hasSelection = selection is not null;
        selection = (selection ?? new SdkRuntimeSelection
        {
            // Preserve the legacy API's runtime-first default. The CLI always
            // supplies the new SDK-first selection, including its latest token.
            WinAppSdk = sdk is null ? "match" : SdkSelection.Normalize(sdk),
            WinAppRuntime = version,
            WinUiSdk = OverrideToken(sdkWinui),
            WinUiRuntime = OverrideToken(winui),
        }).Normalize();
        sdk = selection.WinAppSdk;
        version = selection.WinAppRuntime;
        string runtimeWinUiMode = selection.WinUiRuntime!;
        if (hasSelection)
        {
            winui = ChoiceOverride(selection.WinUiRuntime);
            sdkWinui = ChoiceOverride(selection.WinUiSdk);
        }
        else
        {
            winui ??= ChoiceOverride(selection.WinUiRuntime);
            sdkWinui ??= ChoiceOverride(selection.WinUiSdk);
        }
        ValidateSdkOverride(sdk, sdkWinui);
        Task<IReadOnlyList<string>>? versions = null;
        Task<IReadOnlyList<string>> GetVersions() => versions ??= ListWasdkVersionsAsync(includePrerelease, ct);
        Task<string> Latest() => SdkSelection.ResolveAsync("latest", GetVersions, ct);
        sdk = await SdkSelection.ResolveAsync(sdk, GetVersions, ct).ConfigureAwait(false);
        if (version == "latest" || (sdk == "match" && version == "match" && winui is null))
            version = await Latest().ConfigureAwait(false);
        if (version is not ("match" or "latest" or "from-winui") && version!.Count(c => c == '.') < 2)
            version = VersionResolver.Resolve(version!, await GetVersions().ConfigureAwait(false));
        Task<IReadOnlyList<string>>? winUiVersions = null;
        async Task<WinUiOverride?> ResolveWinUiVersion(WinUiOverride? choice)
        {
            if (choice?.NuGetVersion is not { } token || token.Count(c => c == '.') >= 2) return choice;
            winUiVersions ??= ListWinUiVersionsAsync(includePrerelease, ct);
            return WinUiOverride.ForVersion(VersionResolver.Resolve(token, await winUiVersions.ConfigureAwait(false)));
        }
        winui = await ResolveWinUiVersion(winui).ConfigureAwait(false);
        sdkWinui = await ResolveWinUiVersion(sdkWinui).ConfigureAwait(false);
        await _provisionGate.WaitAsync(ct).ConfigureAwait(false);
        string? staging = null;
        try
        {
            var target = RunnerAssetTarget.Read(baseRunnerDir);
            if (sdkWinui?.LocalNupkgPath is { } sdkLocal)
                RequireSdkWinUiMetadata(ExtractLocalNupkg(sdkLocal));
            bool hasWinUiMetadata = winui?.LocalNupkgPath is null
                || Directory.EnumerateFiles(ExtractLocalNupkg(winui.LocalNupkgPath), "*.nuspec").Any();
            ValidateNativeMetadata(version == "match" && sdk == "match" ? null : version, sdk, sdkWinui, hasWinUiMetadata);
            // Only on provisioning/reselection, not UI polling or ordinary C# saves.
            // Hash actual content, including host support and resources, not timestamps.
            string baseIdentity = RunnerPairManifest.ContentIdentity(RunnerPairManifest.Inventory(baseRunnerDir));
            string payloadIdentity = payload is null ? "" : RunnerPairManifest.ContentIdentity(
                payload.RelativePaths.ToDictionary(p => p, p => RunnerPairManifest.HashFile(Path.Combine(payload.Directory, p))));
            string selectionKey = RunnerPairManifest.SelectionIdentity(version, winui, sdk, sdkWinui, baseIdentity, payloadIdentity, target, runtimeWinUiMode);
            string prefix = "pair-v" + RunnerPairManifest.CurrentSchema + "-" + selectionKey[..24] + "-";
            Directory.CreateDirectory(_versionsRoot);
            foreach (string directory in Directory.EnumerateDirectories(_versionsRoot, prefix + "*")
                .Where(d => !Path.GetFileName(d).Contains(".staging", StringComparison.Ordinal)))
            {
                RunnerPairManifest? cached = RunnerPairManifest.Read(directory);
                if (cached?.SelectionKey == selectionKey && cached.BaseIdentity == baseIdentity && cached.IsValid(directory))
                {
                    bool includedFromComponentSdk = sdk == "from-winui" && version == "match"
                        && runtimeWinUiMode == "runtime" && cached.Pair.SdkWinAppSdkVersion is null;
                    RefreshCachedPairSources(cached, directory,
                        runtimeWinUiMode == "match" || includedFromComponentSdk ? sdkWinui : winui, sdkWinui, runtimeWinUiMode);
                    Report(progress, "Verified cached " + cached.Pair.Describe());
                    return Path.Combine(directory, "ReproStudio.Runner.exe");
                }
            }
            Report(progress, $"Resolving WinAppSDK {sdk}; WinUI SDK {OverrideToken(sdkWinui) ?? "default"}; "
                + $"WinAppRuntime {version ?? "component graph"}; WinUI Runtime {OverrideToken(winui) ?? runtimeWinUiMode}; {target.Framework}/{target.Rid}...");
            var resolver = new SdkPackageGraph(_feed, target, EnsurePackageAsync);
            SdkRuntimeGraphs graphs = await SdkRuntimeGraphResolver.ResolveAsync(
                sdk, version, runtimeWinUiMode, hasWinUiMetadata ? winui : null, sdkWinui,
                (selectedVersion, selectedWinUi, root, validate) => resolver.ResolveAsync(
                    selectedVersion, selectedWinUi, w => ExtractLocalNupkg(w.LocalNupkgPath!), ct, validate, root),
                Latest, id => SdkPayload.BundledPackageVersion(baseRunnerDir, id)).ConfigureAwait(false);
            IReadOnlyList<SdkPackage> nativeGraph = graphs.Native;
            IReadOnlyList<SdkPackage> sdkGraph = graphs.Sdk;
            var nativeAssets = nativeGraph.SelectMany(p => SdkPackageGraph.Assets(p, target, includeManaged: false)).ToList();
            var sdkAssets = sdkGraph.SelectMany(p => SdkPackageGraph.Assets(p, target, includeNative: false)).ToArray();
            RequireNativeWinUiAssets(nativeGraph, nativeAssets);
            staging = Path.Combine(_versionsRoot, prefix + Guid.NewGuid().ToString("N") + ".staging");
            CopyDirectory(baseRunnerDir, staging);
            // Only the old monolithic metapackage needs framework extraction.
            // Split Runtime packages also contain deployment MSIXs; those are not
            // self-contained asset groups and must not overwrite component payloads.
            foreach (var package in nativeGraph.Where(p => p.Id.Equals(MetapackageId, StringComparison.OrdinalIgnoreCase)
                && !p.Dependencies.Any(d => d.Id.StartsWith(MetapackageId + ".", StringComparison.OrdinalIgnoreCase))))
                ExtractFrameworkMsix(package.Directory, staging, target.Rid);
            foreach (var asset in nativeAssets)
                CopyAsset(asset, staging);
            if (!hasWinUiMetadata)
            {
                // The shape-only native payload has no graph; hash every resulting file
                // below and retain the original archive content identity in the pair key.
                string directory = ExtractLocalNupkg(winui!.LocalNupkgPath!);
                foreach (string rid in SdkPackageGraph.RidFallbacks(target.Rid).Reverse())
                    foreach (string root in new[] { "runtimes-framework", "runtimes" })
                    {
                        string source = Path.Combine(directory, root, rid, "native");
                        if (Directory.Exists(source))
                        {
                            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                            {
                                string name = Path.GetFileName(file);
                                if ((name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && ManagedCompatibility.TryIdentity(file, out _))
                                    || name.StartsWith("ReproStudio.Runner.", StringComparison.OrdinalIgnoreCase)
                                    || name.Equals("resources.pri", StringComparison.OrdinalIgnoreCase))
                                    throw new InvalidOperationException("A native-only WinUI package cannot replace managed SDK/Runner assets: " + file);
                            }
                            CopyDirectory(source, staging);
                        }
                    }
            }
            var managed = SdkPayload.ApplyManaged(baseRunnerDir, staging, sdkGraph, sdkAssets, nativeAssets, sdk == "base");
            if (payload is not null)
            {
                foreach (string relative in payload.RelativePaths)
                {
                    string source = Path.Combine(payload.Directory, relative);
                    string name = Path.GetFileName(relative);
                    if ((name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && ManagedCompatibility.TryIdentity(source, out _))
                        || name.StartsWith("ReproStudio.Runner.", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("resources.pri", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("A loose native payload cannot replace managed SDK/Runner assets: " + relative + ". Select managed APIs with --sdk.");
                }
                payload.ApplyTo(staging);
            }
            if (!File.Exists(Path.Combine(staging, "ReproStudio.Runner.pri"))
                || File.Exists(Path.Combine(staging, "resources.pri")))
                throw new InvalidOperationException("Invalid Runner resource indexes: retain ReproStudio.Runner.pri and omit resources.pri.");
            ManagedCompatibility.Validate(staging, managed);
            string winuiPath = Path.Combine(staging, "Microsoft.WinUI.dll");
            var pair = CreatePairInfo(sdk, graphs.RuntimeVersion, graphs.RuntimeWinUi ?? winui, sdkWinui,
                nativeGraph, sdkGraph, baseRunnerDir, target, hasWinUiMetadata);
            pair.NativeWinUiSelection = runtimeWinUiMode;
            if (payload is not null) pair.NativeLabel += " + native payload " + payloadIdentity[..12];
            pair.WinUiAssemblyIdentity = AssemblyName.GetAssemblyName(winuiPath).FullName!;
            pair.WinUiFileVersion = FileVersionInfo.GetVersionInfo(winuiPath).FileVersion ?? "";
            pair.WinUiSha256 = RunnerPairManifest.HashFile(winuiPath);
            var manifest = new RunnerPairManifest
            {
                BaseIdentity = baseIdentity,
                SelectionKey = selectionKey,
                Pair = pair,
                Packages = nativeGraph.Select(p => "native: " + p.Key).Concat(sdkGraph.Select(p => "api: " + p.Key)).ToArray(),
                Assets = nativeAssets.Concat(sdkAssets).Select(a => Path.Combine(a.Package.Directory, a.Path))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(p => p, RunnerPairManifest.HashFile),
                Files = RunnerPairManifest.Inventory(staging),
            };
            // Graph versions, TFM/RID asset choices, resources, support and output deps
            // all contribute. Old native-only entries are never reused or migrated.
            manifest.Pair.Key = RunnerPairManifest.HashText(selectionKey + "\n" + string.Join("\n", manifest.Packages)
                + "\n" + RunnerPairManifest.EffectiveAssetIdentity(nativeAssets, sdkAssets)
                + "\n" + RunnerPairManifest.ContentIdentity(manifest.Files));
            string dest = Path.Combine(_versionsRoot, prefix + manifest.Pair.Key[..24]);
            manifest.Save(staging);
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(dest))
            {
                // Another host may have published and launched this identical pair
                // while we were assembling it. Never delete its verified payload.
                RunnerPairManifest? existing = RunnerPairManifest.Read(dest);
                if (existing?.Pair.Key != manifest.Pair.Key || !existing.IsValid(dest))
                    DeleteWithRetry(dest);
            }
            MoveWithRetry(staging, dest);
            staging = null;
            if (RunnerPairManifest.Read(dest)?.Pair.Key != manifest.Pair.Key)
                throw new InvalidOperationException("A concurrent provision wrote a different SDK/runtime pair. Retry the selection.");
            Report(progress, "Prepared " + manifest.Pair.Describe() + "; managed WinUI " + manifest.Pair.WinUiFileVersion);
            return Path.Combine(dest, "ReproStudio.Runner.exe");
        }
        catch (Exception ex) when (ex is PackagingException or BadImageFormatException)
        {
            throw new InvalidOperationException("Unsupported SDK/package assets: " + ex.Message
                + ". Choose a compatible package or --sdk base.", ex);
        }
        finally
        {
            if (staging is not null && Directory.Exists(staging)) DeleteWithRetry(staging);
            _provisionGate.Release();
        }
    }

    private static WinUiOverride? ChoiceOverride(string? value) => value is null or "match" or "runtime"
        ? null : value.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase)
            ? WinUiOverride.ForLocalPackage(value) : WinUiOverride.ForVersion(value);

    internal static void RequireNativeWinUiAssets(IReadOnlyList<SdkPackage> graph, IReadOnlyList<SdkAsset> assets)
    {
        if (graph.Any(p => p.Id.Equals(WinUiComponentId, StringComparison.OrdinalIgnoreCase))
            && !assets.Any(a => a.Destination.Equals("Microsoft.ui.xaml.dll", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("The selected WinUI Runtime graph has no compatible native Microsoft.ui.xaml.dll. "
                + "A matched WinUI SDK package must include its native implementation; bundled native files will not be substituted.");
    }

    internal static void ValidateSdkOverride(string sdk, WinUiOverride? sdkWinui) =>
        SdkRuntimeSelection.ValidateSdkChoice(sdk, sdkWinui is not null);

    internal static void RequireSdkWinUiMetadata(string directory)
    {
        if (!Directory.EnumerateFiles(directory, "*.nuspec").Any())
            throw new InvalidOperationException("A WinUI SDK override must be a full Microsoft.WindowsAppSDK.WinUI package with nuspec SDK/dependency metadata. Native-only archives are supported only as WinUI Runtime overrides.");
    }

    internal static void ValidateNativeMetadata(string? version, string sdk, WinUiOverride? sdkWinui, bool hasWinUiMetadata)
    {
        if (!hasWinUiMetadata && (version is null or "from-winui" || (sdk == "match" && sdkWinui is null)))
            throw new InvalidOperationException("This WinUI Runtime package has no SDK/dependency metadata. Specify a WinAppRuntime version and either WinAppSDK base, an explicit WinAppSDK version, or a full WinUI SDK override with match.");
    }

    internal static async Task<IReadOnlyList<SdkPackage>> SelectSdkGraphAsync(
        string sdk, string? runtimeVersion, WinUiOverride? sdkWinui, IReadOnlyList<SdkPackage> nativeGraph,
        Func<string?, WinUiOverride?, Task<IReadOnlyList<SdkPackage>>> resolve)
    {
        ValidateSdkOverride(sdk, sdkWinui);
        if (sdk == "base") return [];
        if (sdk == "match" && sdkWinui is null) return nativeGraph;
        string? version = sdk == "match" ? runtimeVersion ?? PackageVersion(nativeGraph, MetapackageId) : sdk;
        if (version is null)
            throw new InvalidOperationException("WinAppSDK match with a WinUI SDK override requires a known WinAppRuntime version. Specify --winapp-runtime or choose an explicit --winappsdk version.");
        return await resolve(version, sdkWinui).ConfigureAwait(false);
    }

    internal static RunnerPairInfo CreatePairInfo(
        string sdk, string? runtimeVersion, WinUiOverride? runtimeWinUi, WinUiOverride? sdkWinui,
        IReadOnlyList<SdkPackage> nativeGraph, IReadOnlyList<SdkPackage> sdkGraph,
        string baseRunnerDir, RunnerAssetTarget target, bool hasRuntimeWinUiMetadata)
    {
        string? sdkVersion = sdk == "base" ? SdkPayload.BundledPackageVersion(baseRunnerDir, MetapackageId)
            : PackageVersion(sdkGraph, MetapackageId);
        string? sdkWinUiVersion = sdk == "base" ? SdkPayload.BundledPackageVersion(baseRunnerDir, WinUiComponentId)
            : PackageVersion(sdkGraph, WinUiComponentId);
        string? nativeVersion = PackageVersion(nativeGraph, MetapackageId);
        // A metadata-free override replaces the stock component's native files.
        // Reporting that stock component's package version would be a false identity.
        string? nativeWinUiVersion = hasRuntimeWinUiMetadata ? PackageVersion(nativeGraph, WinUiComponentId) : null;
        string apiLabel = sdk == "base" ? SdkPayload.BundledLabel(baseRunnerDir)
            : "WinAppSDK " + (sdkVersion ?? (sdk is "match" or "from-winui" ? "component graph" : sdk))
                + (sdk == "match" ? " (match runtime)" : sdk == "from-winui" ? " (from WinUI dependencies)" : "")
                + "; " + WinUiLabel("WinUI SDK", sdkWinUiVersion, sdkWinui, "included");
        string nativeLabel = "WinAppRuntime " + (nativeVersion ?? runtimeVersion ?? "component graph")
            + "; " + WinUiLabel("WinUI Runtime", nativeWinUiVersion, runtimeWinUi,
                hasRuntimeWinUiMetadata ? "included" : "native-only package; version unknown");
        return new()
        {
            Sdk = sdk,
            SdkWinUiToken = OverrideToken(sdkWinui),
            NativeWinUiToken = OverrideToken(runtimeWinUi),
            SdkWinAppSdkVersion = sdkVersion,
            SdkWinUiVersion = sdkWinUiVersion,
            NativeWinAppRuntimeVersion = nativeVersion,
            NativeWinUiVersion = nativeWinUiVersion,
            ApiLabel = apiLabel, NativeLabel = nativeLabel, NativeWasdkVersion = runtimeVersion,
            RuntimeIdentifier = target.Rid, TargetFramework = target.Framework,
        };
    }

    private static string? PackageVersion(IEnumerable<SdkPackage> graph, string id) =>
        graph.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Version.ToNormalizedString();

    private static string? OverrideToken(WinUiOverride? winui) => winui?.LocalNupkgPath ?? winui?.NuGetVersion;

    internal static void RefreshCachedPairSources(
        RunnerPairManifest manifest, string directory, WinUiOverride? runtimeWinUi, WinUiOverride? sdkWinui,
        string? runtimeWinUiMode = null)
    {
        RunnerPairInfo pair = manifest.Pair;
        string apiLabel = sdkWinui?.LocalNupkgPath is { } sdkLocal
            ? RefreshLocalSourceLabel(pair.ApiLabel, pair.SdkWinUiToken, sdkLocal) : pair.ApiLabel;
        string nativeLabel = runtimeWinUi?.LocalNupkgPath is { } runtimeLocal
            ? RefreshLocalSourceLabel(pair.NativeLabel,
                runtimeWinUiMode == "match" ? pair.SdkWinUiToken : pair.NativeWinUiToken, runtimeLocal) : pair.NativeLabel;
        string? sdkToken = OverrideToken(sdkWinui);
        string? nativeToken = OverrideToken(runtimeWinUi);
        if (pair.SdkWinUiToken == sdkToken && pair.NativeWinUiToken == nativeToken
            && pair.ApiLabel == apiLabel && pair.NativeLabel == nativeLabel
            && (runtimeWinUiMode is null || pair.NativeWinUiSelection == runtimeWinUiMode))
            return;
        // Source locations are metadata, not part of the portable prepared payload.
        pair.SdkWinUiToken = sdkToken;
        pair.NativeWinUiToken = nativeToken;
        if (runtimeWinUiMode is not null) pair.NativeWinUiSelection = runtimeWinUiMode;
        pair.ApiLabel = apiLabel;
        pair.NativeLabel = nativeLabel;
        manifest.Save(directory);
    }

    private static string RefreshLocalSourceLabel(string label, string? oldToken, string local)
    {
        if (oldToken is null) return label;
        string source = " (" + Path.GetFileName(oldToken) + ")";
        int index = label.LastIndexOf(source, StringComparison.Ordinal);
        if (index < 0) return label;
        string suffix = label[(index + source.Length)..];
        if (suffix.Length > 0 && !suffix.StartsWith(" + native payload ", StringComparison.Ordinal))
            return label;
        return label[..index] + " (" + Path.GetFileName(local) + ")" + suffix;
    }

    private static string WinUiLabel(string label, string? version, WinUiOverride? winui, string fallback)
    {
        string source = winui?.LocalNupkgPath is { } local ? " (" + Path.GetFileName(local) + ")" : "";
        return label + " " + (version ?? fallback) + source;
    }

    private static void CopyAsset(SdkAsset asset, string dest)
    {
        string target = Path.Combine(dest, asset.Destination);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(Path.Combine(asset.Package.Directory, asset.Path), target, overwrite: true);
    }

    private string ExtractLocalNupkg(string path)
    {
        string directory = Path.Combine(_localCache, RunnerPairManifest.HashFile(path));
        if (Directory.Exists(directory)) return directory;
        Directory.CreateDirectory(_localCache);
        string temp = directory + ".tmp-" + Guid.NewGuid().ToString("N");
        try { ZipFile.ExtractToDirectory(path, temp); MoveWithRetry(temp, directory); }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); }
        return directory;
    }

    private async Task<string> EnsurePackageAsync(string id, NuGetVersion version, CancellationToken ct)
    {
        string directory = Path.Combine(_nupkgCache, id.ToLowerInvariant(), version.ToNormalizedString());
        if (Directory.Exists(directory)) return directory;
        Directory.CreateDirectory(Path.GetDirectoryName(directory)!);
        string temp = directory + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using var buffer = new MemoryStream();
            if (!await _feed.TryDownloadAsync(id, version, buffer, ct).ConfigureAwait(false))
                throw new InvalidOperationException($"{id} {version} was not found on any package source. Tried: {string.Join(", ", Sources)}. Check the repro's nuget.config.");
            buffer.Position = 0;
            using (var archive = new ZipArchive(buffer, ZipArchiveMode.Read)) archive.ExtractToDirectory(temp);
            MoveWithRetry(temp, directory);
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); }
        return directory;
    }

    private static void ExtractFrameworkMsix(string package, string dest, string rid)
    {
        string directory = Path.Combine(package, "tools", "MSIX", "win10-" + rid[4..]);
        if (!Directory.Exists(directory))
            throw new InvalidOperationException("The monolithic WinAppRuntime package has no framework MSIX for " + rid + ": " + package);
        string? framework = Directory.EnumerateFiles(directory, "*.msix").FirstOrDefault(p =>
            !p.Contains(".DDLM.", StringComparison.OrdinalIgnoreCase)
            && !p.Contains(".Main.", StringComparison.OrdinalIgnoreCase)
            && !p.Contains(".Singleton.", StringComparison.OrdinalIgnoreCase));
        if (framework is null) throw new InvalidOperationException("No framework MSIX for " + rid + " in " + package);
        using var archive = ZipFile.OpenRead(framework);
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.FullName.StartsWith("AppxMetadata/", StringComparison.OrdinalIgnoreCase)
                || entry.FullName is "AppxManifest.xml" or "AppxBlockMap.xml" or "AppxSignature.p7x" or "[Content_Types].xml"
                // The framework's package index must not shadow the app's PRI.
                || entry.FullName.Equals("resources.pri", StringComparison.OrdinalIgnoreCase))
                continue;
            string target = Path.GetFullPath(Path.Combine(dest, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(Path.GetFullPath(dest) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unsafe framework MSIX entry: " + entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static void CopyDirectory(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (string file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), overwrite: true);
        foreach (string directory in Directory.EnumerateDirectories(source))
            CopyDirectory(directory, Path.Combine(dest, Path.GetFileName(directory)));
    }

    private static void DeleteWithRetry(string directory)
    {
        if (!Directory.Exists(directory)) return;
        for (int attempt = 1; ; attempt++)
        {
            try { Directory.Delete(directory, recursive: true); return; }
            catch (IOException) when (attempt < 10) { Thread.Sleep(200); }
            catch (UnauthorizedAccessException) when (attempt < 10) { Thread.Sleep(200); }
        }
    }

    private static void MoveWithRetry(string source, string dest)
    {
        for (int attempt = 1; ; attempt++)
        {
            if (Directory.Exists(dest)) { Directory.Delete(source, recursive: true); return; }
            try { Directory.Move(source, dest); return; }
            catch (IOException) when (attempt < 10) { Thread.Sleep(200); }
            catch (UnauthorizedAccessException) when (attempt < 10) { Thread.Sleep(200); }
        }
    }
    private static void Report(IProgress<ProvisionProgress>? progress, string message) =>
        progress?.Report(new ProvisionProgress { Message = message });
}
