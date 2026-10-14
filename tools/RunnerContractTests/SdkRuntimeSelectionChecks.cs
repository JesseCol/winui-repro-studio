using System.Text;
using ReproStudio.Shared;
using ReproStudio_Cli;
using ReproStudio_Runner.Services;

namespace ReproStudio.Tests;

internal static class SdkRuntimeSelectionChecks
{
    public static async Task RunAsync(string folder, Action<bool, string> assert)
    {
        var selection = new SdkRuntimeSelection
        {
            WinAppSdk = "2.4.1-experimental",
            WinUiSdk = Path.Combine(folder, "private-sdk.nupkg"),
            WinAppRuntime = "2.2.0",
            WinUiRuntime = "3.0.0-dev",
        };
        selection.Validate();
        const string body = "// repro: preserve me\r\n\r\nclass Repro {\r\n// winui-sdk: body\r\n}\r\n";
        string original = "// WASDK: 1.0.0\r\n// winui-runtime: old\r\n// sdk: base\r\n"
            + "// winappsdk: old\r\n// winui-sdk: old\r\n// winapp-runtime: old\r\n// winui: old\r\n" + body;
        string rewritten = RuntimeHeaderEdit.Rewrite(original, selection);
        assert(rewritten == "// winappsdk: 2.4.1-experimental\r\n"
            + "// winui-sdk: " + selection.WinUiSdk + "\r\n"
            + "// winapp-runtime: 2.2.0\r\n// winui-runtime: 3.0.0-dev\r\n" + body,
            "four choices replace every alias and preserve unrelated bytes");
        assert(RuntimeHeaderEdit.Rewrite(rewritten, selection) == rewritten, "four-choice rewrite is idempotent");
        ParsedSnippetFile parsed = SnippetFileParser.Parse(rewritten);
        assert(parsed.Sdk == selection.WinAppSdk && parsed.SdkWinUiToken == selection.WinUiSdk
            && parsed.WasdkVersion == selection.WinAppRuntime && parsed.WinUiToken == selection.WinUiRuntime,
            "four canonical headers parse independently");
        parsed = SnippetFileParser.Parse("// sdk: base\n// winappsdk: match\n// wasdk: 2.2.0\n// winapp-runtime: 9.0.0\nclass Repro {}");
        assert(parsed.Sdk == "base" && parsed.WasdkVersion == "2.2.0", "legacy aliases preserve first-header-wins ordering");
        parsed = SnippetFileParser.Parse("// winappsdk: match\n// sdk: base\n// winapp-runtime: default\n"
            + "// wasdk: 9.0.0\n// winui-sdk: default\n// winui-runtime: default\nclass Repro {}");
        assert(parsed.Sdk == "match" && parsed.WasdkVersion is null
            && parsed.SdkWinUiToken is null && parsed.WinUiToken is null, "canonical defaults override later legacy aliases");
        assert(RuntimeHeaderEdit.Rewrite(rewritten, new SdkRuntimeSelection()).StartsWith(
            "// winappsdk: latest\r\n// winui-sdk: default\r\n// winapp-runtime: match\r\n// winui-runtime: match\r\n"),
            "reset choices persist explicit defaults");

        foreach (Encoding encoding in new Encoding[] { new UTF8Encoding(true, true), new UnicodeEncoding(false, true, true) })
        {
            string source = Path.Combine(folder, "four-choices.cs");
            File.WriteAllBytes(source, [.. encoding.GetPreamble(), .. encoding.GetBytes(original)]);
            RuntimeHeaderEdit.Read(source).Commit(source, selection);
            assert(File.ReadAllBytes(source).SequenceEqual(
                [.. encoding.GetPreamble(), .. encoding.GetBytes(rewritten)]), "four-choice commit preserves " + encoding.WebName);
            RuntimeHeaderEdit snapshot = RuntimeHeaderEdit.Read(source);
            File.WriteAllText(source, "class EditorChange {}");
            Reject<IOException>(() => snapshot.Commit(source, selection), "four-choice commit rejects stale source");
            assert(File.ReadAllText(source) == "class EditorChange {}", "stale four-choice commit preserves editor changes");
        }
        Reject<ArgumentException>(() => new SdkRuntimeSelection { WinAppSdk = "base", WinUiSdk = "3.0.0" }.Validate(),
            "bundled API plus WinUI SDK override rejected");
        Reject<ArgumentException>(() => RuntimeHeaderEdit.Rewrite("", new SdkRuntimeSelection { WinUiSdk = "3.0.0\n// injected: yes" }),
            "SDK WinUI header injection rejected");
        Reject<ArgumentException>(() => new SdkRuntimeSelection { WinUiSdk = "relative.nupkg" }.Validate(),
            "UI local WinUI SDK path must be absolute");
        Reject<ArgumentException>(() => new SdkRuntimeSelection { WinAppRuntime = "bad" }.Validate(),
            "invalid runtime choice rejected");
        Reject<ArgumentException>(() => new SdkRuntimeSelection { WinAppSdk = "from-winui" }.Validate(),
            "WinUI-first selection requires a WinUI SDK package");
        Reject<ArgumentException>(() => new SdkRuntimeSelection { WinAppSdk = "from-winui", WinUiSdk = "default" }.Validate(),
            "included WinUI cannot select its own parent SDK");
        foreach (string token in new[] { "default", "match", "runtime" })
            Reject<ArgumentException>(() => new SdkRuntimeSelection
            {
                WinAppRuntime = "from-winui", WinUiRuntime = token,
            }.Validate(), "native from-winui requires an explicit package rather than " + token);
        Reject<ArgumentException>(() => new SdkRuntimeSelection { WinAppRuntime = "from-winui" }.Validate(),
            "native from-winui cannot omit its WinUI Runtime root");

        assert(CliOptions.TryParse(["--winappsdk", "2.4.1-experimental", "--winui-sdk", "sdk.nupkg",
            "--winapp-runtime", "2.2.0", "--winui-runtime", "runtime.nupkg"], out var options, out _)
            && options.Sdk == selection.WinAppSdk && options.SdkWinUi == "sdk.nupkg"
            && options.Wasdk == selection.WinAppRuntime && options.WinUi == "runtime.nupkg", "four canonical CLI flags");
        assert(CliOptions.TryParse(["--sdk", "base", "--wasdk", "2.2", "--winui", "3.0.0-dev"], out options, out _)
            && options.Sdk == "base" && options.Wasdk == "2.2" && options.WinUi == "3.0.0-dev", "legacy CLI aliases retained");
        assert(!CliOptions.TryParse(["--winui-sdk"], out _, out _), "missing WinUI SDK value rejected");
        assert(CliOptions.TryParse(["--winui-sdk", "default"], out options, out _) && options.SdkWinUi == "default",
            "explicit CLI WinUI SDK reset overrides source selection");

        string quotedPackage = Path.Combine(folder, "O'Brien $(not-a-command) [sdk]; #.nupkg");
        var winUiFirst = new SdkRuntimeSelection { WinAppSdk = "from-winui", WinUiSdk = quotedPackage };
        var independentWinUi = new SdkRuntimeSelection
        {
            WinAppSdk = "from-winui", WinUiSdk = "2.4.0",
            WinAppRuntime = "FROM-WINUI", WinUiRuntime = quotedPackage,
        };
        independentWinUi.Validate();
        var nativeRestored = SdkRuntimeSelection.FromSource(
            SnippetFileParser.Parse(RuntimeHeaderEdit.Rewrite(body, independentWinUi)), Path.Combine(folder, "native-first.cs"));
        assert(nativeRestored.WinAppSdk == "from-winui" && nativeRestored.WinUiSdk == "2.4.0"
            && nativeRestored.WinAppRuntime == "from-winui" && nativeRestored.WinUiRuntime == quotedPackage,
            "independent WinUI build and runtime dependencies round-trip through canonical source headers");
        string winUiFirstHeaders = RuntimeHeaderEdit.Rewrite(body, winUiFirst);
        var restored = SdkRuntimeSelection.FromSource(SnippetFileParser.Parse(winUiFirstHeaders), Path.Combine(folder, "winui-first.cs"));
        assert(restored.WinAppSdk == "from-winui" && restored.WinUiSdk == quotedPackage
            && restored.WinAppRuntime == "match" && restored.WinUiRuntime == "match",
            "WinUI-first headers retain their dependency policy and matching runtimes");
        assert(CliOptions.Usage.Contains("--winappsdk <ver|latest|from-winui|match|base>")
            && CliOptions.Usage.Contains("from-winui uses the --winui-sdk package's dependencies."),
            "CLI help exposes the same WinUI-first dependency choice as the picker");
        string copy = winUiFirst.ToPowerShellArguments();
        assert(copy == "--winappsdk from-winui --winui-sdk '"
            + quotedPackage.Replace("'", "''", StringComparison.Ordinal)
            + "' --winapp-runtime match --winui-runtime match",
            "copied PowerShell arguments quote paths literally, including apostrophes and shell metacharacters");
        foreach (SdkRuntimeSelection choice in new[]
        {
            new SdkRuntimeSelection(), winUiFirst, selection, independentWinUi.Normalize(),
            new SdkRuntimeSelection { WinAppSdk = "2.4.0", WinAppRuntime = "2.2.0", WinUiRuntime = "runtime" },
        })
        {
            assert(CliOptions.TryParse(choice.ToCommandLineArguments(includePrerelease: true), out options, out _)
                && options.Prerelease, "generated version arguments parse with their prerelease policy");
            var conflictingHeaders = SnippetFileParser.Parse(
                "// winappsdk: 9.9.9\n// winui-sdk: 9.9.9\n// winapp-runtime: 9.9.9\n// winui-runtime: 9.9.9\nclass Repro {}");
            var effective = SdkRuntimeSelection.FromSource(conflictingHeaders, Path.Combine(folder, "copy.cs"),
                options.Sdk, options.SdkWinUi, options.Wasdk, options.WinUi);
            assert(effective.ToCommandLineArguments().SequenceEqual(choice.ToCommandLineArguments()),
                "copied arguments reproduce all four choices even over conflicting source headers");
        }
        assert(new SdkRuntimeSelection().ToPowerShellArguments(includePrerelease: true).EndsWith(" --prerelease", StringComparison.Ordinal),
            "copied latest choice preserves the host's prerelease resolution policy");

        string renderPath = Path.Combine(folder, "four-choices-request.json");
        var snippet = new Snippet
        {
            ControlHost = new RunnerControlHost(), RequestId = Guid.NewGuid(),
            SdkWinUiToken = selection.WinUiSdk, IncludePrerelease = true,
        };
        SnippetIo.WriteAtomic(renderPath, snippet);
        assert(SnippetIo.TryRead(renderPath)?.SdkWinUiToken == selection.WinUiSdk
            && SnippetIo.TryRead(renderPath)?.IncludePrerelease == true, "WinUI SDK and resolution policy survive snippet IPC");
        var client = new RunnerControlClient(renderPath);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task<RunnerControlResponse> pending = client.SendAsync(
            snippet, "apply", "wasdk", false, null, deadline.Token, selection: selection);
        RunnerControlRequest? command;
        while ((command = RunnerControlIo.ReadRequest(renderPath)) is null) await Task.Delay(10, deadline.Token);
        assert(command.Selection?.WinAppSdk == selection.WinAppSdk && command.Selection.WinUiSdk == selection.WinUiSdk
            && command.Selection.WinAppRuntime == selection.WinAppRuntime && command.Selection.WinUiRuntime == selection.WinUiRuntime,
            "four independent choices survive control IPC");
        RunnerControlIo.WriteResponse(renderPath, new RunnerControlResponse
        {
            Id = command.Id, SessionId = snippet.ControlHost.SessionId, IsRestarting = true,
        });
        assert((await pending).IsRestarting, "four-choice apply accepts correlated restart response");
        Task<RunnerControlResponse> listing = client.SendAsync(snippet, "list", "winui", false, null, deadline.Token);
        while ((command = RunnerControlIo.ReadRequest(renderPath)) is null || command.Operation != "list")
            await Task.Delay(10, deadline.Token);
        var publication = new DateTimeOffset(2025, 10, 15, 12, 0, 0, TimeSpan.Zero);
        RunnerControlIo.WriteResponse(renderPath, new RunnerControlResponse
        {
            Id = command.Id, SessionId = snippet.ControlHost.SessionId,
            Versions = ["2.4.0", "2.2.0"],
            VersionMetadata = [new("2.4.0", publication), new("2.2.0", null)],
        });
        RunnerControlResponse metadataResponse = await listing;
        assert(metadataResponse.Versions.SequenceEqual(["2.4.0", "2.2.0"])
            && metadataResponse.VersionMetadata.SequenceEqual([new PackageVersionInfo("2.4.0", publication), new("2.2.0", null)]),
            "publication metadata and legacy version identities survive correlated control IPC");
        var detailsTask = client.ListVersionDetailsAsync(snippet, "winui", false, deadline.Token);
        Guid previousListing = command.Id;
        while ((command = RunnerControlIo.ReadRequest(renderPath)) is null || command.Id == previousListing)
            await Task.Delay(10, deadline.Token);
        const string dateWarning = "Dates unavailable; version identities are still available.";
        RunnerControlIo.WriteResponse(renderPath, new RunnerControlResponse
        {
            Id = command.Id, SessionId = snippet.ControlHost.SessionId,
            Versions = ["2.4.0"],
            VersionMetadata = [new("2.4.0", null)],
            VersionMetadataWarning = dateWarning,
        });
        var details = await detailsTask;
        assert(details.Versions.SequenceEqual([new PackageVersionInfo("2.4.0", null)]) && details.Warning == dateWarning,
            "optional date lookup failures preserve version identities and explicitly reach the client");

        void Reject<T>(Action action, string name) where T : Exception
        {
            try { action(); }
            catch (T) { assert(true, name); return; }
            assert(false, name);
        }
    }
}
