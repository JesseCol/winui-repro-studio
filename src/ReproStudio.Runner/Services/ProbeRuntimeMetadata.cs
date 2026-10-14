using System.Diagnostics;
using System.Runtime.InteropServices;
using ReproStudio.Shared;

namespace ReproStudio_Runner.Services;

/// <summary>Reports the runtime actually loaded by this request's Runner process.</summary>
internal static class ProbeRuntimeMetadata
{
    public static void Record(Snippet snippet)
    {
        if (snippet.ResultsPath is not string path) return;

        // Absence is meaningful. Never infer a loaded version from adjacent files
        // or from the selected package's version label.
        var nativeVersions = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Microsoft.ui.xaml.dll"] = null,
            ["Microsoft.WindowsAppRuntime.dll"] = null,
        };

        using Process process = Process.GetCurrentProcess();
        foreach (ProcessModule module in process.Modules)
        {
            if (!nativeVersions.ContainsKey(module.ModuleName)) continue;

            string? version = FileVersionInfo.GetVersionInfo(module.FileName).FileVersion;
            if (string.IsNullOrWhiteSpace(version))
            {
                throw new InvalidOperationException(
                    $"Loaded native module '{module.ModuleName}' has no file version in '{module.FileName}'.");
            }

            nativeVersions[module.ModuleName] = version;
        }

        // Both inventory/version reads and the durable append deliberately throw.
        // The request owner converts their failures into a terminal RunnerResult.
        ProbeReportIo.Append(path, new ProbeReportEvent
        {
            Type = "runtime",
            RequestId = snippet.RequestId,
            Pair = snippet.Pair,
            SourcePath = snippet.SourcePath,
            OsVersion = Environment.OSVersion.VersionString,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            NativeVersions = nativeVersions,
            ProcessId = process.Id,
        });
    }
}
