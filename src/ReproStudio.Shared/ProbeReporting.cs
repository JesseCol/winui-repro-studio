using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ReproStudio.Shared;

/// <summary>A check, an observation, or both, emitted by a probe through Log.</summary>
[JsonConverter(typeof(ProbeObservationJsonConverter))]
public sealed class ProbeObservation
{
    public required string Case { get; set; }
    public string? Step { get; set; }
    public bool? Passed { get; set; }
    public string? Details { get; set; }
    public JsonElement? Observations { get; set; }

    public static ProbeObservation? ParseMessage(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!IsResultMessage(message)) return null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(message["@result".Length..].Trim());
            return ParseObject(document.RootElement);
        }
        catch (JsonException ex)
        {
            throw new FormatException("Invalid @result JSON: " + ex.Message, ex);
        }
    }

    internal static bool IsResultMessage(string message) =>
        message.StartsWith("@result", StringComparison.Ordinal)
        && (message.Length == "@result".Length || char.IsWhiteSpace(message["@result".Length]));

    internal static ProbeObservation ParseObject(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new FormatException("@result must contain a JSON object.");
        RejectDuplicateProperties(element);
        string? caseName = null, step = null, details = null;
        bool? passed = null;
        JsonElement? observations = null;
        foreach (JsonProperty property in element.EnumerateObject())
        {
            switch (property.Name)
            {
                case "case":
                    caseName = ReadString(property);
                    break;
                case "step":
                    step = ReadString(property);
                    if (string.IsNullOrWhiteSpace(step))
                        throw new FormatException("@result step must be a nonblank string.");
                    break;
                case "passed":
                    if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        throw new FormatException("@result passed must be a boolean.");
                    passed = property.Value.GetBoolean();
                    break;
                case "details":
                    details = ReadString(property);
                    break;
                case "observations":
                    if (property.Value.ValueKind != JsonValueKind.Object)
                        throw new FormatException("@result observations must be an object.");
                    observations = property.Value.Clone();
                    break;
                default:
                    throw new FormatException($"Unknown @result property '{property.Name}'.");
            }
        }
        if (string.IsNullOrWhiteSpace(caseName))
            throw new FormatException("@result case must be a nonblank string.");
        var result = new ProbeObservation
        {
            Case = caseName, Step = step, Passed = passed, Details = details, Observations = observations,
        };
        Validate(result);
        return result;
    }

    internal static void Validate(ProbeObservation result)
    {
        if (string.IsNullOrWhiteSpace(result.Case))
            throw new FormatException("@result case must be a nonblank string.");
        if (result.Step is not null && string.IsNullOrWhiteSpace(result.Step))
            throw new FormatException("@result step must be a nonblank string.");
        if (result.Observations is { } observations && observations.ValueKind != JsonValueKind.Object)
            throw new FormatException("@result observations must be an object.");
        if (result.Observations is { } objectValue) RejectDuplicateProperties(objectValue);
        if (result.Passed is null && result.Observations is null)
            throw new FormatException("@result must include passed or observations.");
    }

    private static string ReadString(JsonProperty property)
    {
        if (property.Value.ValueKind != JsonValueKind.String)
            throw new FormatException($"@result {property.Name} must be a string.");
        return property.Value.GetString()!;
    }

    internal static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new FormatException($"Duplicate JSON property '{property.Name}'.");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray()) RejectDuplicateProperties(item);
        }
    }
}

internal sealed class ProbeObservationJsonConverter : JsonConverter<ProbeObservation>
{
    public ProbeObservationJsonConverter() { }

    public override ProbeObservation Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        return ProbeObservation.ParseObject(document.RootElement);
    }

    public override void Write(Utf8JsonWriter writer, ProbeObservation value, JsonSerializerOptions options)
    {
        ProbeObservation.Validate(value);
        writer.WriteStartObject();
        writer.WriteString("case", value.Case);
        if (value.Step is not null) writer.WriteString("step", value.Step);
        if (value.Passed is { } passed) writer.WriteBoolean("passed", passed);
        if (value.Details is not null) writer.WriteString("details", value.Details);
        if (value.Observations is { } observations)
        {
            writer.WritePropertyName("observations");
            observations.WriteTo(writer);
        }
        writer.WriteEndObject();
    }
}

public sealed class ProbeReportSummary
{
    public int CaseCount { get; set; }
    public int PassedCaseCount { get; set; }
    public int FailedCaseCount { get; set; }
    public int ObservedCaseCount { get; set; }
    public int CheckCount { get; set; }
    public int PassedCheckCount { get; set; }
    public int FailedCheckCount { get; set; }
    public int ObservationCount { get; set; }
    public string[] FailureDetails { get; set; } = [];
    public string? ReportingError { get; set; }

    internal ProbeReportSummary Copy() => new()
    {
        CaseCount = CaseCount,
        PassedCaseCount = PassedCaseCount,
        FailedCaseCount = FailedCaseCount,
        ObservedCaseCount = ObservedCaseCount,
        CheckCount = CheckCount,
        PassedCheckCount = PassedCheckCount,
        FailedCheckCount = FailedCheckCount,
        ObservationCount = ObservationCount,
        FailureDetails = [.. FailureDetails],
        ReportingError = ReportingError,
    };
}

/// <summary>Counts cases and checks without retaining observation payloads.</summary>
public sealed class ProbeReportAccumulator
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (bool HasCheck, bool Failed)> _cases = new(StringComparer.Ordinal);
    private readonly List<string> _failures = [];
    private int _passedChecks, _failedChecks, _observations;
    private string? _reportingError;

    public void Record(ProbeObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);
        ProbeObservation.Validate(observation);
        lock (_gate)
        {
            _cases.TryGetValue(observation.Case, out var state);
            if (observation.Passed is { } passed)
            {
                state.HasCheck = true;
                if (passed) _passedChecks++;
                else
                {
                    state.Failed = true;
                    _failedChecks++;
                    string step = observation.Step is null ? "" : $" / {observation.Step}";
                    string details = string.IsNullOrWhiteSpace(observation.Details)
                        ? "Check failed (no details provided)." : observation.Details;
                    _failures.Add($"{observation.Case}{step}: {details}");
                }
            }
            if (observation.Observations is not null) _observations++;
            _cases[observation.Case] = state;
        }
    }

    public void RecordReportingError(string error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        lock (_gate) _reportingError ??= error;
    }

    public ProbeReportSummary Snapshot()
    {
        lock (_gate)
        {
            return new ProbeReportSummary
            {
                CaseCount = _cases.Count,
                PassedCaseCount = _cases.Values.Count(state => state.HasCheck && !state.Failed),
                FailedCaseCount = _cases.Values.Count(state => state.Failed),
                ObservedCaseCount = _cases.Values.Count(state => !state.HasCheck),
                CheckCount = _passedChecks + _failedChecks,
                PassedCheckCount = _passedChecks,
                FailedCheckCount = _failedChecks,
                ObservationCount = _observations,
                FailureDetails = [.. _failures],
                ReportingError = _reportingError,
            };
        }
    }
}

public sealed class ProbeReportEvent
{
    public int SchemaVersion { get; set; } = 1;
    public string Type { get; set; } = "";
    public Guid RequestId { get; set; }
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public ProbeObservation? Result { get; set; }
    public ProbeReportSummary? Summary { get; set; }
    public RunnerPairInfo? Pair { get; set; }
    public SdkRuntimeSelection? VersionSelection { get; set; }
    public string? SourcePath { get; set; }
    public string? OsVersion { get; set; }
    public string? Architecture { get; set; }
    public Dictionary<string, string?>? NativeVersions { get; set; }
    public int? ProcessId { get; set; }
    public string? Status { get; set; }
    public bool? Completed { get; set; }
    public bool? ExecutionSucceeded { get; set; }
    public string? ExecutionKind { get; set; }
    public string? Error { get; set; }
}

/// <summary>A newline commits one UTF-8 JSONL event. An unterminated tail is not committed.</summary>
public static class ProbeReportIo
{
    private static readonly object AppendGate = new();
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static void Create(string path)
    {
        ValidatePath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        stream.Flush(flushToDisk: true);
    }

    public static void Append(string path, ProbeReportEvent reportEvent)
    {
        ValidatePath(path);
        ArgumentNullException.ThrowIfNull(reportEvent);
        byte[] record = SerializeLine(reportEvent);
        lock (AppendGate)
        {
            using FileStream stream = OpenWriter(path);
            long tailLength = RemoveUncommittedTail(stream);
            if (tailLength > 0)
            {
                byte[] warning = SerializeLine(new ProbeReportEvent
                {
                    Type = "reportWarning",
                    RequestId = reportEvent.RequestId,
                    Error = $"Recovered interrupted report write by discarding {tailLength} uncommitted trailing bytes.",
                });
                stream.Write(warning);
                stream.Flush(flushToDisk: true);
            }
            stream.Write(record);
            stream.Flush(flushToDisk: true);
        }
    }

    public static ProbeReportSummary ReadSummary(string path, Guid requestId)
    {
        ValidatePath(path);
        var accumulator = new ProbeReportAccumulator();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        // Recovery can rewrite an uncommitted tail while this reader is open.
        // Newline-terminated bytes are immutable, so read only that stable prefix.
        long committedLength = FindCommittedLength(stream);
        stream.Position = 0;
        using var line = new MemoryStream();
        byte[] buffer = new byte[8192];
        int lineNumber = 0;
        long remaining = committedLength;
        while (remaining > 0)
        {
            int count = stream.Read(buffer.AsSpan(0, (int)Math.Min(buffer.Length, remaining)));
            if (count == 0) throw new EndOfStreamException("The committed report prefix was truncated.");
            remaining -= count;
            int start = 0;
            for (int i = 0; i < count; i++)
            {
                if (buffer[i] != (byte)'\n') continue;
                line.Write(buffer.AsSpan(start, i - start));
                lineNumber++;
                ProbeReportEvent reportEvent = ReadEvent(line.GetBuffer().AsSpan(0, (int)line.Length), lineNumber);
                if (reportEvent.Type == "result" && reportEvent.RequestId == requestId)
                    accumulator.Record(reportEvent.Result!);
                line.SetLength(0);
                start = i + 1;
            }
            line.Write(buffer.AsSpan(start, count - start));
        }
        return accumulator.Snapshot();
    }

    private static ProbeReportEvent ReadEvent(ReadOnlySpan<byte> line, int lineNumber)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(Utf8.GetString(line));
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new FormatException("Report event must be a JSON object.");
            ProbeObservation.RejectDuplicateProperties(root);
            if (!root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(type.GetString()))
                throw new FormatException("Report event must have a type.");
            if (!root.TryGetProperty("requestId", out var id) || id.ValueKind != JsonValueKind.String
                || !Guid.TryParse(id.GetString(), out _))
                throw new FormatException("Report event must have a requestId.");
            ProbeReportEvent result = root.Deserialize<ProbeReportEvent>(Options)!;
            if (result.Type == "result" && result.Result is null)
                throw new FormatException("A result event must contain a result.");
            return result;
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or FormatException)
        {
            throw new FormatException($"Invalid report line {lineNumber}: {ex.Message}", ex);
        }
    }

    private static byte[] SerializeLine(ProbeReportEvent reportEvent) =>
        Utf8.GetBytes(JsonSerializer.Serialize(reportEvent, Options) + "\n");

    private static FileStream OpenWriter(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read,
                    bufferSize: 4096, FileOptions.WriteThrough);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 32 && attempt < 39)
            {
                Thread.Sleep(25);
            }
        }
    }

    private static long RemoveUncommittedTail(FileStream stream)
    {
        long length = stream.Length;
        long committedLength = FindCommittedLength(stream);
        if (committedLength != length) stream.SetLength(committedLength);
        stream.Position = committedLength;
        return length - committedLength;
    }

    private static long FindCommittedLength(FileStream stream)
    {
        byte[] buffer = new byte[4096];
        long position = stream.Length;
        while (position > 0)
        {
            // Another process may discard an interrupted tail while we scan.
            position = Math.Min(position, stream.Length);
            int size = (int)Math.Min(buffer.Length, position);
            position -= size;
            stream.Position = position;
            int count = 0;
            while (count < size)
            {
                int read = stream.Read(buffer.AsSpan(count, size - count));
                if (read == 0) break;
                count += read;
            }
            for (int i = count - 1; i >= 0; i--)
            {
                if (buffer[i] != (byte)'\n') continue;
                return position + i + 1;
            }
        }
        return 0;
    }

    private static void ValidatePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("The report path must be absolute.", nameof(path));
    }
}

/// <summary>Request-scoped reporting that flows through await and Task.Run.</summary>
public sealed class ProbeReportSession : IDisposable
{
    private static readonly AsyncLocal<Scope?> Current = new();
    private readonly Scope _scope;
    private readonly Scope? _previous;

    public ProbeReportSession(Snippet snippet, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snippet);
        _previous = Current.Value;
        _scope = new Scope(snippet.RequestId, snippet.ResultsPath, cancellationToken);
        Current.Value = _scope;
    }

    public static void RecordMessage(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!ProbeObservation.IsResultMessage(message)) return;
        Scope scope = Current.Value
            ?? throw new InvalidOperationException("@result requires an active probe reporting session.");
        lock (scope.Gate)
        {
            if (scope.Summary is not null)
                throw new InvalidOperationException("The probe reporting session is sealed.");
            scope.CancellationToken.ThrowIfCancellationRequested();
            try
            {
                ProbeObservation observation = ProbeObservation.ParseMessage(message)!;
                scope.Accumulator.Record(observation);
                if (scope.ResultsPath is not null)
                {
                    ProbeReportIo.Append(scope.ResultsPath, new ProbeReportEvent
                    {
                        Type = "result", RequestId = scope.RequestId, Result = observation,
                    });
                }
            }
            catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException or JsonException or InvalidOperationException)
            {
                scope.Accumulator.RecordReportingError(ex.Message);
                throw;
            }
        }
    }

    public ProbeReportSummary Seal()
    {
        lock (_scope.Gate)
        {
            _scope.Summary ??= _scope.Accumulator.Snapshot();
            return _scope.Summary.Copy();
        }
    }

    public void Dispose()
    {
        Seal();
        if (ReferenceEquals(Current.Value, _scope)) Current.Value = _previous;
    }

    private sealed class Scope(Guid requestId, string? resultsPath, CancellationToken cancellationToken)
    {
        public object Gate { get; } = new();
        public Guid RequestId { get; } = requestId;
        public string? ResultsPath { get; } = resultsPath;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        public ProbeReportAccumulator Accumulator { get; } = new();
        public ProbeReportSummary? Summary { get; set; }
    }
}
