using ReproStudio.Shared;

internal static class LifecycleTemplateChecks
{
    public static void Run(Action<bool, string> assert)
    {
        string sample = Path.Combine(FindRepositoryRoot(), "samples", "hello.cs");
        string source = File.ReadAllText(sample);
        assert(ProcessLaunchMethod.GetFingerprint(source) == string.Empty,
            "hello's commented launch hook does not trigger process initialization");

        const string declaration = "    // static void OnProcessLaunch()";
        int start = source.IndexOf(declaration, StringComparison.Ordinal);
        assert(start >= 0, "hello includes a commented launch hook");
        int end = source.IndexOf("    // }", start, StringComparison.Ordinal)
            + "    // }".Length;
        string hook = source[start..end].Replace("    // ", "    ", StringComparison.Ordinal);
        string enabled = source[..start] + hook + source[end..];
        string fingerprint = ProcessLaunchMethod.GetFingerprint(enabled);
        assert(fingerprint.Length > 0, "uncommenting hello's launch hook enables initialization");
        assert(ProcessLaunchMethod.GetFingerprint(
                enabled.Replace("before WinUI initialization.", "changed launch hook.", StringComparison.Ordinal))
                != fingerprint,
            "editing the enabled hello launch hook changes its fingerprint");
        assert(ProcessLaunchMethod.GetFingerprint(
                enabled.Replace("Hello, ReproStudio!", "Changed window title", StringComparison.Ordinal))
                == fingerprint,
            "editing hello Setup does not change the launch hook fingerprint");
    }

    private static string FindRepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ReproStudio.csproj")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Cannot find the hello lifecycle template.");
    }
}
