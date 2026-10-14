using System.Text.Json;
using ReproStudio.Shared;
using ReproStudio_Runner.Services;

namespace ReproStudio.Tests;

internal static class EditorPreferenceChecks
{
    public static async Task RunAsync(string folder, Action<bool, string> assert)
    {
        string prefsPath = RunnerPreferences.GetPath(folder);
        RunnerPreferences missing = RunnerPreferences.Load(prefsPath);
        assert(!missing.IsPinned && missing.Editor.Kind == RunnerEditorPreferences.VsCode,
            "missing preferences default to unpinned and stable VS Code");
        assert(missing.Editor.ExecutablePath is null && missing.Editor.Arguments.SequenceEqual(new[] { "{file}" }),
            "editor defaults contain no shell, script or command shim");
        foreach (string legacy in new[] { "{}", "{\"isPinned\":true}", "{\"IsPinned\":true,\"futureSetting\":42}" })
        {
            File.WriteAllText(prefsPath, legacy);
            RunnerPreferences preferences = RunnerPreferences.Load(prefsPath);
            assert(preferences.IsPinned == legacy.Contains("true") && preferences.Editor.Kind == RunnerEditorPreferences.VsCode,
                "legacy pin-only preferences retain the stable editor default: " + legacy);
        }

        string code = Path.Combine(folder, "Code.exe");
        string customExe = Path.Combine(folder, "My Editor.exe");
        // Fixtures are inspected only. These fake executables must never be launched.
        File.WriteAllText(code, "contract fixture, not an executable");
        File.WriteAllText(customExe, "contract fixture, not an executable");
        string special = Path.Combine(folder, "space # % \u03bb & $(nope) !^;'.cs");
        var stable = CodeEditor.CreateStartInfo(code, special);
        assert(stable.FileName == code && !stable.UseShellExecute && stable.Arguments.Length == 0
            && stable.ArgumentList.SequenceEqual(new[] { "--new-window", "--", special }),
            "stable Code.exe gets new-window, --, and the exact literal source path, without a shell");
        assert(!stable.ArgumentList.Contains("--reuse-window"), "stable VS Code never requests a reused window");
        assert(CodeEditor.ButtonLabel(new RunnerEditorPreferences()) == "Open in VS Code",
            "stable editor has a matching Open button label");

        var custom = new RunnerEditorPreferences
        {
            Kind = RunnerEditorPreferences.Custom,
            ExecutablePath = customExe,
            Arguments = ["--new-window", "--", "{file}", "  surrounding spaces  ", "\"literal quotes\"", "$env:PATH & $(nope) %PATH%", ""],
        };
        var start = CodeEditor.CreateStartInfo(custom, special);
        assert(start.FileName == customExe && !start.UseShellExecute && start.Arguments.Length == 0
            && start.ArgumentList.SequenceEqual(new[] { "--new-window", "--", special, "  surrounding spaces  ",
                "\"literal quotes\"", "$env:PATH & $(nope) %PATH%", "" }),
            "custom editor substitutes one literal file argument and preserves spaces, quotes, metacharacters and empty arguments");
        assert(custom.Arguments[2] == "{file}", "launch argument substitution does not mutate stored configuration");
        assert(CodeEditor.ButtonLabel(custom) == "Open in My Editor" && CodeEditor.Describe(custom).Contains(customExe),
            "custom editor label and diagnostic description identify the selected executable");

        Throws<InvalidOperationException>(() => CodeEditor.CreateStartInfo(code, "relative.cs"),
            "relative original source paths are rejected");
        Throws<FileNotFoundException>(() => CodeEditor.Open(special, custom),
            "missing original source fails before any launch");
        Throws<ArgumentException>(() => CodeEditor.Validate(new RunnerEditorPreferences { Kind = "other" }),
            "unknown editor selection is explicitly rejected");
        Throws<ArgumentException>(() => CodeEditor.Validate(null), "null editor is rejected, not defaulted");
        Throws<ArgumentException>(() => CodeEditor.Validate(new RunnerEditorPreferences { Arguments = null! }),
            "null arguments are explicitly rejected");
        Throws<ArgumentException>(() => CodeEditor.Validate(new RunnerEditorPreferences { Arguments = [null!] }),
            "null argument entry is explicitly rejected");
        Throws<ArgumentException>(() => CodeEditor.Validate(new RunnerEditorPreferences { Arguments = ["--reuse-window", "{file}"] }),
            "stable editor arguments cannot silently override new-window behavior");
        Throws<ArgumentException>(() => CodeEditor.Validate(new RunnerEditorPreferences { ExecutablePath = customExe }),
            "stable editor cannot silently substitute a custom executable");
        foreach (string? invalidExe in new[] { null, "", "editor.exe", "\"C:\\Editor.exe\"", code + ".cmd", code + ".ps1" })
        {
            Throws<ArgumentException>(() => CodeEditor.Validate(Custom(invalidExe, ["{file}"])),
                "custom executable requires an unquoted absolute .exe path: " + invalidExe);
        }
        Throws<FileNotFoundException>(() => CodeEditor.Validate(Custom(customExe + ".missing.exe", ["{file}"])),
            "missing custom executable is explicitly rejected");
        foreach (string host in new[] { "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe", "mshta.exe", "bash.exe", "sh.exe", "wsl.exe" })
        {
            Throws<ArgumentException>(() => CodeEditor.Validate(Custom(Path.Combine(folder, host), ["{file}"])),
                "custom editor rejects shell or script host " + host);
        }
        foreach (string[] invalidArguments in new string[][]
        {
            [], ["--new-window"], ["{file}", "{file}"], ["--file={file}"], ["\"{file}\""],
            ["{file}", "--file={file}"], ["{file}", "two\nlines"], ["{file}", "two\rlines"], ["{file}", "NUL\0"],
        })
        {
            Throws<ArgumentException>(() => CodeEditor.Validate(Custom(customExe, invalidArguments)),
                "invalid custom argument shape is rejected: " + string.Join(" | ", invalidArguments));
        }
        string insiders = Path.Combine(folder, "Code - Insiders.exe");
        File.WriteAllText(insiders, "contract fixture");
        Throws<ArgumentException>(() => CodeEditor.CreateStartInfo(insiders, special),
            "stable editor cannot use the Insiders executable");
        string source = Path.Combine(folder, "editor-source.cs");
        File.WriteAllText(source, "class Repro {}");
        Throws<ArgumentException>(() => CodeEditor.Open(source, Custom("code.cmd", ["{file}"])),
            "invalid editor configuration is rejected before a real launch");

        RunnerPreferences.UpdatePinned(prefsPath, true);
        RunnerPreferences.UpdateEditor(prefsPath, custom);
        RunnerPreferences stale = RunnerPreferences.Load(prefsPath);
        RunnerPreferences.UpdatePinned(prefsPath, false);
        RunnerPreferences.UpdateEditor(prefsPath, stale.Editor);
        RunnerPreferences current = RunnerPreferences.Load(prefsPath);
        assert(!current.IsPinned && SameEditor(current.Editor, custom),
            "saving an editor from a stale Runner preserves another Runner's newer pin");
        RunnerPreferences.UpdateEditor(prefsPath, new RunnerEditorPreferences());
        RunnerPreferences.UpdatePinned(prefsPath, stale.IsPinned);
        current = RunnerPreferences.Load(prefsPath);
        assert(current.IsPinned && current.Editor.Kind == RunnerEditorPreferences.VsCode,
            "saving pin from a stale Runner preserves another Runner's newer editor");
        RunnerPreferences.UpdatePinned(prefsPath, false);
        await Task.WhenAll(Enumerable.Range(0, 20).SelectMany(index => new[]
        {
            Task.Run(() => RunnerPreferences.UpdatePinned(prefsPath, true)),
            Task.Run(() => RunnerPreferences.UpdateEditor(prefsPath, Custom(customExe, ["--runner-" + index, "{file}"]))),
        }));
        current = RunnerPreferences.Load(prefsPath);
        assert(current.IsPinned && current.Editor.ExecutablePath == customExe
            && current.Editor.Arguments.Length == 2 && current.Editor.Arguments[0].StartsWith("--runner-")
            && current.Editor.Arguments[1] == "{file}",
            "concurrent independent pin/editor updates preserve both settings under the file lease");
        RunnerPreferences.UpdatePinned(prefsPath, false);
        Task update;
        using (var lease = new FileStream(prefsPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            update = Task.Run(() => RunnerPreferences.UpdateEditor(prefsPath, custom));
            await Task.Delay(150);
            assert(!update.IsCompleted, "editor update honors an independently held preference lease");
            // Simulate a different Runner's update while it owns the same lease.
            File.WriteAllText(prefsPath, "{\"isPinned\":true}");
        }
        await update;
        current = RunnerPreferences.Load(prefsPath);
        assert(current.IsPinned && SameEditor(current.Editor, custom),
            "waiting editor update reads fresh pin only after acquiring the preference lease");
        custom.Arguments[0] = "caller mutated";
        assert(RunnerPreferences.Load(prefsPath).Editor.Arguments[0] == "--new-window",
            "saved editor arguments are independent of the caller's mutable array");

        foreach (string malformed in new[]
        {
            "not json", "null", "[]", "{\"editor\":null}", "{\"editor\":{\"kind\":null}}",
            "{\"editor\":{\"arguments\":null}}", "{\"editor\":{\"arguments\":[null]}}",
            "{\"editor\":{\"arguments\":\"not a list\"}}", "{\"isPinned\":\"yes\"}",
        })
        {
            File.WriteAllText(prefsPath, malformed);
            Throws<JsonException>(() => RunnerPreferences.Load(prefsPath), "malformed preferences are visible: " + malformed);
            Throws<JsonException>(() => RunnerPreferences.UpdatePinned(prefsPath, true),
                "pin save cannot silently overwrite malformed preferences");
            Throws<JsonException>(() => RunnerPreferences.UpdateEditor(prefsPath, new RunnerEditorPreferences()),
                "editor save cannot silently overwrite malformed preferences");
            assert(File.ReadAllText(prefsPath) == malformed, "failed updates preserve malformed bytes for repair");
        }
        File.WriteAllText(prefsPath, "{\"editor\":{\"kind\":\"unknown\"}}");
        Throws<ArgumentException>(() => CodeEditor.Validate(RunnerPreferences.Load(prefsPath).Editor),
            "unknown persisted editor is not converted to a success-shaped stable default");
        File.WriteAllText(prefsPath, "{\"isPinned\":false}");
        RunnerPreferences.UpdateEditor(prefsPath, Custom(customExe, ["{file}"]));
        string before = File.ReadAllText(prefsPath);
        File.SetAttributes(prefsPath, FileAttributes.ReadOnly);
        try
        {
            Throws<UnauthorizedAccessException>(() => RunnerPreferences.UpdatePinned(prefsPath, true),
                "unwritable pin preference is not silently accepted");
            Throws<UnauthorizedAccessException>(() => RunnerPreferences.UpdateEditor(prefsPath, new RunnerEditorPreferences()),
                "unwritable editor preference is not silently accepted");
            assert(File.ReadAllText(prefsPath) == before, "failed pin and editor writes preserve the saved preference bytes");
        }
        finally { File.SetAttributes(prefsPath, FileAttributes.Normal); }
        Throws<ArgumentException>(() => RunnerPreferences.Load("relative.json"), "relative preference reads are rejected");
        Throws<ArgumentException>(() => RunnerPreferences.UpdatePinned("relative.json", true), "relative preference writes are rejected");
        Throws<UnauthorizedAccessException>(() => RunnerPreferences.Load(folder), "inaccessible preference reads are surfaced");
        assert(!Directory.EnumerateFiles(folder, "runner-preferences.json.tmp-*").Any(),
            "failed atomic preference writes do not leave partial files");

        RunnerEditorPreferences Custom(string? executable, string[] arguments) => new()
        {
            Kind = RunnerEditorPreferences.Custom,
            ExecutablePath = executable,
            Arguments = arguments,
        };

        bool SameEditor(RunnerEditorPreferences left, RunnerEditorPreferences right) =>
            left.Kind == right.Kind && left.ExecutablePath == right.ExecutablePath && left.Arguments.SequenceEqual(right.Arguments);

        void Throws<T>(Action action, string name) where T : Exception
        {
            try { action(); }
            catch (T) { assert(true, name); return; }
            throw new Exception("FAIL: " + name + " (no expected exception)");
        }
    }
}
