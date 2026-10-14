using System.IO.Compression;
using System.Text.Json;
using NuGet.Packaging.Core;
using NuGet.Versioning;
using ReproStudio.Shared;

namespace ReproStudio.Tests;

internal static class SdkRuntimeGraphChecks
{
    public static async Task RunAsync(string folder, Action<bool, string> assert)
    {
        const string meta = "Microsoft.WindowsAppSDK";
        const string winui = meta + ".WinUI";
        const string foundation = meta + ".Foundation";
        var target = new RunnerAssetTarget("net10.0-windows10.0.26100.0", "win-x64");
        string root = Path.Combine(folder, "sdk-runtime-graphs");
        Directory.CreateDirectory(root);
        var packages = new[]
        {
            Package(meta, "2.2.0", Dependency(winui, "[2.2.0,3.0.0)"), Dependency(foundation, "[2.0.0,3.0.0)")),
            Package(meta, "2.4.0", Dependency(winui, "[2.4.0,3.0.0)"), Dependency(foundation, "[4.0.0,5.0.0)")),
            Package(winui, "2.2.0", Dependency(foundation, "[2.0.0,3.0.0)")),
            Package(winui, "2.3.0", Dependency(foundation, "[2.1.0,3.0.0)")),
            Package(winui, "2.4.0", Dependency(foundation, "[4.0.0,5.0.0)")),
            Package(winui, "2.5.0", Dependency(foundation, "[4.1.0,5.0.0)")),
            Package(winui, "2.7.0", Dependency(meta, "[2.2.0]"), Dependency(foundation, "[2.1.0,3.0.0)")),
            Package(winui, "2.9.0", Dependency(foundation, "[3.0.0,4.0.0)")),
            Package(winui, "3.1.0", Dependency(meta, "[2.4.0]")),
            Package(winui, "3.2.0", Dependency(foundation, "[2.1.0,3.0.0)")),
            Package(foundation, "2.0.0"), Package(foundation, "2.1.0"),
            Package(foundation, "3.0.0"), Package(foundation, "4.0.0"), Package(foundation, "4.1.0"),
        }.ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var package in packages.Values.Where(p => p.Id == winui))
        {
            string lib = Path.Combine(package.Directory, "lib", "net10.0");
            string native = Path.Combine(package.Directory, "runtimes", "win-x64", "native");
            Directory.CreateDirectory(lib);
            Directory.CreateDirectory(native);
            File.Copy(typeof(Snippet).Assembly.Location, Path.Combine(lib, "Microsoft.WinUI.dll"));
            File.WriteAllText(Path.Combine(native, "Microsoft.ui.xaml.dll"), package.Key);
        }

        IReadOnlyList<SdkPackage> nativeGraph = await Resolve("2.2.0", null);
        int lookups = 0;
        async Task<IReadOnlyList<SdkPackage>> Select(string? sdkVersion, WinUiOverride? sdkWinui)
        {
            lookups++;
            return await Resolve(sdkVersion, sdkWinui, validateWinUiOverride: sdkWinui is not null);
        }
        var matching = await RunnerProvisioner.SelectSdkGraphAsync("match", "2.2.0", null, nativeGraph, Select);
        assert(ReferenceEquals(matching, nativeGraph) && lookups == 0,
            "default match preserves the complete native graph as the managed graph");
        var bundled = await RunnerProvisioner.SelectSdkGraphAsync("base", "2.2.0", null, nativeGraph, Select);
        assert(bundled.Count == 0 && lookups == 0, "base retains bundled APIs without resolving another graph");
        await Reject<ArgumentException>(() => RunnerProvisioner.SelectSdkGraphAsync(
            "base", "2.2.0", WinUiOverride.ForVersion("2.3.0"), nativeGraph, Select),
            "base rejects a WinUI SDK override before resolving any graph");
        assert(lookups == 0, "base rejection does not download SDK packages");

        var sdkChoice = WinUiOverride.ForVersion("2.3.0");
        var sdkGraph = await RunnerProvisioner.SelectSdkGraphAsync("match", "2.2.0", sdkChoice, nativeGraph, Select);
        assert(Version(sdkGraph, meta) == "2.2.0" && Version(sdkGraph, winui) == "2.3.0"
            && Version(sdkGraph, foundation) == "2.1.0",
            "match plus WinUI SDK resolves a coherent closure from the matched WinAppRuntime and SDK override");
        assert(Version(nativeGraph, winui) == "2.2.0" && Version(nativeGraph, foundation) == "2.0.0",
            "resolving an independent SDK never changes the native graph");
        var explicitGraph = await RunnerProvisioner.SelectSdkGraphAsync(
            "2.4.0", "2.2.0", WinUiOverride.ForVersion("2.5.0"), nativeGraph, Select);
        assert(Version(explicitGraph, meta) == "2.4.0" && Version(explicitGraph, winui) == "2.5.0"
            && Version(explicitGraph, foundation) == "4.1.0", "explicit WinAppSDK uses only its own WinUI SDK override");
        var explicitDefault = await RunnerProvisioner.SelectSdkGraphAsync("2.4.0", "2.2.0", null, nativeGraph, Select);
        assert(Version(explicitDefault, winui) == "2.4.0", "explicit WinAppSDK without an override retains its own WinUI");
        await Reject<InvalidOperationException>(() => RunnerProvisioner.SelectSdkGraphAsync(
            "match", "2.2.0", WinUiOverride.ForVersion("2.9.0"), nativeGraph, Select),
            "WinUI SDK dependency bounds incompatible with the matched WinAppSDK fail");
        await Reject<InvalidOperationException>(() => RunnerProvisioner.SelectSdkGraphAsync(
            "match", "2.2.0", WinUiOverride.ForVersion("3.2.0"), nativeGraph, Select),
            "WinUI SDK outside the metapackage's own WinUI dependency bounds fails even with compatible support dependencies");
        var nativeOverrideGraph = await Resolve("2.2.0", WinUiOverride.ForVersion("3.2.0"));
        assert(Version(nativeOverrideGraph, winui) == "3.2.0",
            "native WinUI overrides retain their existing metapackage replacement behavior");
        var runtimeMatched = await RunnerProvisioner.SelectSdkGraphAsync("match", "2.2.0", null, nativeOverrideGraph, Select);
        assert(ReferenceEquals(runtimeMatched, nativeOverrideGraph), "match without WinUI SDK override still follows the runtime WinUI override");
        var independentMatched = await RunnerProvisioner.SelectSdkGraphAsync("match", "2.2.0", sdkChoice, nativeOverrideGraph, Select);
        assert(Version(independentMatched, winui) == "2.3.0", "match plus WinUI SDK never substitutes the runtime WinUI override");
        await Reject<InvalidOperationException>(() => Resolve("2.2.0", WinUiOverride.ForVersion("3.1.0"), validateWinUiOverride: true),
            "a component cannot silently ignore a conflicting metapackage dependency on an explicit root");

        var componentGraph = await Resolve(null, WinUiOverride.ForVersion("2.7.0"));
        var inferredSdk = await RunnerProvisioner.SelectSdkGraphAsync("match", null, sdkChoice, componentGraph, Select);
        assert(Version(inferredSdk, meta) == "2.2.0" && Version(inferredSdk, winui) == "2.3.0",
            "match uses a WinAppRuntime metapackage resolved transitively when no runtime version was requested");
        await Reject<InvalidOperationException>(() => RunnerProvisioner.SelectSdkGraphAsync(
            "match", null, sdkChoice, [packages[winui + "/2.2.0"]], Select),
            "match plus WinUI SDK without a known WinAppRuntime does not invent a base graph");

        foreach (string sdk in new[] { "base", "2.4.0" })
            RunnerProvisioner.ValidateNativeMetadata("2.2.0", sdk, null, hasWinUiMetadata: false);
        RunnerProvisioner.ValidateNativeMetadata("2.2.0", "match", sdkChoice, hasWinUiMetadata: false);
        assert(true, "shape-only native archives remain allowed with an explicit runtime and coherent SDK choices");
        await Reject<InvalidOperationException>(() =>
        {
            RunnerProvisioner.ValidateNativeMetadata("2.2.0", "match", null, hasWinUiMetadata: false);
            return Task.CompletedTask;
        }, "a shape-only runtime cannot supply matched managed APIs by itself");
        await Reject<InvalidOperationException>(() =>
        {
            RunnerProvisioner.ValidateNativeMetadata(null, "match", sdkChoice, hasWinUiMetadata: false);
            return Task.CompletedTask;
        }, "a shape-only runtime still requires an explicit WinAppRuntime");

        var nativeAssets = nativeGraph.SelectMany(p => SdkPackageGraph.Assets(p, target, includeManaged: false)).ToArray();
        var sdkAssets = sdkGraph.SelectMany(p => SdkPackageGraph.Assets(p, target, includeNative: false)).ToArray();
        assert(nativeAssets.Length == 1 && nativeAssets.All(a => !a.IsManaged && a.Package.Version == NuGetVersion.Parse("2.2.0"))
            && sdkAssets.Length == 1 && sdkAssets.All(a => a.IsManaged && a.Package.Version == NuGetVersion.Parse("2.3.0")),
            "native assets come only from the runtime graph and managed assets only from the SDK graph");

        string baseDirectory = Path.Combine(root, "base");
        Directory.CreateDirectory(baseDirectory);
        File.WriteAllText(Path.Combine(baseDirectory, "ReproStudio.Runner.deps.json"), """
            {"libraries":{"Microsoft.WindowsAppSDK/1.8.0":{},"Microsoft.WindowsAppSDK.WinUI/1.8.1":{}}}
            """);
        var pair = RunnerProvisioner.CreatePairInfo("match", "2.2.0", null, sdkChoice,
            nativeGraph, sdkGraph, baseDirectory, target, hasRuntimeWinUiMetadata: true);
        assert(pair.SdkWinAppSdkVersion == "2.2.0" && pair.SdkWinUiVersion == "2.3.0"
            && pair.NativeWinAppRuntimeVersion == "2.2.0" && pair.NativeWinUiVersion == "2.2.0"
            && pair.SdkWinUiToken == "2.3.0", "pair metadata records all four resolved package choices");
        assert(pair.ApiLabel.Contains("WinAppSDK 2.2.0") && pair.ApiLabel.Contains("WinUI SDK 2.3.0")
            && pair.NativeLabel.Contains("WinAppRuntime 2.2.0") && pair.NativeLabel.Contains("WinUI Runtime 2.2.0")
            && pair.Describe().Contains(pair.ApiLabel), "Describe retains managed/native separation and all four human labels");
        var inferredPair = RunnerProvisioner.CreatePairInfo("match", null, WinUiOverride.ForVersion("2.7.0"), null,
            componentGraph, componentGraph, baseDirectory, target, hasRuntimeWinUiMetadata: true);
        assert(inferredPair.NativeWasdkVersion is null && inferredPair.NativeWinAppRuntimeVersion == "2.2.0"
            && inferredPair.SdkWinAppSdkVersion == "2.2.0" && inferredPair.NativeWinUiVersion == "2.7.0",
            "resolved runtime and SDK metapackage versions are reported even for component-only requests");
        var basePair = RunnerProvisioner.CreatePairInfo("base", "2.2.0", null, null,
            nativeGraph, [], baseDirectory, target, hasRuntimeWinUiMetadata: true);
        assert(basePair.SdkWinAppSdkVersion == "1.8.0" && basePair.SdkWinUiVersion == "1.8.1"
            && basePair.ApiLabel.Contains("WinAppSDK base") && basePair.ApiLabel.Contains("WinUI SDK 1.8.1"),
            "base metadata describes bundled managed packages instead of selected native packages");
        var serialized = JsonSerializer.Deserialize<RunnerPairInfo>(JsonSerializer.Serialize(pair))!;
        assert(serialized.SdkWinUiToken == pair.SdkWinUiToken
            && serialized.SdkWinAppSdkVersion == pair.SdkWinAppSdkVersion
            && serialized.SdkWinUiVersion == pair.SdkWinUiVersion
            && serialized.NativeWinAppRuntimeVersion == pair.NativeWinAppRuntimeVersion
            && serialized.NativeWinUiVersion == pair.NativeWinUiVersion, "all four choices survive pair metadata serialization");

        string privateDirectory = Path.Combine(root, "full-private-sdk");
        Directory.CreateDirectory(privateDirectory);
        File.WriteAllText(Path.Combine(privateDirectory, "WinUI.nuspec"), """
            <package><metadata><id>Microsoft.WindowsAppSDK.WinUI</id><version>9.0.0-private</version>
            <authors>test</authors><description>test</description></metadata></package>
            """);
        File.WriteAllText(Path.Combine(privateDirectory, "notes.txt"), "one");
        string privateLib = Path.Combine(privateDirectory, "lib", "net10.0");
        string privateNative = Path.Combine(privateDirectory, "runtimes", "win-x64", "native");
        Directory.CreateDirectory(privateLib);
        Directory.CreateDirectory(privateNative);
        File.Copy(typeof(Snippet).Assembly.Location, Path.Combine(privateLib, "Microsoft.WinUI.dll"));
        File.WriteAllText(Path.Combine(privateNative, "Microsoft.ui.xaml.dll"), "private SDK native assets must not be selected");
        string archive = Path.Combine(root, "private-sdk.nupkg");
        ZipFile.CreateFromDirectory(privateDirectory, archive);
        var localSdk = WinUiOverride.ForLocalPackage(archive);
        RunnerProvisioner.RequireSdkWinUiMetadata(privateDirectory);
        string configSource = Path.Combine(root, "empty-feed");
        Directory.CreateDirectory(configSource);
        File.WriteAllText(Path.Combine(root, "nuget.config"),
            "<configuration><packageSources><clear/><add key=\"fixture\" value=\""
            + System.Security.SecurityElement.Escape(configSource) + "\"/></packageSources></configuration>");
        using (var feed = new NuGetFeed(root))
        {
            var resolver = new SdkPackageGraph(feed, target, (_, _, _) => throw new Exception("Unexpected fixture download"));
            var privateGraph = await resolver.ResolveAsync(null, localSdk, _ => privateDirectory, default);
            assert(Version(privateGraph, winui) == "9.0.0-private", "full private SDK metadata supplies the real package version");
            var privateAssets = privateGraph.SelectMany(p => SdkPackageGraph.Assets(p, target, includeNative: false)).ToArray();
            assert(privateAssets.Length == 1 && privateAssets.All(a => a.IsManaged),
                "a full private SDK supplies managed projections without its own native runtime files");
            var privatePair = RunnerProvisioner.CreatePairInfo("match", "2.2.0", null, localSdk,
                nativeGraph, privateGraph, baseDirectory, target, hasRuntimeWinUiMetadata: true);
            assert(privatePair.SdkWinUiToken == archive && privatePair.SdkWinUiVersion == "9.0.0-private"
                && privatePair.ApiLabel.Contains("WinUI SDK 9.0.0-private (private-sdk.nupkg)"),
                "a private package filename is a source label, never its resolved version");
            string shapeDirectory = Path.Combine(root, "native-only");
            Directory.CreateDirectory(shapeDirectory);
            File.WriteAllText(Path.Combine(shapeDirectory, "native.bin"), "native only");
            await Reject<InvalidOperationException>(() =>
            {
                RunnerProvisioner.RequireSdkWinUiMetadata(shapeDirectory);
                return Task.CompletedTask;
            }, "a shape-only WinUI SDK archive fails for missing nuspec metadata");
            await Reject<InvalidOperationException>(() => resolver.ResolveAsync(null, localSdk, _ => shapeDirectory, default),
                "the package resolver cannot fall back from metadata-free SDK packages");
            File.WriteAllText(Path.Combine(privateDirectory, "WinUI.nuspec"), """
                <package><metadata><id>Not.WinUI</id><version>9.0.0</version>
                <authors>test</authors><description>test</description></metadata></package>
                """);
            await Reject<InvalidOperationException>(() => resolver.ResolveAsync(null, localSdk, _ => privateDirectory, default),
                "a full SDK override must actually identify the WinUI component");
            File.WriteAllText(Path.Combine(privateDirectory, "WinUI.nuspec"), """
                <package><metadata><id>Microsoft.WindowsAppSDK.WinUI</id><version>9.0.0-private</version>
                <authors>test</authors><description>test</description></metadata></package>
                """);
        }
        using (var provisioner = new RunnerProvisioner(Path.Combine(root, "cache"), root))
            await Reject<ArgumentException>(() => provisioner.EnsureRunnerAsync(
                "2.2.0", Path.Combine(root, "nonexistent-base"), sdk: "base", sdkWinui: sdkChoice),
                "the public provisioning API rejects base plus WinUI SDK before reading base assets");

        var shapePair = RunnerProvisioner.CreatePairInfo("match", "2.2.0", localSdk, sdkChoice,
            nativeGraph, sdkGraph, baseDirectory, target, hasRuntimeWinUiMetadata: false);
        assert(shapePair.NativeWinUiToken == archive && shapePair.NativeWinUiVersion is null
            && shapePair.SdkWinUiVersion == "2.3.0" && shapePair.NativeLabel.Contains("version unknown"),
            "shape-only runtime metadata never reports the underlying stock WinUI version as the override's version");

        string Key(string? runtimeVersion = "2.2.0", WinUiOverride? runtimeWinUi = null, string sdk = "match",
            WinUiOverride? sdkWinui = null, string baseIdentity = "base", string payloadIdentity = "payload",
            RunnerAssetTarget? assetTarget = null) => RunnerPairManifest.SelectionIdentity(
                runtimeVersion, runtimeWinUi, sdk, sdkWinui, baseIdentity, payloadIdentity, assetTarget ?? target);
        string stockKey = Key();
        assert(new[]
        {
            stockKey, Key(runtimeVersion: "2.4.0"), Key(runtimeWinUi: sdkChoice), Key(sdk: "base"),
            Key(sdkWinui: sdkChoice), Key(baseIdentity: "rebuilt-base"), Key(payloadIdentity: "new-payload"),
            Key(assetTarget: target with { Rid = "win-arm64" }),
            Key(assetTarget: target with { Framework = "net8.0-windows10.0.17763.0" }),
        }.Distinct().Count() == 9, "pair selection identity includes all four choices, base, payload, TFM and RID");
        string archiveHash = RunnerPairManifest.HashFile(archive);
        assert(archiveHash.Length == 64, "private archive identity retains the complete SHA256 content hash");
        string privateKey = Key(sdkWinui: localSdk);
        string nativeKey = Key(runtimeWinUi: localSdk);
        string relocated = Path.Combine(root, "relocated");
        Directory.CreateDirectory(relocated);
        string relocatedSdkArchive = Path.Combine(relocated, "moved-sdk.nupkg");
        string relocatedRuntimeArchive = Path.Combine(relocated, "moved-runtime.nupkg");
        File.Copy(archive, relocatedSdkArchive);
        File.Copy(archive, relocatedRuntimeArchive);
        var relocatedSdk = WinUiOverride.ForLocalPackage(relocatedSdkArchive);
        var relocatedRuntime = WinUiOverride.ForLocalPackage(relocatedRuntimeArchive);
        assert(Key(sdkWinui: relocatedSdk) == privateKey,
            "byte-identical SDK archives under a different directory and filename reuse the content-keyed selection");
        assert(Key(runtimeWinUi: relocatedRuntime) == nativeKey,
            "byte-identical runtime archives under a different directory and filename reuse the content-keyed selection");
        assert(Key(runtimeWinUi: localSdk, sdkWinui: localSdk)
            == Key(runtimeWinUi: relocatedRuntime, sdkWinui: relocatedSdk),
            "relocating both local archive choices preserves the combined prepared-pair selection identity");

        string portableOutput = Path.Combine(root, "portable-cached-pair");
        Directory.CreateDirectory(portableOutput);
        File.WriteAllText(Path.Combine(portableOutput, "prepared.bin"), "immutable prepared bytes");
        var portablePair = RunnerProvisioner.CreatePairInfo("match", "2.2.0", localSdk, localSdk,
            nativeGraph, sdkGraph, baseDirectory, target, hasRuntimeWinUiMetadata: true);
        portablePair.Key = "unchanged-prepared-key";
        portablePair.WinUiSha256 = "unchanged-projection-hash";
        const string payloadSuffix = " + native payload 0123456789ab";
        portablePair.NativeLabel += payloadSuffix;
        var portableManifest = new RunnerPairManifest
        {
            SelectionKey = Key(runtimeWinUi: localSdk, sdkWinui: localSdk),
            BaseIdentity = "base",
            Pair = portablePair,
            Files = RunnerPairManifest.Inventory(portableOutput),
        };
        portableManifest.Save(portableOutput);
        string preparedIdentity = RunnerPairManifest.ContentIdentity(portableManifest.Files);
        RunnerProvisioner.RefreshCachedPairSources(portableManifest, portableOutput, relocatedRuntime, relocatedSdk);
        var refreshed = RunnerPairManifest.Read(portableOutput)!;
        assert(refreshed.Pair.SdkWinUiToken == relocatedSdkArchive
            && refreshed.Pair.NativeWinUiToken == relocatedRuntimeArchive
            && refreshed.Pair.ApiLabel.EndsWith(" (moved-sdk.nupkg)", StringComparison.Ordinal)
            && refreshed.Pair.NativeLabel.EndsWith(" (moved-runtime.nupkg)" + payloadSuffix, StringComparison.Ordinal),
            "a relocated cache hit persists current override paths and local source labels before the host reads the manifest");
        assert(refreshed.Pair.Key == "unchanged-prepared-key" && refreshed.Pair.WinUiSha256 == "unchanged-projection-hash"
            && refreshed.SelectionKey == portableManifest.SelectionKey && refreshed.BaseIdentity == "base"
            && refreshed.Pair.SdkWinAppSdkVersion == "2.2.0" && refreshed.Pair.SdkWinUiVersion == "2.3.0"
            && refreshed.Pair.NativeWinAppRuntimeVersion == "2.2.0" && refreshed.Pair.NativeWinUiVersion == "2.2.0"
            && refreshed.IsValid(portableOutput)
            && RunnerPairManifest.ContentIdentity(RunnerPairManifest.Inventory(portableOutput)) == preparedIdentity,
            "cache-hit source refresh preserves pair identity, resolved package metadata, prepared bytes and cache validity");
        string refreshedManifestHash = RunnerPairManifest.HashFile(Path.Combine(portableOutput, RunnerPairManifest.FileName));
        RunnerProvisioner.RefreshCachedPairSources(refreshed, portableOutput, relocatedRuntime, relocatedSdk);
        assert(RunnerPairManifest.HashFile(Path.Combine(portableOutput, RunnerPairManifest.FileName)) == refreshedManifestHash,
            "refreshing already-current source metadata is idempotent");
        var portableBasePair = RunnerProvisioner.CreatePairInfo("base", "2.2.0", localSdk, null,
            nativeGraph, [], baseDirectory, target, hasRuntimeWinUiMetadata: true);
        string baseLabel = portableBasePair.ApiLabel;
        portableBasePair.NativeLabel += payloadSuffix;
        portableBasePair.Key = "unchanged-base-key";
        portableManifest.Pair = portableBasePair;
        portableManifest.Save(portableOutput);
        RunnerProvisioner.RefreshCachedPairSources(portableManifest, portableOutput, relocatedRuntime, null);
        var refreshedBase = RunnerPairManifest.Read(portableOutput)!;
        assert(refreshedBase.Pair.ApiLabel == baseLabel && refreshedBase.Pair.SdkWinUiToken is null
            && refreshedBase.Pair.SdkWinAppSdkVersion == "1.8.0" && refreshedBase.Pair.SdkWinUiVersion == "1.8.1"
            && refreshedBase.Pair.Key == "unchanged-base-key"
            && refreshedBase.Pair.NativeLabel.EndsWith(" (moved-runtime.nupkg)" + payloadSuffix, StringComparison.Ordinal),
            "runtime source refresh preserves bundled base labels and versions and the native payload suffix");
        portableManifest.Pair = shapePair;
        portableManifest.Save(portableOutput);
        RunnerProvisioner.RefreshCachedPairSources(portableManifest, portableOutput, relocatedRuntime, sdkChoice);
        var refreshedShape = RunnerPairManifest.Read(portableOutput)!.Pair;
        assert(refreshedShape.NativeWinUiVersion is null && refreshedShape.NativeLabel.Contains("version unknown")
            && refreshedShape.NativeLabel.EndsWith(" (moved-runtime.nupkg)", StringComparison.Ordinal)
            && refreshedShape.SdkWinUiToken == "2.3.0",
            "relocated native-only source labels preserve unknown runtime version metadata and the independent SDK choice");
        DateTime stamp = File.GetLastWriteTimeUtc(archive);
        File.WriteAllText(Path.Combine(privateDirectory, "notes.txt"), "two");
        File.Delete(archive);
        ZipFile.CreateFromDirectory(privateDirectory, archive);
        File.SetLastWriteTimeUtc(archive, stamp);
        assert(RunnerPairManifest.HashFile(archive) != archiveHash && Key(sdkWinui: localSdk) != privateKey
            && Key(runtimeWinUi: localSdk) != nativeKey,
            "rebuilt SDK/runtime archives invalidate cache even with the old override object, filename and timestamp");

        string assetsIdentity = RunnerPairManifest.EffectiveAssetIdentity(nativeAssets, sdkAssets);
        assert(assetsIdentity != RunnerPairManifest.EffectiveAssetIdentity(sdkAssets, nativeAssets),
            "effective graph identity distinguishes API assets from native assets");
        string nativeAsset = Path.Combine(nativeAssets.Single().Package.Directory, nativeAssets.Single().Path);
        DateTime assetStamp = File.GetLastWriteTimeUtc(nativeAsset);
        File.WriteAllText(nativeAsset, "same package, rebuilt native content");
        File.SetLastWriteTimeUtc(nativeAsset, assetStamp);
        assert(assetsIdentity != RunnerPairManifest.EffectiveAssetIdentity(nativeAssets, sdkAssets),
            "effective graph identity hashes selected asset content, not versions or timestamps");
        string managedIdentity = RunnerPairManifest.EffectiveAssetIdentity(nativeAssets, sdkAssets);
        string managedAsset = Path.Combine(sdkAssets.Single().Package.Directory, sdkAssets.Single().Path);
        DateTime managedStamp = File.GetLastWriteTimeUtc(managedAsset);
        File.WriteAllBytes(managedAsset, [.. File.ReadAllBytes(managedAsset), 0]);
        File.SetLastWriteTimeUtc(managedAsset, managedStamp);
        assert(managedIdentity != RunnerPairManifest.EffectiveAssetIdentity(nativeAssets, sdkAssets),
            "effective graph identity also hashes managed SDK content at the same package version");
        string output = Path.Combine(root, "cached-pair");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "output.bin"), "verified output");
        var manifest = new RunnerPairManifest
        {
            Pair = pair,
            Files = RunnerPairManifest.Inventory(output),
            Assets = new() { [nativeAsset] = RunnerPairManifest.HashFile(nativeAsset) },
        };
        manifest.Save(output);
        var copy = RunnerPairManifest.Read(output)!;
        assert(copy.Schema == RunnerPairManifest.CurrentSchema && copy.IsValid(output)
            && copy.Pair.SdkWinUiToken == "2.3.0" && copy.Pair.NativeWinUiVersion == "2.2.0",
            "new pair schema round-trips verified four-choice metadata");
        File.WriteAllText(nativeAsset, "package content changed after publication");
        assert(!copy.IsValid(output), "source graph asset content changes invalidate an otherwise intact cached output");
        manifest.Assets.Clear();
        manifest.Schema = 2;
        assert(!manifest.IsValid(output), "old pair schemas cannot omit newly resolved SDK/runtime metadata");

        SdkPackage Package(string id, string version, params PackageDependency[] dependencies) =>
            new(id, NuGetVersion.Parse(version), Path.Combine(root, id + "-" + version), dependencies);
        static PackageDependency Dependency(string id, string range) => new(id, VersionRange.Parse(range));
        static string? Version(IEnumerable<SdkPackage> graph, string id) =>
            graph.SingleOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Version.ToNormalizedString();
        Task<SdkPackage> Read(string id, NuGetVersion version) => Task.FromResult(packages[id + "/" + version.ToNormalizedString()]);
        Task<IReadOnlyList<NuGetVersion>> Versions(string id, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<NuGetVersion>>(packages.Values.Where(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Version).ToArray());
        Task<IReadOnlyList<SdkPackage>> Resolve(string? version, WinUiOverride? winuiOverride, bool validateWinUiOverride = false)
        {
            var roots = new Dictionary<string, SdkPackage>(StringComparer.OrdinalIgnoreCase);
            if (version is not null) roots[meta] = packages[meta + "/" + version];
            if (winuiOverride is not null) roots[winui] = packages[winui + "/" + winuiOverride.NuGetVersion];
            return SdkPackageGraph.ResolveClosureAsync(roots, Read, Versions, default, validateWinUiOverride);
        }
        async Task Reject<T>(Func<Task> action, string name) where T : Exception
        {
            try { await action(); }
            catch (T) { assert(true, name); return; }
            assert(false, name);
        }
    }
}
