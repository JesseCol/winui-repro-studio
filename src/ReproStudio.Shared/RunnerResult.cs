namespace ReproStudio.Shared;

/// <summary>A completed Runner request, correlated with its original request.</summary>
public sealed class RunnerResult
{
    public int SchemaVersion { get; set; } = 3;

    public Guid RequestId { get; set; }

    /// <summary>Interactive or Probe.</summary>
    public string ExecutionKind { get; set; } = "Interactive";

    public bool ExecutionSucceeded { get; set; }

    /// <summary>Xaml, Compile, Contract, Setup, Load, Probe, Report, Capture, or Runtime.</summary>
    public string? FailureKind { get; set; }

    public string? ExecutionError { get; set; }

    public bool RenderSucceeded { get; set; }

    public string? RenderError { get; set; }

    /// <summary>Null for interactive requests; otherwise probe and reported-check success.</summary>
    public bool? ProbeSucceeded { get; set; }

    public string? ProbeError { get; set; }

    /// <summary>Structured probe counts and reporting errors; absent from legacy responses.</summary>
    public ProbeReportSummary? ReportSummary { get; set; }

    public string? ScreenshotPath { get; set; }

    /// <summary>Windows.Graphics.Capture or RenderTargetBitmap; never an implicit fallback.</summary>
    public string? CaptureMethod { get; set; }

    /// <summary>Why Windows.Graphics.Capture was unavailable when the fallback was used.</summary>
    public string? CaptureWarning { get; set; }

    public string? CaptureError { get; set; }
}

/// <summary>The Runner's response lives next to its per-process request file.</summary>
public static class RunnerResultIo
{
    public static string GetPath(string requestPath) => Path.ChangeExtension(requestPath, ".result.json");

    public static void WriteAtomic(string path, RunnerResult result) => SnippetIo.WriteAtomicCore(path, result);

    public static RunnerResult? TryRead(string path) => SnippetIo.TryReadCore<RunnerResult>(path);
}
