using System.Diagnostics;
using Microsoft.Win32;
using ReproStudio.Shared;

namespace ReproStudio_Runner.Services;

internal static class CodeEditor
{
    public static string Open(string? sourcePath, RunnerEditorPreferences editor)
    {
        ValidateSourcePath(sourcePath);
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("The original repro file is missing or inaccessible: " + sourcePath);
        ProcessStartInfo start = CreateStartInfo(editor, sourcePath!);
        try
        {
            using Process? process = Process.Start(start);
            if (process is null) throw new InvalidOperationException("Process.Start returned no editor process.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
            or IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new InvalidOperationException("Could not start " + Describe(editor) + " executable " + start.FileName
                + " for source " + sourcePath + ": " + ex.Message, ex);
        }
        return start.FileName;
    }

    internal static ProcessStartInfo CreateStartInfo(string code, string sourcePath)
    {
        ValidateSourcePath(sourcePath);
        ValidateExecutable(code);
        if (!Path.GetFileName(code).Equals("Code.exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Stable VS Code must be launched directly through Code.exe.");
        var start = new ProcessStartInfo(code) { UseShellExecute = false };
        start.ArgumentList.Add("--new-window");
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(sourcePath);
        return start;
    }

    internal static ProcessStartInfo CreateStartInfo(RunnerEditorPreferences editor, string sourcePath)
    {
        ValidateSourcePath(sourcePath);
        Validate(editor);
        if (editor.Kind == RunnerEditorPreferences.VsCode)
        {
            string code = FindCode() ?? throw new FileNotFoundException(
                "Stable Visual Studio Code was not found. Install VS Code (user/system installer), put Code.exe on PATH, or choose a custom editor in Settings. Code Insiders and code.cmd are not used.");
            return CreateStartInfo(code, sourcePath);
        }
        var start = new ProcessStartInfo(editor.ExecutablePath!) { UseShellExecute = false };
        foreach (string argument in editor.Arguments)
            start.ArgumentList.Add(argument == "{file}" ? sourcePath : argument);
        return start;
    }

    internal static string Describe(RunnerEditorPreferences editor) => editor.Kind switch
    {
        RunnerEditorPreferences.VsCode => "VS Code",
        RunnerEditorPreferences.Custom => "custom editor (" + editor.ExecutablePath + ")",
        _ => "invalid editor (" + editor.Kind + ")",
    };

    internal static string ButtonLabel(RunnerEditorPreferences editor) => editor.Kind switch
    {
        RunnerEditorPreferences.VsCode => "Open in VS Code",
        RunnerEditorPreferences.Custom => "Open in " + (string.IsNullOrWhiteSpace(editor.ExecutablePath)
            ? "custom editor" : Path.GetFileNameWithoutExtension(editor.ExecutablePath)),
        _ => "Open in configured editor",
    };

    internal static void Validate(RunnerEditorPreferences? editor)
    {
        if (editor is null || editor.Arguments is null || editor.Arguments.Any(argument => argument is null))
            throw new ArgumentException("Editor settings require a non-null argument list.");
        if (editor.Kind == RunnerEditorPreferences.VsCode)
        {
            if (!string.IsNullOrEmpty(editor.ExecutablePath) || !editor.Arguments.SequenceEqual(new[] { "{file}" }))
                throw new ArgumentException("Stable VS Code uses its detected Code.exe and fixed new-window arguments. Choose Custom editor to configure an executable or arguments.");
            return;
        }
        if (editor.Kind != RunnerEditorPreferences.Custom)
            throw new ArgumentException("Unknown editor selection. Choose stable VS Code or Custom editor in Settings.");
        ValidateExecutable(editor.ExecutablePath);
        if (editor.Arguments.Count(argument => argument == "{file}") != 1
            || editor.Arguments.Any(argument => argument != "{file}" && argument.Contains("{file}", StringComparison.Ordinal)))
            throw new ArgumentException("Custom editor arguments must contain exactly one standalone {file} argument (one line). Do not quote or embed it in another argument.");
        if (editor.Arguments.Any(argument => argument.IndexOfAny(['\0', '\r', '\n']) >= 0))
            throw new ArgumentException("Each custom editor argument must be a single line without NUL characters.");
    }

    private static void ValidateExecutable(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable)
            || executable.Contains('\0') || !Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose an unquoted, fully qualified path to an existing editor .exe; scripts, command shims and relative paths are not supported.");
        string name = Path.GetFileName(executable).ToLowerInvariant();
        if (name is "cmd.exe" or "powershell.exe" or "pwsh.exe" or "wscript.exe" or "cscript.exe"
            or "mshta.exe" or "bash.exe" or "sh.exe" or "wsl.exe")
            throw new ArgumentException("Shells and script hosts are not supported as editors. Choose the editor's own .exe.");
        if (!File.Exists(executable))
            throw new FileNotFoundException("The selected editor executable is missing or inaccessible: " + executable, executable);
    }

    private static void ValidateSourcePath(string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !Path.IsPathFullyQualified(sourcePath) || sourcePath.Contains('\0'))
            throw new InvalidOperationException("The host did not provide the original repro's absolute path. Run the repro again with a current host.");
    }

    private static string? FindCode()
    {
        var candidates = new List<string?>
        {
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\App Paths\Code.exe", "", null) as string,
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\App Paths\Code.exe", "", null) as string,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "Code.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft VS Code", "Code.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft VS Code", "Code.exe"),
        };
        candidates.AddRange((Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory.Trim('"'), "Code.exe")));
        return candidates.Select(path => path?.Trim('"')).FirstOrDefault(path =>
            path is not null && Path.IsPathFullyQualified(path)
            && Path.GetFileName(path).Equals("Code.exe", StringComparison.OrdinalIgnoreCase)
            && File.Exists(path));
    }
}
