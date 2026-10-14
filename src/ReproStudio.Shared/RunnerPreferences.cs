using System.Text.Json;

namespace ReproStudio.Shared;

/// <summary>Independent of snippets, versions and launch identity. Last saved choice per setting wins.</summary>
public sealed class RunnerPreferences
{
    public bool IsPinned { get; set; }
    public RunnerEditorPreferences Editor { get; set; } = new();

    public static string GetPath(string cacheRoot) => Path.GetFullPath(Path.Combine(cacheRoot, "runner-preferences.json"));

    public static RunnerPreferences Load(string path)
    {
        ValidatePath(path);
        try
        {
            // Share deletion so an atomic writer never observes a partially written file.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            RunnerPreferences preferences = JsonSerializer.Deserialize<RunnerPreferences>(stream, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
            }) ?? throw new JsonException("The preference file must contain a JSON object.");
            ValidateEditorShape(preferences.Editor);
            return preferences;
        }
        catch (FileNotFoundException)
        {
            return new RunnerPreferences();
        }
        catch (DirectoryNotFoundException)
        {
            return new RunnerPreferences();
        }
    }

    public static void UpdatePinned(string path, bool isPinned) =>
        Update(path, preferences => preferences.IsPinned = isPinned);

    public static void UpdateEditor(string path, RunnerEditorPreferences editor)
    {
        ValidateEditorShape(editor);
        // Do not retain a caller's mutable argument array during a lease wait.
        var snapshot = new RunnerEditorPreferences
        {
            Kind = editor.Kind,
            ExecutablePath = editor.ExecutablePath,
            Arguments = [.. editor.Arguments],
        };
        Update(path, preferences => preferences.Editor = snapshot);
    }

    private static void Update(string path, Action<RunnerPreferences> change)
    {
        ValidatePath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Serialize independent Runners as well as threads. The lock file can remain;
        // only its open handle owns the lock, including after a crash.
        for (int attempt = 0; ; attempt++)
        {
            FileStream lease;
            try
            {
                lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (attempt < 40)
            {
                Thread.Sleep(50);
                continue;
            }
            using (lease)
            {
                // Read and merge while holding the same lease as the atomic write.
                // A stale Runner must not erase another Runner's independent setting.
                RunnerPreferences preferences = Load(path);
                change(preferences);
                SnippetIo.WriteAtomicCore(path, preferences);
            }
            return;
        }
    }

    private static void ValidatePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("Runner preferences require an absolute file path.", nameof(path));
    }

    private static void ValidateEditorShape(RunnerEditorPreferences? editor)
    {
        if (editor is null || editor.Kind is null || editor.Arguments is null
            || editor.Arguments.Any(argument => argument is null))
            throw new JsonException("Editor preferences must contain a kind and a non-null list of string arguments.");
    }
}

/// <summary>Arguments are literal strings; exactly one custom argument must be {file}.</summary>
public sealed class RunnerEditorPreferences
{
    public const string VsCode = "vscode";
    public const string Custom = "custom";

    public string Kind { get; set; } = VsCode;
    public string? ExecutablePath { get; set; }
    public string[] Arguments { get; set; } = ["{file}"];
}
