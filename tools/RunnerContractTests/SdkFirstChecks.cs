using System.Reflection;
using System.IO.Compression;
using System.Text.Json;
using NuGet.Configuration;
using NuGet.Packaging.Core;
using NuGet.Versioning;
using ReproStudio.Shared;
using ReproStudio_Cli;

namespace ReproStudio.Tests;

internal static class SdkFirstChecks
{
    public static async Task RunAsync(string folder, Action<bool, string> assert)
    {
        const string meta = "Microsoft.WindowsAppSDK";
        const string winui = meta + ".WinUI";
        const string foundation = meta + ".Foundation";
        var mirroredSource = new PackageSource("https://packagefeedproxy.microsoft.io/nuget/v3/index.json");
        var originalPublication = new DateTimeOffset(2021, 11, 16, 17, 14, 51, TimeSpan.Zero);
        var mirrorIngestion = new DateTimeOffset(2026, 8, 5, 4, 37, 7, TimeSpan.Zero);
        var oldVersion = NuGetVersion.Parse("1.0.0");
        var originalDates = new Dictionary<NuGetVersion, DateTimeOffset?> { [oldVersion] = originalPublication };
        assert(NuGetFeed.SelectPublicationDate(mirroredSource, oldVersion, mirrorIngestion, originalDates)
            == originalPublication, "public mirror uses original NuGet publication rather than mirror ingestion");
        assert(NuGetFeed.SelectPublicationDate(mirroredSource, oldVersion, mirrorIngestion, null) is null
            && NuGetFeed.SelectPublicationDate(mirroredSource, NuGetVersion.Parse("9.9.9"), mirrorIngestion, originalDates) is null,
            "missing authoritative mirror dates remain absent rather than falling back to ingestion");
        assert(NuGetFeed.UsesMirrorPublicationDates("https://PACKAGEFEEDPROXY.MICROSOFT.IO/nuget/v3/index.json/")
            && !NuGetFeed.UsesMirrorPublicationDates("https://packagefeedproxy.microsoft.io.example.org/nuget/v3/index.json")
            && !NuGetFeed.UsesMirrorPublicationDates("https://example.org/nuget/v3/index.json"),
            "public mirror date policy matches the exact source instead of similar hostnames");
        var publicSource = new PackageSource("https://api.nuget.org/v3/index.json");
        assert(NuGetFeed.SelectPublicationDate(publicSource, oldVersion, originalPublication, null) == originalPublication,
            "direct source retains its original publication metadata");
        assert(NuGetFeed.SelectPublicationDate(new PackageSource(folder), oldVersion, mirrorIngestion, originalDates) is null,
            "local feed file timestamps never become release dates");
        assert(NuGetFeed.SelectPublicationDate(publicSource, oldVersion,
                new DateTimeOffset(1900, 1, 1, 0, 0, 0, TimeSpan.Zero), null) is null
            && NuGetFeed.SelectPublicationDate(publicSource, oldVersion, DateTimeOffset.UtcNow.AddDays(1), null) is null,
            "unlisted sentinel and future timestamps never become release dates");
        assert(SdkSelection.Normalize(null) == "latest" && SdkSelection.Normalize("default") == "latest"
            && SdkSelection.Normalize("LATEST") == "latest", "SDK-first default aliases normalize to latest");
        assert(CliOptions.Usage.Contains("Default: latest stable SDK.")
            && CliOptions.Usage.Contains("Default: match WinUI SDK.")
            && !CliOptions.Usage.Contains("Default: match the runtime graph."),
            "CLI help describes SDK-first and matched-native defaults");
        assert(CliOptions.Usage.Contains("With --winappsdk match and no explicit native version,")
            && CliOptions.Usage.Contains("a full WinUI Runtime package's dependencies pick the stack."),
            "CLI help retains the explicit standalone package runtime-first route");
        int latestLookups = 0;
        Task<IReadOnlyList<string>> Versions()
        {
            latestLookups++;
            return Task.FromResult<IReadOnlyList<string>>(["2.4.0", "2.2.0"]);
        }
        assert(await SdkSelection.ResolveAsync(null, Versions, default) == "2.4.0" && latestLookups == 1,
            "SDK latest resolves through the existing newest-first lookup");
        await Reject<InvalidOperationException>(() => SdkSelection.ResolveAsync(
            "latest", () => Task.FromResult<IReadOnlyList<string>>([]), default), "empty latest lookup fails instead of inventing a version");
        foreach (var invalid in new[]
        {
            new SdkRuntimeSelection { WinUiSdk = "match" },
            new SdkRuntimeSelection { WinUiSdk = "runtime" },
            new SdkRuntimeSelection { WinUiSdk = "latest" },
            new SdkRuntimeSelection { WinAppRuntime = "runtime" },
            new SdkRuntimeSelection { WinUiRuntime = "latest" },
            new SdkRuntimeSelection { WinAppSdk = "runtime" },
        })
            await Reject<ArgumentException>(() => { invalid.Validate(); return Task.CompletedTask; }, "role-specific token rejected");

        var defaults = new SdkRuntimeSelection().Normalize();
        assert(defaults.WinAppSdk == "latest" && defaults.WinUiSdk is null
            && defaults.WinAppRuntime == "match" && defaults.WinUiRuntime == "match", "SDK-first defaults have durable runtime match semantics");
        string source = Path.Combine(folder, "sdk-first.cs");
        string text = RuntimeHeaderEdit.Rewrite("class Repro {}", defaults);
        File.WriteAllText(source, text);
        var restored = SdkRuntimeSelection.FromSource(SnippetFileParser.Parse(text), source);
        assert(restored.WinAppSdk == "latest" && restored.WinUiSdk is null
            && restored.WinAppRuntime == "match" && restored.WinUiRuntime == "match"
            && RuntimeHeaderEdit.Rewrite(text, restored) == text, "default headers round-trip without becoming concrete versions");
        var legacy = SdkRuntimeSelection.FromSource(SnippetFileParser.Parse(
            "// sdk: match\n// wasdk: default\n// winui: default\nclass Repro {}"), source);
        assert(legacy.WinAppSdk == "match" && legacy.WinAppRuntime == "match" && legacy.WinUiRuntime == "match",
            "legacy aliases retain explicit SDK match and normalize native defaults");
        string relative = "build\\private.nupkg";
        var localRequest = SdkRuntimeSelection.FromSource(
            SnippetFileParser.Parse("// winui-sdk: " + relative + "\nclass Repro {}"), source);
        assert(localRequest.WinUiSdk == Path.GetFullPath(Path.Combine(folder, relative)), "source-local SDK paths become absolute in IPC");
        var snippet = new Snippet { VersionSelection = restored, Sdk = "2.4.0", WasdkVersion = "2.4.0" };
        string request = Path.Combine(folder, "sdk-first.json");
        SnippetIo.WriteAtomic(request, snippet);
        assert(SnippetIo.TryRead(request)?.VersionSelection?.WinAppSdk == "latest"
            && SnippetIo.TryRead(request)?.VersionSelection?.WinAppRuntime == "match", "requested tokens survive snippet serialization beside resolved versions");

        var packages = new[]
        {
            Package(meta, "2.2.0", Dependency(winui, "[2.2.0,3.0.0)"), Dependency(foundation, "[1.0.0,3.0.0)")),
            Package(meta, "2.4.0", Dependency(winui, "[2.4.0,3.0.0)"), Dependency(foundation, "[1.0.0,3.0.0)")),
            Package(meta, "1.7.0"),
            Package(winui, "2.2.0", Dependency(foundation, "[1.0.0,3.0.0)")),
            Package(winui, "2.4.0", Dependency(foundation, "[1.0.0,3.0.0)")),
            Package(foundation, "1.0.0"),
        }.ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);
        var graphCalls = new List<(string? Version, SdkPackage? Root)>();
        async Task<IReadOnlyList<SdkPackage>> Resolve(
            string? version, WinUiOverride? choice, SdkPackage? root, bool validate)
        {
            graphCalls.Add((version, root));
            var roots = new Dictionary<string, SdkPackage>(StringComparer.OrdinalIgnoreCase);
            if (version is not null) roots[meta] = packages[meta + "/" + version];
            if (root is not null) roots[winui] = root;
            else if (choice is not null) roots[winui] = packages[winui + "/" + choice.NuGetVersion];
            return await SdkPackageGraph.ResolveClosureAsync(roots,
                (id, version) => Task.FromResult(packages[id + "/" + version.ToNormalizedString()]),
                (id, _) => Task.FromResult<IReadOnlyList<NuGetVersion>>(packages.Values
                    .Where(p => p.Id == id).Select(p => p.Version).ToArray()), default, validate);
        }
        int anchors = 0;
        Task<string> Latest() { anchors++; return Task.FromResult("2.4.0"); }
        string? Bundled(string id) => id == meta ? "2.2.0" : id == winui ? "2.2.0" : null;
        Task<SdkRuntimeGraphs> Pair(string sdk, string? runtime = null, string nativeWinui = "match",
            WinUiOverride? runtimeOverride = null, WinUiOverride? sdkOverride = null,
            Func<string, string?>? bundled = null) => SdkRuntimeGraphResolver.ResolveAsync(
                sdk, runtime, nativeWinui, runtimeOverride, sdkOverride, Resolve, Latest, bundled ?? Bundled);
        var graph = await Pair("latest");
        assert(Version(graph.Sdk, meta) == "2.4.0" && Version(graph.Native, meta) == "2.4.0"
            && Version(graph.Native, winui) == "2.4.0" && anchors == 1, "latest SDK drives both matched native choices");
        graph = await Pair("2.2.0", "latest");
        assert(Version(graph.Sdk, meta) == "2.2.0" && Version(graph.Native, meta) == "2.4.0"
            && Version(graph.Native, winui) == "2.2.0", "explicit native latest stays independent while WinUI Runtime still matches SDK");
        graph = await Pair("2.4.0", "2.2.0", nativeWinui: "runtime");
        assert(Version(graph.Sdk, winui) == "2.4.0" && Version(graph.Native, winui) == "2.2.0",
            "runtime token selects WinUI from the native root, not managed SDK");
        graph = await Pair("2.4.0", "2.2.0");
        assert(Version(graph.Native, meta) == "2.2.0" && Version(graph.Native, winui) == "2.4.0",
            "matching WinUI changes only its native root, not selected WinAppRuntime");
        assert(anchors == 2, "pinned SDK plus runtime match performs no latest lookup");
        graph = await Pair("match");
        assert(Version(graph.Native, meta) == "2.4.0" && ReferenceEquals(graph.Native, graph.Sdk) && anchors == 3,
            "legacy SDK match plus runtime match anchors newest native without a cycle");
        graph = await Pair("match", "2.2.0", "2.4.0", WinUiOverride.ForVersion("2.4.0"));
        assert(ReferenceEquals(graph.Native, graph.Sdk) && Version(graph.Sdk, winui) == "2.4.0",
            "legacy runtime-first explicit WinUI override remains the managed graph");
        packages[winui + "/2.8.0"] = Package(winui, "2.8.0", Dependency(meta, "[2.2.0]"));
        graph = await Pair("match", runtimeOverride: WinUiOverride.ForVersion("2.8.0"), nativeWinui: "2.8.0");
        assert(graph.RuntimeVersion is null && Version(graph.Native, meta) == "2.2.0" && ReferenceEquals(graph.Native, graph.Sdk),
            "legacy component-first WinUI dependencies still select the metapackage");

        int winUiFirstAnchors = anchors;
        var dependencySdk = WinUiOverride.ForVersion("2.8.0");
        graph = await Pair("from-winui", sdkOverride: dependencySdk);
        assert(Version(graph.Sdk, meta) == "2.2.0" && Version(graph.Sdk, winui) == "2.8.0"
            && graph.RuntimeVersion == "2.2.0" && ReferenceEquals(graph.Sdk, graph.Native) && anchors == winUiFirstAnchors,
            "WinUI-first SDK dependencies choose the metapackage and both matched runtimes without a latest lookup");
        graph = await Pair("from-winui", nativeWinui: "runtime", sdkOverride: dependencySdk);
        assert(Version(graph.Sdk, winui) == "2.8.0" && Version(graph.Native, winui) == "2.2.0",
            "WinUI-first SDK still permits the stock WinUI from its dependency-selected runtime");

        var componentSdk = WinUiOverride.ForVersion("2.4.0");
        graph = await Pair("from-winui", sdkOverride: componentSdk);
        assert(graph.RuntimeVersion is null && graph.Sdk.All(p => p.Id != meta)
            && Version(graph.Sdk, foundation) == "1.0.0" && ReferenceEquals(graph.Sdk, graph.Native),
            "WinUI-first component graph matches all declared dependencies without inventing a metapackage");
        var componentPair = RunnerProvisioner.CreatePairInfo("from-winui", graph.RuntimeVersion, graph.RuntimeWinUi,
            componentSdk, graph.Native, graph.Sdk, "", new("net10.0-windows10.0.26100.0", "win-x64"), true);
        assert(componentPair.SdkWinAppSdkVersion is null && componentPair.NativeWinAppRuntimeVersion is null
            && componentPair.SdkWinUiVersion == "2.4.0" && componentPair.NativeWinUiVersion == "2.4.0"
            && componentPair.ApiLabel.Contains("component graph (from WinUI dependencies)"),
            "WinUI-first reporting distinguishes component dependencies from a metapackage release");
        graph = await Pair("from-winui", nativeWinui: "runtime", sdkOverride: componentSdk);
        assert(ReferenceEquals(graph.Sdk, graph.Native) && graph.RuntimeWinUi == componentSdk,
            "WinUI included in a matched component runtime is the selected SDK package");
        graph = await Pair("from-winui", "2.2.0", nativeWinui: "runtime", sdkOverride: componentSdk);
        assert(graph.Sdk.All(p => p.Id != meta) && Version(graph.Sdk, winui) == "2.4.0"
            && Version(graph.Native, meta) == "2.2.0" && Version(graph.Native, winui) == "2.2.0",
            "WinUI-first build SDK and a separate complete runtime stack remain independent");
        graph = await Pair("from-winui", "2.2.0", sdkOverride: componentSdk);
        assert(Version(graph.Native, meta) == "2.2.0" && Version(graph.Native, winui) == "2.4.0",
            "WinUI-first SDK can also match just native WinUI across an independent runtime");
        await Reject<ArgumentException>(() => Pair("from-winui"),
            "WinUI-first resolver requires an SDK package before resolving either graph");
        await Reject<InvalidOperationException>(() => Pair("from-winui", nativeWinui: "2.2.0",
            runtimeOverride: WinUiOverride.ForVersion("2.2.0"), sdkOverride: componentSdk),
            "independent WinUI runtime cannot silently change a matched component-only SDK dependency stack");
        packages[winui + "/3.5.0"] = Package(winui, "3.5.0", Dependency(meta, "[2.2.0]"));
        await Reject<InvalidOperationException>(() => Pair("from-winui", sdkOverride: WinUiOverride.ForVersion("3.5.0")),
            "WinUI-first SDK honors dependency ranges instead of ignoring an incompatible metapackage");
        assert(anchors == winUiFirstAnchors, "WinUI-first graph selection never guesses the latest SDK");
        graph = await Pair("2.2.0", "from-winui", "2.4.0", componentSdk);
        assert(graph.RuntimeVersion is null && Version(graph.Sdk, meta) == "2.2.0"
            && Version(graph.Sdk, winui) == "2.2.0" && Version(graph.Native, winui) == "2.4.0"
            && Version(graph.Native, foundation) == "1.0.0" && graph.Native.All(p => p.Id != meta),
            "independent WinUI Runtime chooses its own component dependencies without an arbitrary WinAppRuntime root");
        var nativeComponentPair = RunnerProvisioner.CreatePairInfo("2.2.0", graph.RuntimeVersion, graph.RuntimeWinUi,
            null, graph.Native, graph.Sdk, "", new("net10.0-windows10.0.26100.0", "win-x64"), true);
        assert(nativeComponentPair.NativeWinAppRuntimeVersion is null && nativeComponentPair.NativeWinUiVersion == "2.4.0"
            && nativeComponentPair.SdkWinAppSdkVersion == "2.2.0",
            "dependency-driven native reporting never treats from-winui as a runtime version");
        graph = await Pair("from-winui", "from-winui", "2.4.0", componentSdk, dependencySdk);
        assert(Version(graph.Sdk, meta) == "2.2.0" && Version(graph.Sdk, winui) == "2.8.0"
            && Version(graph.Native, winui) == "2.4.0" && graph.Native.All(p => p.Id != meta),
            "WinUI SDK and WinUI Runtime use independent dependency roots");
        graph = await Pair("from-winui", "from-winui", "2.8.0", dependencySdk, componentSdk);
        assert(graph.RuntimeVersion == "2.2.0" && graph.Sdk.All(p => p.Id != meta)
            && Version(graph.Sdk, winui) == "2.4.0" && Version(graph.Native, winui) == "2.8.0"
            && Version(graph.Native, meta) == "2.2.0",
            "WinUI Runtime can select a transitive metapackage without changing a component-only SDK");
        graph = await Pair("match", "from-winui", "2.4.0", componentSdk);
        assert(graph.RuntimeVersion is null && ReferenceEquals(graph.Sdk, graph.Native)
            && Version(graph.Sdk, winui) == "2.4.0",
            "runtime-first SDK match follows dependency-driven native components without a metapackage");
        graph = await Pair("base", "from-winui", "2.8.0", dependencySdk);
        assert(graph.Sdk.Count == 0 && graph.RuntimeVersion == "2.2.0"
            && Version(graph.Native, winui) == "2.8.0",
            "bundled APIs support an independently dependency-driven native WinUI");
        await Reject<ArgumentException>(() => Pair("2.2.0", "from-winui"),
            "native from-winui cannot form a match dependency cycle");
        await Reject<ArgumentException>(() => Pair("2.2.0", "from-winui", "runtime"),
            "native from-winui cannot ask its own graph for an included WinUI");
        await Reject<ArgumentException>(() => Pair("2.2.0", "from-winui", "2.4.0"),
            "native from-winui requires a resolved WinUI package root");
        await Reject<InvalidOperationException>(() => Pair("2.2.0", "from-winui", "3.5.0",
            WinUiOverride.ForVersion("3.5.0")),
            "WinUI Runtime dependency selection honors conflicting metapackage ranges");
        assert(anchors == winUiFirstAnchors, "dependency-driven WinUI Runtime never queries latest or bundled versions");
        await Reject<InvalidOperationException>(() =>
        {
            RunnerProvisioner.ValidateNativeMetadata("from-winui", "2.2.0", null, false);
            return Task.CompletedTask;
        }, "dependency-driven native selection rejects shape-only archives even with an explicit SDK");
        graph = await Pair("base");
        assert(graph.Sdk.Count == 0 && Version(graph.Native, meta) == "2.2.0" && Version(graph.Native, winui) == "2.2.0",
            "base matches package identities from bundled deps, never DLL versions");
        graph = await Pair("base", bundled: id => id == meta ? "1.7.0" : null);
        assert(Version(graph.Native, meta) == "1.7.0" && Version(graph.Native, winui) is null,
            "monolithic bundled SDK matches its own native metapackage");
        graph = await Pair("1.7.0");
        assert(Version(graph.Native, meta) == "1.7.0", "monolithic published SDK uses its own native WinUI");
        var monolithicPair = RunnerProvisioner.CreatePairInfo("1.7.0", graph.RuntimeVersion, null, null,
            graph.Native, graph.Sdk, "", new("net10.0-windows10.0.26100.0", "win-x64"), true);
        assert(monolithicPair.SdkWinAppSdkVersion == "1.7.0" && monolithicPair.NativeWinAppRuntimeVersion == "1.7.0"
            && monolithicPair.SdkWinUiVersion is null && monolithicPair.NativeWinUiVersion is null,
            "monolithic reporting names its metapackage without inventing separate WinUI component versions");
        await Reject<InvalidOperationException>(() => Pair("1.7.0", "2.2.0"),
            "unsupported monolithic WinUI mismatch fails instead of inventing a component");
        await Reject<InvalidOperationException>(() => Pair("base", bundled: _ => null), "unknown base package metadata fails clearly");
        graph = await Pair("1.7.0", "2.2.0", "runtime");
        assert(Version(graph.Native, winui) == "2.2.0", "explicit runtime mode supports monolithic API with independent split native graph");

        string localDirectory = Path.Combine(folder, "matched-sdk-root");
        Directory.CreateDirectory(localDirectory);
        var localRoot = new SdkPackage(winui, NuGetVersion.Parse("2.5.0-private"), localDirectory,
            [Dependency(foundation, "[1.0.0,3.0.0)")]);
        packages[localRoot.Key] = localRoot;
        graph = await Pair("2.4.0", sdkOverride: WinUiOverride.ForVersion("2.5.0-private"));
        assert(ReferenceEquals(graph.Native.Single(p => p.Id == winui), localRoot)
            && graphCalls.Last().Root == localRoot, "native match uses the exact selected managed WinUI root and its dependency graph");
        string native = Path.Combine(localDirectory, "runtimes", "win-x64", "native");
        Directory.CreateDirectory(native);
        File.WriteAllText(Path.Combine(native, "Microsoft.ui.xaml.dll"), "private SDK native implementation");
        var nativeAssets = graph.Native.SelectMany(p => SdkPackageGraph.Assets(p,
            new("net10.0-windows10.0.26100.0", "win-x64"), includeManaged: false)).ToArray();
        RunnerProvisioner.RequireNativeWinUiAssets(graph.Native, nativeAssets);
        assert(nativeAssets.Single().Package.Directory == localDirectory, "matched native WinUI assets come from local SDK root, not published package with same version");
        await Reject<InvalidOperationException>(() =>
        {
            RunnerProvisioner.RequireNativeWinUiAssets(graph.Native, []);
            return Task.CompletedTask;
        }, "a managed-only SDK override cannot silently retain bundled native WinUI when matching");

        string deps = Path.Combine(localDirectory, "ReproStudio.Runner.deps.json");
        File.WriteAllText(deps, "{\"libraries\":{\"Microsoft.WindowsAppSDK/2.2.0\":{},\"Microsoft.WindowsAppSDK/2.4.0\":{}}}");
        await Reject<InvalidOperationException>(() =>
        {
            SdkPayload.BundledPackageVersion(localDirectory, meta);
            return Task.CompletedTask;
        }, "ambiguous bundled metapackage identities are rejected");
        File.WriteAllText(deps, "{\"libraries\":{\"Microsoft.WindowsAppSDK/2.4.0\":{},\"Microsoft.WindowsAppSDK.Foundation/1.0.0\":{}}}");
        await Reject<InvalidOperationException>(() =>
        {
            SdkPayload.BundledPackageVersion(localDirectory, winui);
            return Task.CompletedTask;
        }, "split base graph without WinUI metadata is not treated as monolithic");
        File.WriteAllText(deps, "{\"targets\":{}}");
        await Reject<InvalidOperationException>(() =>
        {
            SdkPayload.BundledPackageVersion(localDirectory, meta);
            return Task.CompletedTask;
        }, "base metadata without package identities fails explicitly");
        packages[meta + "/2.6.0"] = Package(meta, "2.6.0", Dependency(foundation, "[1.0.0,3.0.0)"));
        await Reject<InvalidOperationException>(() => Pair("2.6.0"), "split SDK without a WinUI root cannot guess matched native identity");

        await CheckLocalArchiveAsync();
        await CheckCliAsync();
        string legacyApiRoot = Path.Combine(folder, "legacy-provisioner-api");
        string legacyApiFeed = Path.Combine(legacyApiRoot, "empty-feed");
        Directory.CreateDirectory(legacyApiFeed);
        Directory.CreateDirectory(Path.Combine(legacyApiRoot, "missing-base"));
        File.WriteAllText(Path.Combine(legacyApiRoot, "nuget.config"),
            "<configuration><packageSources><clear/><add key=\"fixture\" value=\""
            + System.Security.SecurityElement.Escape(legacyApiFeed) + "\"/></packageSources></configuration>");
        using (var legacyProvisioner = new RunnerProvisioner(Path.Combine(legacyApiRoot, "cache"), legacyApiRoot))
            await Reject<FileNotFoundException>(() => legacyProvisioner.EnsureRunnerAsync(
                "2.2.0", Path.Combine(legacyApiRoot, "missing-base")),
                "legacy provisioning API without additive selection keeps SDK match and does not query latest");

        async Task CheckLocalArchiveAsync()
        {
            string fixtures = Path.Combine(folder, "sdk-first-local-graph");
            Directory.CreateDirectory(fixtures);
            foreach (var package in packages.Values.Where(p => p.Directory.Length == 0).ToArray())
            {
                string directory = Path.Combine(fixtures, package.Id + "-" + package.Version);
                Directory.CreateDirectory(directory);
                string dependencies = string.Concat(package.Dependencies.Select(d =>
                    "<dependency id=\"" + d.Id + "\" version=\"" + d.VersionRange + "\"/>"));
                File.WriteAllText(Path.Combine(directory, package.Id + ".nuspec"),
                    "<package><metadata><id>" + package.Id + "</id><version>" + package.Version
                    + "</version><authors>test</authors><description>test</description><dependencies>"
                    + dependencies + "</dependencies></metadata></package>");
                packages[package.Key] = package with { Directory = directory };
            }
            string library = Path.Combine(localDirectory, "lib", "net10.0");
            Directory.CreateDirectory(library);
            File.Copy(typeof(Snippet).Assembly.Location, Path.Combine(library, "Microsoft.WinUI.dll"));
            File.WriteAllText(Path.Combine(localDirectory, winui + ".nuspec"),
                "<package><metadata><id>" + winui + "</id><version>2.5.0-private</version>"
                + "<authors>test</authors><description>test</description><dependencies>"
                + "<dependency id=\"" + foundation + "\" version=\"[1.0.0,3.0.0)\"/>"
                + "</dependencies></metadata></package>");
            File.Delete(deps);
            string archive = Path.Combine(fixtures, "private-sdk.nupkg");
            ZipFile.CreateFromDirectory(localDirectory, archive);
            var selectedLocal = WinUiOverride.ForLocalPackage(archive);
            string extracted = Path.Combine(fixtures, "extracted");
            ZipFile.ExtractToDirectory(archive, extracted);
            string emptyFeed = Path.Combine(fixtures, "empty-feed");
            Directory.CreateDirectory(emptyFeed);
            File.WriteAllText(Path.Combine(fixtures, "nuget.config"),
                "<configuration><packageSources><clear/><add key=\"fixture\" value=\""
                + System.Security.SecurityElement.Escape(emptyFeed) + "\"/></packageSources></configuration>");
            using var feed = new NuGetFeed(fixtures);
            int downloads = 0;
            var target = new RunnerAssetTarget("net10.0-windows10.0.26100.0", "win-x64");
            var resolver = new SdkPackageGraph(feed, target, (id, version, _) =>
            {
                downloads++;
                return Task.FromResult(packages[id + "/" + version.ToNormalizedString()].Directory);
            });
            Task<IReadOnlyList<SdkPackage>> ResolveLocal(string? version, WinUiOverride? choice, SdkPackage? root, bool validate) =>
                resolver.ResolveAsync(version, choice, _ => extracted, default, validate, root);
            // Resolve transitive packages through an isolated local feed.
            foreach (var package in packages.Values.Where(p => p.Directory.StartsWith(fixtures, StringComparison.Ordinal)).ToArray())
            {
                string destination = Path.Combine(emptyFeed, package.Id + "." + package.Version + ".nupkg");
                if (!File.Exists(destination)) ZipFile.CreateFromDirectory(package.Directory, destination);
            }
            var feedMetadata = await feed.ListVersionMetadataAsync(winui, includePrerelease: true, default);
            var feedVersions = await feed.ListVersionsAsync(winui, includePrerelease: true, default);
            assert(feedMetadata.Select(entry => entry.Version).SequenceEqual(feedVersions.Select(version => version.ToNormalizedString()))
                && feedMetadata.Select(entry => entry.Version).Distinct(StringComparer.OrdinalIgnoreCase).Count() == feedMetadata.Count,
                "local NuGet publication metadata preserves newest-first deduplicated package identities");
            assert(feedMetadata.All(entry => entry.Published is null),
                "a local package without publication metadata does not invent a release date from file timestamps");
            var stableMetadata = await feed.ListVersionMetadataAsync(winui, includePrerelease: false, default);
            assert(stableMetadata.Select(entry => entry.Version).SequenceEqual(feedVersions
                .Where(version => !version.IsPrerelease).Select(version => version.ToNormalizedString())),
                "publication metadata listing preserves the stable-only filter");
            var resolved = await SdkRuntimeGraphResolver.ResolveAsync(
                "2.4.0", "match", "match", null, selectedLocal, ResolveLocal,
                () => throw new Exception("Pinned SDK match must not look up latest"), _ => null);
            var managedRoot = resolved.Sdk.Single(p => p.Id == winui);
            var nativeRoot = resolved.Native.Single(p => p.Id == winui);
            assert(ReferenceEquals(managedRoot, nativeRoot) && nativeRoot.Directory == extracted
                && nativeRoot.Version.ToNormalizedString() == "2.5.0-private",
                "full local SDK archive drives matched native WinUI without downloading its package version");
            var assets = resolved.Native.SelectMany(p => SdkPackageGraph.Assets(p, target, includeManaged: false)).ToArray();
            assert(assets.Single().Package.Directory == extracted
                && File.ReadAllText(Path.Combine(assets.Single().Package.Directory, assets.Single().Path)) == "private SDK native implementation",
                "matching a full local SDK selects its actual native asset bytes");
            var standalone = await SdkRuntimeGraphResolver.ResolveAsync(
                "match", null, archive, selectedLocal, null, ResolveLocal,
                () => throw new Exception("Standalone local WinUI must not select latest native"),
                _ => throw new Exception("Standalone local WinUI must not infer bundled metadata"));
            assert(standalone.RuntimeVersion is null && ReferenceEquals(standalone.Native, standalone.Sdk)
                && standalone.Native.Single(p => p.Id == winui).Directory == extracted
                && standalone.Native.Single(p => p.Id == foundation).Version.ToNormalizedString() == "1.0.0"
                && standalone.Native.All(p => p.Id != meta),
                "standalone local runtime archive plus explicit SDK match keeps its dependency graph without inventing a native metapackage");
            var localSdkFirst = await SdkRuntimeGraphResolver.ResolveAsync(
                "from-winui", "match", "match", null, selectedLocal, ResolveLocal,
                () => throw new Exception("WinUI-first local SDK must not query latest"),
                _ => throw new Exception("WinUI-first local SDK must not use bundled APIs"));
            assert(localSdkFirst.RuntimeVersion is null && ReferenceEquals(localSdkFirst.Sdk, localSdkFirst.Native)
                && localSdkFirst.Sdk.Single(p => p.Id == winui).Directory == extracted
                && localSdkFirst.Sdk.Single(p => p.Id == foundation).Version.ToNormalizedString() == "1.0.0",
                "full local WinUI SDK supplies managed APIs, native implementation and its declared dependency graph");
            var localNativeFirst = await SdkRuntimeGraphResolver.ResolveAsync(
                "2.2.0", "from-winui", archive, selectedLocal, null, ResolveLocal,
                () => throw new Exception("WinUI-first native graph must not query latest"),
                _ => throw new Exception("WinUI-first native graph must not use bundled APIs"));
            assert(localNativeFirst.RuntimeVersion is null
                && localNativeFirst.Native.Single(p => p.Id == winui).Directory == extracted
                && localNativeFirst.Native.Single(p => p.Id == foundation).Version.ToNormalizedString() == "1.0.0"
                && localNativeFirst.Native.All(p => p.Id != meta)
                && Version(localNativeFirst.Sdk, meta) == "2.2.0",
                "full local WinUI Runtime archive independently selects its exact native bytes and declared dependencies");
            string winUiFirstKey = RunnerPairManifest.SelectionIdentity("match", null, "from-winui", selectedLocal, "base", "", target, "match");
            string originalKey = RunnerPairManifest.SelectionIdentity("match", null, "2.4.0", selectedLocal, "base", "", target, "match");
            assert(winUiFirstKey != originalKey, "WinUI-first dependency graph and explicit metapackage override have distinct cache identities");
            string relocated = Path.Combine(fixtures, "relocated.nupkg");
            File.Copy(archive, relocated);
            assert(winUiFirstKey == RunnerPairManifest.SelectionIdentity("match", null, "from-winui",
                WinUiOverride.ForLocalPackage(relocated), "base", "", target, "match"),
                "WinUI-first local SDK cache identity follows package content rather than its path");
            assert(originalKey == RunnerPairManifest.SelectionIdentity("match", null, "2.4.0",
                WinUiOverride.ForLocalPackage(relocated), "base", "", target, "match"), "matched local SDK cache key is portable across source paths");
            assert(RunnerPairManifest.SelectionIdentity("2.4.0", selectedLocal, "2.4.0", null, "base", "", target, archive)
                == RunnerPairManifest.SelectionIdentity("2.4.0", WinUiOverride.ForLocalPackage(relocated),
                    "2.4.0", null, "base", "", target, relocated), "explicit local runtime mode does not put source paths into cache identity");
            assert(originalKey != RunnerPairManifest.SelectionIdentity("match", null, "2.4.0",
                selectedLocal, "base", "", target, "runtime"), "matched SDK WinUI and native-included WinUI have distinct cache identities");
            File.WriteAllText(Path.Combine(native, "Microsoft.ui.xaml.dll"), "rebuilt private SDK implementation");
            File.Delete(archive);
            ZipFile.CreateFromDirectory(localDirectory, archive);
            assert(originalKey != RunnerPairManifest.SelectionIdentity("match", null, "2.4.0",
                WinUiOverride.ForLocalPackage(archive), "base", "", target, "match"),
                "rebuilt full SDK archive invalidates both managed and matched native cache identity");
            assert(winUiFirstKey != RunnerPairManifest.SelectionIdentity("match", null, "from-winui",
                WinUiOverride.ForLocalPackage(archive), "base", "", target, "match"),
                "rebuilt WinUI-first SDK archive invalidates its complete matched pair");
            assert(downloads > 0, "local archive fixture resolves the real package/dependency graph");
        }

        async Task CheckCliAsync()
        {
            string launchSource = Path.Combine(folder, "launch-selection.cs");
            string report = Path.Combine(folder, "launch-selection.jsonl");
            File.WriteAllText(launchSource, "// winappsdk: latest\n// winapp-runtime: match\n// winui-runtime: match\nclass Repro {}");
            assert(CliOptions.TryParse([launchSource, "--sdk", "base", "--wasdk", "2.2.0", "--winui", "2.4.0", "--results", report, "--prerelease"],
                out var options, out _), "CLI startup overrides parse for persistence check");
            using var session = new ReproSession(options, AppLayout.Resolve(folder, Path.Combine(folder, "cli-cache")),
                Path.Combine(folder, "cli-requests"));
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(ReproSession);
            SdkRuntimeSelection Read() => (SdkRuntimeSelection)type.GetMethod("ReadVersionSelection", hidden)!
                .Invoke(session, [SnippetFileParser.Parse(File.ReadAllText(launchSource))])!;
            var startup = Read();
            assert(startup.WinAppSdk == "base" && startup.WinAppRuntime == "2.2.0" && startup.WinUiRuntime == "2.4.0",
                "startup overrides populate requested canonical choices");
            RuntimeHeaderEdit stale = RuntimeHeaderEdit.Read(launchSource);
            File.AppendAllText(launchSource, "\n// editor save");
            try
            {
                type.GetMethod("CommitVersionSelection", hidden)!.Invoke(session, [stale, defaults]);
                assert(false, "stale Apply commit must fail");
            }
            catch (TargetInvocationException ex) when (ex.InnerException is IOException)
            {
                assert(true, "stale Apply commit fails before retiring startup choices");
            }
            assert(Read().WinAppSdk == "base", "failed Apply keeps startup SDK override active");
            type.GetMethod("CommitVersionSelection", hidden)!.Invoke(session,
                [RuntimeHeaderEdit.Read(launchSource), defaults]);
            var afterApply = Read();
            assert(afterApply.WinAppSdk == "latest" && afterApply.WinAppRuntime == "match" && afterApply.WinUiRuntime == "match",
                "committed Apply retires startup SDK/native overrides on subsequent saves");
            var planType = type.GetNestedType("LaunchPlan", BindingFlags.NonPublic)!;
            object plan = Activator.CreateInstance(planType, ["match", "2.4.0", "match", "", "", "", "", false, 100])!;
            var built = (Snippet)type.GetMethod("BuildSnippet", hidden)!.Invoke(session,
                [SnippetFileParser.Parse(File.ReadAllText(launchSource)), plan, null, null, afterApply])!;
            assert(built.VersionSelection?.WinAppSdk == "latest" && built.Sdk == "2.4.0"
                && built.VersionSelection.WinAppRuntime == "match" && built.IncludePrerelease,
                "post-Apply snippet preserves requested tokens and resolution policy independently of resolved launch plan");
            built.Pair = new RunnerPairInfo { NativeWinAppRuntimeVersion = "2.4.0", SdkWinAppSdkVersion = "2.4.0" };
            ProbeReportIo.Create(report);
            type.GetMethod("WriteRenderRequest", hidden)!.Invoke(session, [built, File.ReadAllText(launchSource)]);
            var host = (RunnerHost)type.GetField("_host", hidden)!.GetValue(session)!;
            var published = SnippetIo.TryRead(host.RequestPath)!;
            assert(published.WasdkVersion == "2.4.0" && published.VersionSelection?.WinAppRuntime == "match"
                && published.VersionSelection.WinAppSdk == "latest", "published post-Apply IPC keeps actual native version separate from requested match/latest");
            using var journal = JsonDocument.Parse(File.ReadAllText(report));
            assert(journal.RootElement.GetProperty("versionSelection").GetProperty("winAppSdk").GetString() == "latest"
                && journal.RootElement.GetProperty("pair").GetProperty("nativeWinAppRuntimeVersion").GetString() == "2.4.0",
                "structured start reporting retains requested selection beside verified resolved identities");
            var lookup = Task.FromResult<IReadOnlyList<string>>(["2.4.0", "2.2.0"]);
            type.GetField("_versionsTask", hidden)!.SetValue(session, lookup);
            var resolveSdk = type.GetMethod("ResolveSdkAsync", hidden)!;
            foreach (string token in new[] { "2.4.0", "match", "from-winui", "latest", "2.4" })
            {
                string value = await (Task<string>)resolveSdk.Invoke(session, [token, CancellationToken.None])!;
                assert(value == (token is "latest" or "2.4" ? "2.4.0" : token), "ordinary save SDK resolution reuses lookup for " + token);
            }
            assert(ReferenceEquals(type.GetField("_versionsTask", hidden)!.GetValue(session), lookup),
                "ordinary saves preserve the existing completed version lookup");
            var resolveRuntime = type.GetMethod("ResolveVersionAsync", hidden)!;
            foreach (string token in new[] { "match", "from-winui", "latest", "2.4", "2.2.0" })
            {
                string value = await (Task<string>)resolveRuntime.Invoke(session, [token, CancellationToken.None])!;
                assert(value == (token is "latest" or "2.4" ? "2.4.0" : token), "runtime mode resolution preserves match or reuses lookup for " + token);
            }
            var winUiLookup = Task.FromResult<IReadOnlyList<string>>(["2.5.1", "2.4.0"]);
            type.GetField("_winUiVersionsTask", hidden)!.SetValue(session, winUiLookup);
            var resolveWinUi = type.GetMethod("ResolveWinUiTokenAsync", hidden)!;
            var resolvedUi = await (Task<WinUiOverride?>)resolveWinUi.Invoke(session, ["2.5", CancellationToken.None])!;
            assert(resolvedUi?.NuGetVersion == "2.5.1"
                && ReferenceEquals(type.GetField("_winUiVersionsTask", hidden)!.GetValue(session), winUiLookup),
                "partial WinUI SDK/runtime versions reuse their own lookup rather than metapackage versions");
            type.GetField("_running", hidden)!.SetValue(session, plan);
            type.GetField("_runningPair", hidden)!.SetValue(session, built.Pair);
            string cachedDirectory = Path.Combine(folder, "cli-cache", "versions", "dependency-derived");
            Directory.CreateDirectory(cachedDirectory);
            new RunnerPairManifest
            {
                Pair = new RunnerPairInfo { NativeWinAppRuntimeVersion = "2.2.0", NativeWasdkVersion = null },
            }.Save(cachedDirectory);
            string list;
            using (var capture = new StringWriter())
            {
                TextWriter output = Console.Out;
                try
                {
                    Console.SetOut(capture);
                    await (Task)type.GetMethod("ShowVersionsAsync", hidden)!.Invoke(session, [CancellationToken.None])!;
                    list = capture.ToString();
                }
                finally { Console.SetOut(output); }
            }
            assert(list.Split('\n').Single(line => line.Contains("2.4.0")).Contains("current"),
                "console versions marks actual resolved native version current instead of the match token");
            assert(list.Split('\n').Any(line => line.Contains("2.2.0") && line.Contains("on disk")),
                "console versions recognizes dependency-derived native metapackage identities on disk");
        }

        static SdkPackage Package(string id, string version, params PackageDependency[] dependencies) =>
            new(id, NuGetVersion.Parse(version), "", dependencies);
        static PackageDependency Dependency(string id, string range) => new(id, VersionRange.Parse(range));
        static string? Version(IEnumerable<SdkPackage> graph, string id) => graph.SingleOrDefault(p => p.Id == id)?.Version.ToNormalizedString();
        async Task Reject<T>(Func<Task> action, string name) where T : Exception
        {
            try { await action(); }
            catch (T) { assert(true, name); return; }
            assert(false, name);
        }
    }
}
