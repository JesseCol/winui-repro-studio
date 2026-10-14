using ReproStudio.Shared;

namespace ReproStudio.Tests;

internal static class PayloadChecks
{
    public static void Run(string folder, Action<bool, string> assert)
    {
        string source = Path.Combine(folder, "native build output");
        Directory.CreateDirectory(source);
        string dll = Path.Combine(source, "Microsoft.ui.xaml.dll");
        byte[] original = [0x4d, 0x5a, 1, 2, 3];
        File.WriteAllBytes(dll, original);
        File.Copy(typeof(Snippet).Assembly.Location, Path.Combine(source, "managed-sibling.dll"));
        string sibling = Path.Combine(source, "unrelated-output.bin");
        File.WriteAllText(sibling, "unrelated build output");
        string themes = Path.Combine(source, "Microsoft.UI.Xaml");
        Directory.CreateDirectory(themes);
        File.WriteAllText(Path.Combine(themes, "theme.bin"), "theme");
        File.WriteAllText(Path.Combine(source, "README.md"), "instructions");

        RunnerPayload payload = RunnerPayload.FromFile(dll);
        assert(payload.Directory == source, "direct DLL stores the absolute source directory");
        assert(payload.RelativePaths.SequenceEqual(new[] { "Microsoft.ui.xaml.dll" }),
            "direct DLL selects exactly that filename, not siblings or subfolders");
        File.WriteAllText(sibling, "changed unrelated build output");
        assert(RunnerPayload.FromFile(dll).Fingerprint == payload.Fingerprint,
            "unrelated build output does not change direct DLL selection");

        string cached = Path.Combine(folder, "cached payload");
        Directory.CreateDirectory(cached);
        File.WriteAllText(Path.Combine(cached, "keep.bin"), "untouched");
        string cachedDll = Path.Combine(cached, "Microsoft.ui.xaml.dll");
        File.WriteAllBytes(cachedDll, [0]);
        payload.ApplyTo(cached);
        assert(File.ReadAllBytes(cachedDll).SequenceEqual(original),
            "direct DLL copies into the runner root without renaming");
        assert(!File.Exists(Path.Combine(cached, "managed-sibling.dll"))
            && !File.Exists(Path.Combine(cached, "unrelated-output.bin"))
            && !Directory.Exists(Path.Combine(cached, "Microsoft.UI.Xaml")),
            "direct DLL overlay excludes sibling build outputs and resources");
        assert(File.ReadAllText(Path.Combine(cached, "keep.bin")) == "untouched",
            "direct DLL overlay leaves unrelated runner files untouched");
        assert(RunnerPayload.Matches(cached, payload), "direct DLL snapshot has a matching payload stamp");

        File.WriteAllBytes(dll, [0x4d, 0x5a, 4, 5, 6, 7]);
        RunnerPayload updated = RunnerPayload.FromFile(dll);
        assert(updated.Fingerprint != payload.Fingerprint, "rebuilt selected DLL changes the launch fingerprint");
        assert(!RunnerPayload.Matches(cached, updated), "rebuilt DLL does not match the old snapshot");
        assert(File.ReadAllBytes(cachedDll).SequenceEqual(original), "source rebuild does not mutate the cached DLL");
        string refreshed = Path.Combine(folder, "refreshed payload");
        Directory.CreateDirectory(refreshed);
        updated.ApplyTo(refreshed);
        assert(File.ReadAllBytes(Path.Combine(refreshed, "Microsoft.ui.xaml.dll"))
                .SequenceEqual(File.ReadAllBytes(dll)),
            "a new snapshot copies the rebuilt selected DLL");

        string uppercase = Path.Combine(source, "Other.DLL");
        File.WriteAllBytes(uppercase, original);
        assert(RunnerPayload.FromFile(uppercase).RelativePaths.Single() == "Other.DLL",
            "DLL extension is case-insensitive and filename is preserved");
        Throws<FileNotFoundException>(() => RunnerPayload.FromFile(Path.Combine(source, "missing.dll")),
            "missing selected DLL is an error");
        Throws<ArgumentException>(() => RunnerPayload.FromFile(sibling),
            "single-file payload rejects non-DLL files");
        Throws<ArgumentException>(() => RunnerPayload.FromFile(" "),
            "empty selected DLL path is an error");

        RunnerPayload directory = RunnerPayload.FromDirectory(source)
            ?? throw new Exception("FAIL: directory payload unexpectedly empty");
        assert(directory.RelativePaths.Contains("Microsoft.ui.xaml.dll")
            && directory.RelativePaths.Contains("managed-sibling.dll")
            && directory.RelativePaths.Contains(Path.Combine("Microsoft.UI.Xaml", "theme.bin"))
            && !directory.RelativePaths.Contains("README.md"),
            "directory payload still selects recursive files and excludes instructions");
        string empty = Path.Combine(folder, "empty payload");
        Directory.CreateDirectory(empty);
        File.WriteAllText(Path.Combine(empty, "README.txt"), "instructions only");
        assert(RunnerPayload.FromDirectory(empty) is null, "instructions-only default payload remains empty");
        assert(RunnerPayload.FromDirectory(Path.Combine(folder, "missing payload")) is null,
            "missing default payload directory remains optional");

        const string relative = @"..\native build output\Microsoft.ui.xaml.dll";
        assert(SnippetFileParser.Parse("// payload: " + relative + "\nclass Repro {}").PayloadDir == relative,
            "payload header preserves a relative DLL path with spaces");

        void Throws<T>(Action action, string name) where T : Exception
        {
            try { action(); }
            catch (T) { assert(true, name); return; }
            throw new Exception("FAIL: " + name + " (no expected exception)");
        }
    }
}
