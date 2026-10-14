using System.Globalization;
using ReproStudio.Shared;
using ReproStudio_Runner;
using ReproStudio_Runner.Services;

namespace ReproStudio.Tests;

internal static class RuntimePickerChecks
{
    public static void Run(Action<bool, string> assert)
    {
        var requested = new SdkRuntimeSelection { WinAppSdk = "2.2" };
        var state = new RuntimePickerState(requested);
        assert(state.Preset == RuntimePickerPreset.WinAppSdk && state.BuildFamily == RuntimePickerFamily.WinApp
            && state.RuntimesMatch && !state.IsBuildCustom && !state.IsRuntimeCustom && !state.HasChanges,
            "ordinary SDK selection opens one build family with the different-runtime option off");
        requested.WinAppSdk = "changed externally";
        assert(state.Selection.WinAppSdk == "2.2", "picker owns a copy of the loaded selection");

        SdkRuntimeSelection independent = state.ProposeRuntimePolicy(false);
        assert(independent.WinAppSdk == "2.2" && independent.WinAppRuntime == ""
            && independent.WinUiRuntime == "runtime" && state.RuntimesMatch && !state.HasChanges,
            "a new independent runtime is an empty version draft, not a guessed build-package version");
        assert(!state.IsRuntimePolicyConfirmationRequired(false),
            "enabling a normal different runtime does not prompt for confirmation");
        state.Replace(independent);
        state.SetValue(RuntimeVersionField.WinAppRuntime, "1.8");
        assert(state.Preset == RuntimePickerPreset.Custom && state.HasChanges
            && state.BuildFamily == RuntimePickerFamily.WinApp && state.RuntimeFamily == RuntimePickerFamily.WinApp
            && !state.IsBuildCustom && !state.IsRuntimeCustom
            && state.Selection.WinAppSdk == "2.2" && state.Selection.WinUiRuntime == "runtime",
            "editing an independent runtime preserves SDK pins and its included WinUI policy");
        SdkRuntimeSelection matching = state.ProposeRuntimePolicy(true);
        assert(state.GetResetFields(matching).SequenceEqual(
                [RuntimeVersionField.WinAppRuntime, RuntimeVersionField.WinUiRuntime])
            && matching.WinAppRuntime == "match" && matching.WinUiRuntime == "match"
            && state.Selection.WinAppRuntime == "1.8",
            "Same as build proposes a matching pair without silently applying it");
        assert(!state.IsRuntimePolicyConfirmationRequired(true),
            "disabling a normal different runtime needs no imported-choice confirmation");
        state.Replace(matching);
        assert(state.Preset == RuntimePickerPreset.WinAppSdk && !state.HasChanges,
            "matching runtimes restore the clean build baseline without deleting the native draft");
        assert(state.ProposeRuntimePolicy(false).WinAppRuntime == "1.8",
            "turning the runtime option back on restores its previous independent version");

        SdkRuntimeSelection winui = state.ProposePreset(RuntimePickerPreset.WinUi);
        assert(winui.WinAppSdk == "from-winui" && winui.WinUiSdk == ""
            && state.GetResetFields(winui).SequenceEqual([RuntimeVersionField.WinAppSdk])
            && state.Selection.WinAppSdk == "2.2",
            "a new WinUI build family requires a version and does not mutate the active build");
        assert(!state.IsBuildFamilyConfirmationRequired(RuntimePickerFamily.WinUi),
            "a normal build-package switch never requires destructive-reset confirmation");
        state.Replace(winui);
        assert(state.Preset == RuntimePickerPreset.WinUi && state.BuildFamily == RuntimePickerFamily.WinUi && state.RuntimesMatch,
            "an incomplete WinUI build retains a single package editor and matching runtimes");
        state.SetValue(RuntimeVersionField.WinUiSdk, @"C:\Private build\WinUI's SDK.nupkg");
        SdkRuntimeSelection independentWinui = state.ProposeRuntimePolicy(false);
        assert(independentWinui.WinAppSdk == "from-winui"
            && independentWinui.WinAppRuntime == "1.8"
            && independentWinui.WinUiRuntime == "runtime"
            && state.RuntimesMatch,
            "a build-family change does not discard the retained independent runtime family");
        state.Replace(independentWinui);
        SdkRuntimeSelection newWinuiRuntime = state.ProposeRuntimeFamily(RuntimePickerFamily.WinUi);
        assert(newWinuiRuntime.WinAppRuntime == "from-winui" && newWinuiRuntime.WinUiRuntime == ""
            && newWinuiRuntime.WinUiSdk == @"C:\Private build\WinUI's SDK.nupkg"
            && !state.IsRuntimeFamilyConfirmationRequired(RuntimePickerFamily.WinUi),
            "a new WinUI runtime has an empty own version, an atomic dependent companion, and no normal-switch prompt");
        state.Replace(newWinuiRuntime);
        state.SetValue(RuntimeVersionField.WinUiRuntime, "2.3.4");
        assert(state.RuntimeFamily == RuntimePickerFamily.WinUi && !state.IsRuntimeCustom
            && state.Selection.WinAppRuntime == "from-winui" && state.Selection.WinUiRuntime == "2.3.4",
            "one independent WinUI runtime drives the companion native graph through dependencies");

        state.SetValue(RuntimeVersionField.WinAppRuntime, "1.8");
        state.SetValue(RuntimeVersionField.WinUiRuntime, "2.0");
        SdkRuntimeSelection simpleWinui = state.ProposePreset(RuntimePickerPreset.WinUi);
        assert(simpleWinui.WinUiSdk == @"C:\Private build\WinUI's SDK.nupkg"
            && simpleWinui.WinAppSdk == "from-winui"
            && simpleWinui.WinAppRuntime == "1.8" && simpleWinui.WinUiRuntime == "2.0"
            && state.GetResetFields(simpleWinui).Length == 0 && state.IsRuntimeCustom,
            "reselecting the build family preserves both imported mixed runtime pins");
        state.Replace(simpleWinui);
        SdkRuntimeSelection simpleSdk = state.ProposePreset(RuntimePickerPreset.WinAppSdk);
        assert(simpleSdk.WinAppSdk == "2.2" && simpleSdk.WinUiSdk is null
            && simpleSdk.WinAppRuntime == "1.8" && simpleSdk.WinUiRuntime == "2.0"
            && state.Selection.WinUiSdk is not null
            && state.GetResetFields(simpleSdk).Contains(RuntimeVersionField.WinUiSdk),
            "WinAppSDK returns to its own retained version and never drops runtime choices");

        SdkRuntimeSelection nativeWinapp = state.ProposeRuntimeFamily(RuntimePickerFamily.WinApp);
        assert(nativeWinapp.WinAppRuntime == "1.8" && nativeWinapp.WinUiRuntime == "runtime"
            && nativeWinapp.WinAppSdk == "from-winui"
            && nativeWinapp.WinUiSdk == @"C:\Private build\WinUI's SDK.nupkg"
            && state.GetResetFields(nativeWinapp).SequenceEqual([RuntimeVersionField.WinUiRuntime]),
            "simplifying imported native pins to WinAppRuntime keeps its version and preserves the entire build side");
        SdkRuntimeSelection nativeWinui = state.ProposeRuntimeFamily(RuntimePickerFamily.WinUi);
        assert(nativeWinui.WinAppRuntime == "from-winui" && nativeWinui.WinUiRuntime == "2.0"
            && nativeWinui.WinAppSdk == "from-winui"
            && nativeWinui.WinUiSdk == @"C:\Private build\WinUI's SDK.nupkg"
            && state.Selection.WinAppRuntime == "1.8",
            "simplifying imported native pins to WinUI Runtime is a proposal only and preserves the entire build side");
        state.Replace(nativeWinui);
        SdkRuntimeSelection switchBuild = state.ProposeBuildFamily(RuntimePickerFamily.WinApp);
        assert(switchBuild.WinAppRuntime == "from-winui" && switchBuild.WinUiRuntime == "2.0",
            "switching the build family also preserves a dependent-only independent WinUI runtime");
        SdkRuntimeSelection switchRuntime = state.ProposeRuntimeFamily(RuntimePickerFamily.WinApp);
        assert(switchRuntime.WinAppRuntime == "1.8" && switchRuntime.WinUiRuntime == "runtime"
            && switchRuntime.WinUiSdk == @"C:\Private build\WinUI's SDK.nupkg",
            "switching native family restores its retained WinAppRuntime without changing build pins");

        state.SetValue(RuntimeVersionField.WinUiSdk, "");
        assert(state.Selection.WinUiSdk == "", "empty package text stays an invalid draft instead of becoming default");
        state.SetValue(RuntimeVersionField.WinAppRuntime, "invalid version");
        assert(state.Selection.WinAppRuntime == "invalid version" && state.HasChanges,
            "invalid typed versions are kept for visible validation rather than silently replaced");
        state.SetValue(RuntimeVersionField.WinAppRuntime, " DeFaUlT ");
        state.SetValue(RuntimeVersionField.WinUiRuntime, " MATCH ");
        assert(state.RuntimesMatch, "picker normalizes semantic aliases and surrounding whitespace");

        var custom = new RuntimePickerState(new()
        {
            WinAppSdk = "base", WinAppRuntime = "2.2", WinUiRuntime = "runtime",
        });
        assert(custom.Preset == RuntimePickerPreset.Custom && custom.IsBuildCustom
            && custom.RuntimeFamily == RuntimePickerFamily.WinApp && !custom.HasChanges,
            "bundled APIs open an honest custom build summary without mutating a simple independent runtime");

        var mixed = new RuntimePickerState(new()
        {
            WinAppSdk = "2.2", WinUiSdk = "2.3.4", WinAppRuntime = "1.8", WinUiRuntime = @"C:\Private build\WinUI.nupkg",
        });
        string importedArguments = mixed.Selection.ToPowerShellArguments(false);
        assert(mixed.IsBuildCustom && mixed.IsRuntimeCustom && !mixed.HasChanges
            && mixed.Selection.WinAppSdk == "2.2" && mixed.Selection.WinUiSdk == "2.3.4"
            && mixed.Selection.WinAppRuntime == "1.8" && mixed.Selection.WinUiRuntime == @"C:\Private build\WinUI.nupkg",
            "opening imported mixed overrides neither simplifies nor misrepresents either side");
        assert(mixed.HasCustomBuildChoice && mixed.HasCustomRuntimeChoice
            && mixed.IsBuildFamilyConfirmationRequired(RuntimePickerFamily.WinApp)
            && mixed.IsBuildFamilyConfirmationRequired(RuntimePickerFamily.WinUi)
            && mixed.IsRuntimeFamilyConfirmationRequired(RuntimePickerFamily.WinApp)
            && mixed.IsRuntimeFamilyConfirmationRequired(RuntimePickerFamily.WinUi)
            && mixed.IsRuntimePolicyConfirmationRequired(true)
            && !mixed.IsRuntimePolicyConfirmationRequired(false)
            && !mixed.IsBuildFamilyConfirmationRequired(RuntimePickerFamily.Custom)
            && !mixed.IsRuntimeFamilyConfirmationRequired(RuntimePickerFamily.Custom),
            "only replacing a genuinely imported side or disabling its custom runtime requires confirmation");
        SdkRuntimeSelection simplifyBuild = mixed.ProposeBuildFamily(RuntimePickerFamily.WinApp);
        assert(simplifyBuild.WinAppSdk == "2.2" && simplifyBuild.WinUiSdk is null
            && simplifyBuild.WinAppRuntime == "1.8" && simplifyBuild.WinUiRuntime == @"C:\Private build\WinUI.nupkg"
            && mixed.GetResetFields(simplifyBuild).SequenceEqual([RuntimeVersionField.WinUiSdk])
            && mixed.Selection.ToPowerShellArguments(false) == importedArguments && !mixed.HasChanges,
            "family/reset proposals leave imported baseline and copied arguments intact until explicitly applied");
        SdkRuntimeSelection simplifyWinui = mixed.ProposeBuildFamily(RuntimePickerFamily.WinUi);
        assert(simplifyWinui.WinAppSdk == "from-winui" && simplifyWinui.WinUiSdk == "2.3.4"
            && simplifyWinui.WinAppRuntime == "1.8" && simplifyWinui.WinUiRuntime == @"C:\Private build\WinUI.nupkg",
            "WinUI-first simplification retains the imported WinUI package and all runtime pins");
        mixed.Replace(simplifyBuild);
        assert(mixed.HasChanges && mixed.BuildFamily == RuntimePickerFamily.WinApp && mixed.IsRuntimeCustom,
            "only confirmed replacement simplifies the chosen side and dirties its baseline");
        mixed.Replace(mixed.ProposeBuildFamily(RuntimePickerFamily.Custom));
        assert(!mixed.HasChanges && mixed.Selection.ToPowerShellArguments(false) == importedArguments,
            "Custom imported restores the original expert build combination and copied arguments exactly");
        mixed.Replace(mixed.ProposeRuntimePolicy(true));
        assert(mixed.RuntimesMatch && mixed.IsBuildCustom && mixed.HasCustomRuntimeChoice,
            "confirmed runtime simplification retains the imported native choice and leaves custom build untouched");
        mixed.Replace(mixed.ProposeRuntimePolicy(false));
        assert(mixed.IsRuntimeCustom && !mixed.HasChanges
            && mixed.Selection.ToPowerShellArguments(false) == importedArguments,
            "re-enabling the runtime restores the imported native side rather than fabricating a replacement");

        var latest = new RuntimePickerState(new());
        assert(latest.GetResetFields(latest.ProposePreset(RuntimePickerPreset.WinUi)).Length == 0,
            "switching an unpinned latest preset to WinUI needs no destructive reset confirmation");
        CheckVersionMetadata(assert, latest);
        CheckRetainedDrafts(assert);

        var snippet = new Snippet
        {
            RequestId = Guid.NewGuid(), SourcePath = @"C:\repros\sample.cs",
            Xaml = "<Grid />", CSharp = "first source",
            VersionSelection = new() { WinAppSdk = "2.2" },
            ControlHost = new() { SessionId = Guid.NewGuid(), ProcessId = 42, StartTimeUtcTicks = 100 },
        };
        RuntimePickerSnapshot original = RuntimePickerSnapshot.Capture(snippet);
        var modeless = new RuntimePickerState(RuntimePickerState.GetRequestedSelection(snippet), original);
        modeless.Observe(RuntimePickerSnapshot.Capture(snippet));
        assert(!modeless.IsStale && !modeless.HasChanges, "identical toolbar updates do not stale a picker");
        modeless.SetValue(RuntimeVersionField.WinAppSdk, "invalid unfinished draft");
        snippet.CSharp = "new source with the same request ID";
        RuntimePickerSnapshot changedSource = RuntimePickerSnapshot.Capture(snippet);
        modeless.Observe(changedSource);
        assert(modeless.IsStale && modeless.HasChanges
            && modeless.Selection.WinAppSdk == "invalid unfinished draft"
            && modeless.LoadedSnapshot == original && modeless.LatestSnapshot == changedSource,
            "same-ID submitted source changes mark stale and preserve even invalid dirty drafts and baseline");
        modeless.SetValue(RuntimeVersionField.WinAppSdk, "2.2");
        assert(modeless.IsStale && !modeless.HasChanges, "reverting edits does not clear snapshot staleness");
        snippet.RequestId = Guid.NewGuid();
        snippet.VersionSelection!.WinAppSdk = "1.8";
        RuntimePickerSnapshot newest = RuntimePickerSnapshot.Capture(snippet);
        modeless.Observe(newest);
        assert(modeless.IsStale && !modeless.HasChanges && modeless.Selection.WinAppSdk == "2.2",
            "new requests do not silently replace a clean draft either");
        modeless.Reload(RuntimePickerState.GetRequestedSelection(snippet), newest);
        assert(!modeless.IsStale && !modeless.HasChanges && modeless.Selection.WinAppSdk == "1.8"
            && modeless.LoadedSnapshot == newest,
            "explicit reload adopts the newest request and establishes a new clean selection baseline");
        modeless.SetValue(RuntimeVersionField.WinAppSdk, "2.2");
        assert(modeless.HasChanges, "dirty/discard decisions compare against the reloaded baseline");
        modeless.SetValue(RuntimeVersionField.WinAppSdk, "1.8");
        assert(!modeless.HasChanges, "unchanged drafts can close directly after reload");

        snippet.RequestId = Guid.NewGuid();
        RuntimePickerSnapshot sameSourceNewId = RuntimePickerSnapshot.Capture(snippet);
        assert(newest.SourceHash == sameSourceNewId.SourceHash && newest != sameSourceNewId,
            "new request IDs are independent of submitted source hashes");
        snippet.VersionSelection!.WinUiSdk = "2.0";
        assert(sameSourceNewId != RuntimePickerSnapshot.Capture(snippet),
            "selection identity changes also stale a same-source request");
        snippet.VersionSelection!.WinUiSdk = null;
        snippet.IncludePrerelease = true;
        assert(sameSourceNewId != RuntimePickerSnapshot.Capture(snippet),
            "resolution policy changes are part of the snapshot");
        modeless.Observe(RuntimePickerSnapshot.Capture(snippet));
        assert(modeless.IsStale && modeless.LoadedSnapshot!.IncludePrerelease == false
            && modeless.LatestSnapshot!.IncludePrerelease && modeless.Selection.WinAppSdk == "1.8",
            "observing a mutated source policy retains the draft's loaded resolution policy until explicit reload");
        snippet.IncludePrerelease = false;
        snippet.SourcePath = @"C:\repros\other.cs";
        assert(sameSourceNewId != RuntimePickerSnapshot.Capture(snippet),
            "source paths are part of request identity");
        snippet.SourcePath = @"C:\repros\sample.cs";
        snippet.ControlHost!.SessionId = Guid.NewGuid();
        assert(sameSourceNewId != RuntimePickerSnapshot.Capture(snippet),
            "host session identity changes are part of the snapshot");
        snippet.ControlHost!.SessionId = sameSourceNewId.HostSessionId!.Value;
        snippet.Pair = new() { Key = "another coherent pair" };
        assert(sameSourceNewId != RuntimePickerSnapshot.Capture(snippet),
            "prepared pair identity changes are part of the snapshot");

        var legacy = new Snippet { Sdk = "base", WasdkVersion = "1.8", WinUiToken = "runtime" };
        SdkRuntimeSelection legacySelection = RuntimePickerState.GetRequestedSelection(legacy);
        assert(legacySelection.WinAppSdk == "base" && legacySelection.WinAppRuntime == "1.8"
            && legacySelection.WinUiRuntime == "runtime",
            "snapshot baseline preserves legacy IPC pinned and independent choices");
    }

    private static void CheckRetainedDrafts(Action<bool, string> assert)
    {
        var drafts = new RuntimePickerState(new()
        {
            WinAppSdk = "latest", WinAppRuntime = "1.8", WinUiRuntime = "runtime",
        });
        drafts.Replace(drafts.ProposeBuildFamily(RuntimePickerFamily.WinUi));
        assert(drafts.Selection.WinUiSdk == "" && drafts.Selection.WinAppSdk == "from-winui"
            && drafts.Selection.WinAppRuntime == "1.8" && drafts.Selection.WinUiRuntime == "runtime",
            "a first build-family visit shows a blank version and preserves the entire run side");
        drafts.SetValue(RuntimeVersionField.WinUiSdk, @"C:\drafts\WinUI SDK.nupkg");
        drafts.Replace(drafts.ProposeBuildFamily(RuntimePickerFamily.WinApp));
        assert(drafts.Selection.WinAppSdk == "latest" && drafts.Selection.WinUiSdk is null
            && !drafts.HasChanges && !drafts.IsBuildFamilyConfirmationRequired(RuntimePickerFamily.WinUi),
            "returning to saved latest restores its symbolic policy and clean baseline without a switch confirmation");
        drafts.Replace(drafts.ProposeBuildFamily(RuntimePickerFamily.WinUi));
        assert(drafts.Selection.WinUiSdk == @"C:\drafts\WinUI SDK.nupkg",
            "returning to a WinUI family restores its exact local package draft");
        drafts.SetValue(RuntimeVersionField.WinUiSdk, "2.3");
        drafts.Replace(drafts.ProposeBuildFamily(RuntimePickerFamily.WinApp));
        drafts.Replace(drafts.ProposeBuildFamily(RuntimePickerFamily.WinUi));
        assert(drafts.Selection.WinUiSdk == "2.3", "family retention includes typed partial versions");
        drafts.SetValue(RuntimeVersionField.WinUiSdk, "unfinished invalid input");
        drafts.Replace(drafts.ProposeBuildFamily(RuntimePickerFamily.WinApp));
        drafts.Replace(drafts.ProposeBuildFamily(RuntimePickerFamily.WinUi));
        assert(drafts.Selection.WinUiSdk == "unfinished invalid input",
            "family switches never replace unfinished invalid text with a default");
        drafts.SetValue(RuntimeVersionField.WinUiSdk, "2.3.4");

        drafts.Replace(drafts.ProposeRuntimeFamily(RuntimePickerFamily.WinUi));
        assert(drafts.Selection.WinAppRuntime == "from-winui" && drafts.Selection.WinUiRuntime == "",
            "a first WinUI native-family visit creates an atomic dependency-led, empty-version draft");
        drafts.SetValue(RuntimeVersionField.WinUiRuntime, @"C:\drafts\WinUI Runtime.nupkg");
        drafts.Replace(drafts.ProposeRuntimeFamily(RuntimePickerFamily.WinApp));
        assert(drafts.Selection.WinAppRuntime == "1.8" && drafts.Selection.WinUiRuntime == "runtime"
            && drafts.Selection.WinAppSdk == "from-winui" && drafts.Selection.WinUiSdk == "2.3.4",
            "runtime switches restore their own family and preserve both build fields");
        drafts.Replace(drafts.ProposeRuntimeFamily(RuntimePickerFamily.WinUi));
        assert(drafts.Selection.WinUiRuntime == @"C:\drafts\WinUI Runtime.nupkg",
            "native-family retention includes exact local paths");
        drafts.Replace(drafts.ProposeRuntimePolicy(true));
        drafts.Replace(drafts.ProposeBuildFamily(RuntimePickerFamily.WinApp));
        drafts.Replace(drafts.ProposeRuntimePolicy(false));
        assert(drafts.Selection.WinAppSdk == "latest" && drafts.Selection.WinAppRuntime == "from-winui"
            && drafts.Selection.WinUiRuntime == @"C:\drafts\WinUI Runtime.nupkg",
            "runtime on-off and intervening build switches restore the last independent family intact");

        var freshWinui = new RuntimePickerState(new() { WinAppSdk = "from-winui", WinUiSdk = "2.3.4" });
        SdkRuntimeSelection freshNative = freshWinui.ProposeRuntimePolicy(false);
        assert(freshNative.WinAppRuntime == "from-winui" && freshNative.WinUiRuntime == ""
            && freshNative.WinUiSdk == "2.3.4",
            "first enabling a runtime for WinUI does not pretend the build version was explicitly chosen for native use");
        freshWinui.Replace(freshNative);
        bool isEmptyNativeRejected = false;
        try { _ = freshWinui.Selection.Normalize(); }
        catch (ArgumentException) { isEmptyNativeRejected = true; }
        assert(isEmptyNativeRejected, "an empty new runtime package cannot produce a saveable normalized selection");

        var replacement = new Snippet
        {
            RequestId = Guid.NewGuid(), Xaml = "<Grid />",
            VersionSelection = new() { WinAppSdk = "2.2.0" },
        };
        drafts.Reload(RuntimePickerState.GetRequestedSelection(replacement), RuntimePickerSnapshot.Capture(replacement));
        assert(!drafts.HasChanges && !drafts.IsStale && !drafts.HasCustomBuildChoice && !drafts.HasCustomRuntimeChoice
            && drafts.Selection.WinAppSdk == "2.2.0",
            "explicit reload establishes the newest baseline and discards all prior family caches");
        assert(drafts.ProposeBuildFamily(RuntimePickerFamily.WinUi).WinUiSdk == ""
            && drafts.ProposeRuntimePolicy(false).WinAppRuntime == "",
            "reload never resurrects discarded WinUI or independent runtime drafts");
    }

    private static void CheckVersionMetadata(Action<bool, string> assert, RuntimePickerState latest)
    {
        PackageVersionInfo[] metadata =
        [
            new("2.9.0", new DateTimeOffset(2025, 11, 1, 0, 0, 0, TimeSpan.Zero)),
            new("2.10.0", new DateTimeOffset(2025, 10, 1, 0, 30, 0, TimeSpan.FromHours(2))),
            new("3.0.0-preview.2", new DateTimeOffset(2025, 12, 1, 0, 0, 0, TimeSpan.Zero)),
            new("2.10.0", null),
            new("1.0.0", null),
            new("not a package version", null),
        ];
        RuntimeVersionOption[] options = RuntimeVersionLabels.CreateOptions(metadata,
            CultureInfo.GetCultureInfo("en-US"), "MMMM yyyy", "{0} ({1})",
            "{0} (latest stable)", "{0} (latest stable; {1})");
        assert(options.Select(option => option.Version).SequenceEqual(
                ["3.0.0-preview.2", "2.10.0", "2.9.0", "1.0.0"]),
            "metadata options use NuGet numeric ordering, deduplicate identities and reject invalid feed versions");
        assert(options.Single(option => option.Version == "2.10.0").Label == "2.10.0 (latest stable; September 2025)"
            && options.Single(option => option.Version == "2.9.0").Label == "2.9.0 (November 2025)",
            "only the maximum stable version is marked latest, with a release month from the UTC publication timestamp");
        assert(options.Single(option => option.Version == "3.0.0-preview.2").Label == "3.0.0-preview.2 (December 2025)"
            && options.Single(option => option.Version == "1.0.0").Label == "1.0.0",
            "prereleases are never labelled latest stable and missing publication dates are not fabricated");
        RuntimeVersionOption[] stableOnly = RuntimeVersionLabels.CreateOptions(
            metadata.Where(item => !RuntimeVersionLabels.IsPrerelease(item.Version)), CultureInfo.GetCultureInfo("en-US"),
            "MMMM yyyy", "{0} ({1})", "{0} (latest stable)", "{0} (latest stable; {1})");
        assert(stableOnly.Single(option => option.Version == "2.10.0").Label == options[1].Label
            && RuntimeVersionLabels.ResolveLatest(metadata, true) == "3.0.0-preview.2",
            "hiding prerelease suggestions does not relabel the stable maximum or change the saved latest resolution policy");
        RuntimeVersionOption[] undated = RuntimeVersionLabels.CreateOptions([new("2.3.4", null)],
            CultureInfo.GetCultureInfo("en-US"), "MMMM yyyy", "{0} ({1})",
            "{0} (latest stable)", "{0} (latest stable; {1})");
        assert(undated.Single().Label == "2.3.4 (latest stable)" && undated.Single().Version == "2.3.4",
            "legacy undated metadata still marks the concrete latest stable version without a fake date");
        DateTimeOffset priorityDate = new(2025, 10, 4, 0, 0, 0, TimeSpan.Zero);
        PackageVersionInfo[] priority = RuntimeVersionLabels.OrderVersions(
        [
            new("2.3.4", null),
            new("2.3.4", priorityDate),
            new("2.3.3", priorityDate),
            new("2.3.3", priorityDate.AddMonths(1)),
        ]);
        assert(priority[0].Version == "2.3.4" && priority[0].Published is null
            && priority[1].Version == "2.3.3" && priority[1].Published == priorityDate,
            "duplicate versions preserve the first source's publication date, even when it is null");
        RuntimeVersionOption[] localized = RuntimeVersionLabels.CreateOptions(
            [new("2.3.4", new DateTimeOffset(2025, 10, 4, 0, 0, 0, TimeSpan.Zero))],
            CultureInfo.GetCultureInfo("fr-FR"), "MMMM yyyy", "{0} ({1})",
            "{0} (stable)", "{0} (stable; {1})");
        assert(localized.Single().Label == "2.3.4 (stable; octobre 2025)",
            "month/year labels use the supplied UI culture and localized formats");

        string? stable = RuntimeVersionLabels.ResolveLatest(metadata, false);
        string? includingPrerelease = RuntimeVersionLabels.ResolveLatest(metadata, true);
        assert(stable == "2.10.0" && includingPrerelease == "3.0.0-preview.2"
            && latest.Selection.WinAppSdk == "latest" && !latest.HasChanges,
            "concrete latest suggestions honor the saved resolution policy without changing symbolic draft or baseline");
        assert(RuntimeVersionLabels.ResolveLatest([], false) is null
            && RuntimeVersionLabels.ResolveLatest([new("3.0.0-preview.2", null)], false) is null
            && latest.Selection.WinAppSdk == "latest" && !latest.HasChanges,
            "unresolved latest has no invented selectable option and leaves the saved policy unchanged");
        assert(options.All(option => option.Version != "latest" && option.Label is not ("Latest stable" or "Latest including prereleases")),
            "suggestions contain only concrete package identities, never a standalone latest policy");
        string concrete = RuntimeVersionLabels.ParseEntry("  " + options[1].Label + "  ", options);
        latest.SetValue(RuntimeVersionField.WinAppSdk, concrete);
        string arguments = latest.Selection.ToPowerShellArguments(false);
        assert(concrete == "2.10.0" && latest.HasChanges && arguments.Contains("2.10.0")
            && !arguments.Contains("latest stable") && !arguments.Contains("September"),
            "explicitly choosing an annotated version pins only the plain literal in copied arguments and headers");
        assert(RuntimeVersionLabels.ParseEntry(" 2.7 ", options) == " 2.7 "
            && RuntimeVersionLabels.ParseEntry("2.7.0-not-yet-listed", options) == "2.7.0-not-yet-listed"
            && RuntimeVersionLabels.ParseEntry(@"C:\Private build\WinUI.nupkg", options) == @"C:\Private build\WinUI.nupkg"
            && RuntimeVersionLabels.ParseEntry("", options) == "",
            "label parsing preserves typed partial, unknown, local and invalid empty draft text");

        PackageVersionInfo[] modern = RunnerControlClient.GetVersionMetadata(new()
        {
            VersionMetadata = metadata, Versions = ["ignored-legacy-version"],
        });
        PackageVersionInfo[] legacy = RunnerControlClient.GetVersionMetadata(new() { Versions = ["2.3.4", "2.3.5"] });
        assert(ReferenceEquals(modern, metadata)
            && legacy.Select(item => item.Version).SequenceEqual(["2.3.4", "2.3.5"])
            && legacy.All(item => item.Published is null)
            && RunnerControlClient.GetVersionMetadata(new()).Length == 0,
            "Runner client uses modern metadata and converts absent legacy metadata to honest null publication dates");
    }
}
