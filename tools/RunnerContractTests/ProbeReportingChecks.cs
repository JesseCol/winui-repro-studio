using System.Text;
using System.Text.Json;
using ReproStudio.Shared;

namespace ReproStudio.Tests;

internal static class ProbeReportingChecks
{
    public static async Task RunAsync(string folder, Action<bool, string> assert)
    {
        CheckParser();
        CheckAccumulator();
        await CheckSessionsAsync();
        await CheckIoAsync();

        void CheckParser()
        {
            foreach (string message in new[]
            {
                "", "ordinary log", "@results {}", "@resultant {}", "@result{}", "@result: {}",
                " @result {}", "@Result {}", "prefix @result {}", "@result\u0000{}",
            })
            {
                assert(ProbeObservation.ParseMessage(message) is null, "ordinary marker boundary: " + message);
                ProbeReportSession.RecordMessage(message);
            }
            foreach (string delimiter in new[] { " ", "\t", "\r\n", "\u2003" })
                assert(ProbeObservation.ParseMessage("@result" + delimiter + """{"case":"c","passed":true}""")!.Passed == true,
                    "structured marker accepts whitespace delimiter");

            var observation = Parse("""
                {"case":"layout \u03bb","step":"measure","passed":false,"details":"line one\n\"quoted\"\\path","observations":{"size":[1,2.5,null,true,"text"],"nested":{"color":"#010203"},"large":123456789012345678901234567890}}
                """);
            assert(observation.Case == "layout \u03bb" && observation.Step == "measure"
                && observation.Passed == false && observation.Details == "line one\n\"quoted\"\\path",
                "parser retains escaped case, step, boolean and details");
            assert(observation.Observations!.Value.GetProperty("size")[2].ValueKind == JsonValueKind.Null
                && observation.Observations.Value.GetProperty("large").GetRawText() == "123456789012345678901234567890",
                "nested JSON types and large numbers survive disposed parser document");
            string json = JsonSerializer.Serialize(observation);
            var roundtrip = Parse(json);
            assert(JsonElement.DeepEquals(observation.Observations.Value, roundtrip.Observations!.Value)
                && roundtrip.Details == observation.Details && !json.Contains('\n'),
                "observation roundtrip preserves nested and escaped data in compact JSON");
            assert(Parse("""{"case":"observation","observations":{}}""").Passed is null,
                "observation-only records never acquire default false");
            assert(Parse("""{"case":"check","passed":true,"details":""}""").Details == "",
                "empty details is a valid provided string");
            assert(Parse("""{"case":"check","passed":false}""").Passed == false,
                "false check is parsed without throwing");

            foreach (string invalid in new[]
            {
                "", " ", "null", "[]", "true", "\"string\"", "{}", "{", "{}{}",
                """{"case":"c"}""", """{"passed":true}""",
                """{"case":"","passed":true}""", """{"case":" \t","passed":true}""",
                """{"case":42,"passed":true}""", """{"case":null,"passed":true}""",
                """{"case":"c","passed":null}""", """{"case":"c","passed":"false"}""",
                """{"case":"c","passed":0}""", """{"case":"c","passed":{}}""",
                """{"case":"c","passed":true,"step":""}""", """{"case":"c","passed":true,"step":" "}""",
                """{"case":"c","passed":true,"step":null}""", """{"case":"c","passed":true,"step":1}""",
                """{"case":"c","passed":true,"details":null}""", """{"case":"c","passed":true,"details":[]}""",
                """{"case":"c","observations":null}""", """{"case":"c","observations":[]}""",
                """{"case":"c","observations":"text"}""", """{"case":"c","observations":false}""",
                """{"case":"c","observations":{ },"passed":null}""",
                """{"case":"c","passed":true,"extra":1}""", """{"Case":"c","passed":true}""",
                """{"case":"c","case":"d","passed":true}""", """{"case":"c","\u0063ase":"d","passed":true}""",
                """{"case":"c","passed":true,"passed":false}""",
                """{"case":"c","observations":{"nested":[{"x":1,"x":2}]}}""",
                """{"case":"c","passed":true,}""", """{"case":"c",/*comment*/"passed":true}""",
                """{"case":"c","passed":true,"requestId":"00000000-0000-0000-0000-000000000000"}""",
                """{"case":"c","passed":true,"type":"complete"}""",
                """{"case":"c","passed":true,"summary":{}}""",
                """{"case":"c","passed":true,"pair":{}}""",
                """{"case":"c","passed":true,"schemaVersion":99}""",
                """{"case":"c","passed":true,"timestampUtc":"2000-01-01"}""",
            })
                Throws<FormatException>(() => Parse(invalid), "invalid result rejected: " + invalid);
            Throws<FormatException>(() => ProbeObservation.ParseMessage("@result"), "bare reserved marker is malformed");
        }

        void CheckAccumulator()
        {
            var accumulator = new ProbeReportAccumulator();
            foreach (string json in new[]
            {
                """{"case":"alpha","observations":{"x":1}}""",
                """{"case":"alpha","step":"first","passed":false,"details":"wrong color"}""",
                """{"case":"alpha","step":"later","passed":true}""",
                """{"case":"alpha","step":"third","passed":false}""",
                """{"case":"Alpha","passed":true}""",
                """{"case":"gamma","observations":{}}""",
                """{"case":"gamma","observations":{"value":null}}""",
                """{"case":"delta","passed":true,"observations":{"value":false}}""",
            }) accumulator.Record(Parse(json));
            ProbeReportSummary summary = accumulator.Snapshot();
            assert(summary.CaseCount == 4 && summary.FailedCaseCount == 1
                && summary.PassedCaseCount == 2 && summary.ObservedCaseCount == 1,
                "ordinal distinct cases retain failure even after a later pass");
            assert(summary.CheckCount == 5 && summary.PassedCheckCount == 3 && summary.FailedCheckCount == 2
                && summary.ObservationCount == 4, "checks and observation-bearing record counts are independent");
            assert(summary.FailureDetails.SequenceEqual(new[]
            {
                "alpha / first: wrong color", "alpha / third: Check failed (no details provided).",
            }), "failure details include case, step and provided or default details");
            accumulator.Record(Parse("""{"case":"later","passed":true}"""));
            accumulator.RecordReportingError("first error");
            accumulator.RecordReportingError("second error");
            assert(summary.CaseCount == 4 && summary.ReportingError is null
                && accumulator.Snapshot().ReportingError == "first error",
                "accumulator snapshots are detached and the original reporting error survives");

            var concurrent = new ProbeReportAccumulator();
            Parallel.For(0, 200, i => concurrent.Record(new ProbeObservation { Case = "c" + i % 10, Passed = i % 3 != 0 }));
            ProbeReportSummary parallel = concurrent.Snapshot();
            assert(parallel.CaseCount == 10 && parallel.CheckCount == 200
                && parallel.FailedCheckCount == 67 && parallel.FailedCaseCount == 10,
                "thread-safe accumulator keeps concurrent cases and checks");
        }

        async Task CheckSessionsAsync()
        {
            Throws<InvalidOperationException>(() => ProbeReportSession.RecordMessage("@result"),
                "reserved records outside a session are rejected before parsing");
            using (var session = new ProbeReportSession(new Snippet { RequestId = Guid.NewGuid() }, CancellationToken.None))
            {
                ProbeReportSession.RecordMessage("""@result {"case":"a","passed":false,"details":"first failure"}""");
                ProbeReportSession.RecordMessage("ordinary unchanged");
                await Task.Run(() => ProbeReportSession.RecordMessage("""@result {"case":"b","passed":true}"""));
                await Task.Yield();
                ProbeReportSession.RecordMessage("""@result {"case":"a","passed":true}""");
                ProbeReportSummary summary = session.Seal();
                assert(summary.CheckCount == 3 && summary.FailedCaseCount == 1 && summary.PassedCaseCount == 1
                    && summary.ReportingError is null, "no-output reporting collects failures and flows through Task.Run and await");
                Throws<InvalidOperationException>(() =>
                    ProbeReportSession.RecordMessage("""@result {"case":"late","passed":true}"""),
                    "sealed session rejects late records");
                assert(summary.CheckCount == 3 && session.Seal().CheckCount == 3,
                    "late record cannot mutate already-returned summary");
                summary.CheckCount = 999;
                assert(session.Seal().CheckCount == 3, "writable snapshots cannot alter the sealed session");
                ProbeReportSession.RecordMessage("@results ordinary even after seal");
            }
            using (var session = new ProbeReportSession(new Snippet(), CancellationToken.None))
            {
                Throws<FormatException>(() => ProbeReportSession.RecordMessage("@result bad"),
                    "malformed reporting is surfaced without output");
                ProbeReportSession.RecordMessage("""@result {"case":"after error","passed":true}""");
                ProbeReportSummary summary = session.Seal();
                assert(summary.ReportingError is not null && summary.CheckCount == 1,
                    "caught malformed record leaves a reporting error while subsequent records continue");
            }
            using (var outer = new ProbeReportSession(new Snippet(), CancellationToken.None))
            {
                using (var inner = new ProbeReportSession(new Snippet(), CancellationToken.None))
                {
                    ProbeReportSession.RecordMessage("""@result {"case":"inner","passed":true}""");
                    assert(inner.Seal().CheckCount == 1, "nested session owns its records");
                }
                ProbeReportSession.RecordMessage("""@result {"case":"outer","passed":false}""");
                assert(outer.Seal().FailedCheckCount == 1 && outer.Seal().CaseCount == 1,
                    "disposing a nested session restores the previous scope");
            }

            var releaseOldTask = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<bool> oldTask;
            ProbeReportSummary oldSummary;
            using (var oldSession = new ProbeReportSession(new Snippet(), CancellationToken.None))
            {
                oldTask = Task.Run(async () =>
                {
                    await releaseOldTask.Task;
                    try { ProbeReportSession.RecordMessage("""@result {"case":"old task","passed":true}"""); }
                    catch (InvalidOperationException) { return true; }
                    return false;
                });
                oldSummary = oldSession.Seal();
            }
            using (var newer = new ProbeReportSession(new Snippet(), CancellationToken.None))
            {
                releaseOldTask.SetResult();
                assert(await oldTask, "detached old task retains sealed old scope instead of newer request");
                assert(newer.Seal().CaseCount == 0 && oldSummary.CaseCount == 0,
                    "detached old task cannot contaminate either stable summary");
            }

            using (var canceled = new CancellationTokenSource())
            using (var session = new ProbeReportSession(new Snippet(), canceled.Token))
            {
                canceled.Cancel();
                Throws<OperationCanceledException>(() =>
                    ProbeReportSession.RecordMessage("""@result {"case":"canceled","passed":true}"""),
                    "canceled session rejects structured records");
                ProbeReportSession.RecordMessage("ordinary after cancellation");
                assert(session.Seal().CheckCount == 0, "canceled session cannot count a late check");
            }

            using (var parentScope = new ProbeReportSession(new Snippet(), CancellationToken.None))
            {
                ProbeReportSummary[] independent = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(async () =>
                {
                    using var session = new ProbeReportSession(new Snippet(), CancellationToken.None);
                    await Task.Yield();
                    ProbeReportSession.RecordMessage($"@result {{\"case\":\"session{i}\",\"passed\":true}}");
                    return session.Seal();
                })));
                assert(independent.All(summary => summary.CaseCount == 1 && summary.CheckCount == 1)
                    && parentScope.Seal().CheckCount == 0, "concurrent asynchronous sessions isolate their AsyncLocal scopes");
            }
            Throws<InvalidOperationException>(() =>
                ProbeReportSession.RecordMessage("""@result {"case":"disposed","passed":true}"""),
                "Dispose restores the outside-session scope");
        }

        async Task CheckIoAsync()
        {
            string path = Path.Combine(folder, "reports", "live.jsonl");
            ProbeReportIo.Create(path);
            assert(File.ReadAllBytes(path).Length == 0, "Create makes parent folders and an empty BOM-free report");
            Throws<IOException>(() => ProbeReportIo.Create(path), "Create refuses an existing report");
            Throws<ArgumentException>(() => ProbeReportIo.Create("relative.jsonl"), "Create requires an absolute path");
            Guid firstId = Guid.NewGuid(), secondId = Guid.NewGuid();
            ProbeReportIo.Append(path, new ProbeReportEvent
            {
                Type = "start", RequestId = firstId, Pair = new RunnerPairInfo { ApiLabel = "API", NativeLabel = "native" },
                SourcePath = @"D:\source\a.cs", OsVersion = "10.0", Architecture = "x64", ProcessId = 123,
                NativeVersions = new() { ["Microsoft.ui.xaml.dll"] = "1.0", ["missing.dll"] = null },
            });
            var snippet = new Snippet { RequestId = firstId, ResultsPath = path };
            using (var session = new ProbeReportSession(snippet, CancellationToken.None))
            {
                snippet.RequestId = secondId;
                snippet.ResultsPath = Path.Combine(folder, "not-used.jsonl");
                ProbeReportSession.RecordMessage("""@result {"case":"live","step":"first","passed":false,"details":"wrong\nvalue","observations":{"nested":{"value":3}}}""");
                string[] liveLines = File.ReadAllLines(path);
                assert(liveLines.Length == 2 && File.ReadAllBytes(path)[^1] == '\n',
                    "result JSONL is durably newline-terminated before sealing");
                using JsonDocument live = JsonDocument.Parse(liveLines[1]);
                JsonElement root = live.RootElement;
                assert(root.GetProperty("requestId").GetGuid() == firstId && root.GetProperty("type").GetString() == "result"
                    && root.GetProperty("schemaVersion").GetInt32() == 1
                    && root.GetProperty("timestampUtc").GetDateTimeOffset().Offset == TimeSpan.Zero
                    && !root.TryGetProperty("status", out _) && !root.TryGetProperty("summary", out _),
                    "result envelope owns request ID, type and timestamp and omits null metadata");
                assert(ProbeReportIo.ReadSummary(path, firstId).FailedCheckCount == 1,
                    "ReadSummary sees emitted records before Seal");
                Throws<FormatException>(() => ProbeReportSession.RecordMessage(
                    $"@result {{\"case\":\"spoof\",\"passed\":true,\"requestId\":\"{secondId}\"}}"),
                    "snippet cannot spoof an envelope request ID");
                assert(session.Seal().ReportingError is not null, "caught envelope spoof leaves ReportingError");
            }
            using (var second = new ProbeReportSession(new Snippet { RequestId = secondId, ResultsPath = path }, CancellationToken.None))
            {
                ProbeReportSession.RecordMessage("""@result {"case":"second","passed":true}""");
                ProbeReportSession.RecordMessage("""@result {"case":"measure","observations":{"n":1}}""");
                assert(second.Seal().CheckCount == 1, "second request has its own live summary");
            }
            ProbeReportIo.Append(path, new ProbeReportEvent { Type = "runtime", RequestId = firstId });
            ProbeReportIo.Append(path, new ProbeReportEvent
            {
                Type = "complete", RequestId = firstId, Completed = true, ExecutionSucceeded = false,
                ExecutionKind = "Probe", Status = "failed", Error = "failure", Summary = new() { CheckCount = 999 },
            });
            ProbeReportSummary first = ProbeReportIo.ReadSummary(path, firstId);
            ProbeReportSummary secondSummary = ProbeReportIo.ReadSummary(path, secondId);
            assert(first.CheckCount == 1 && first.FailedCheckCount == 1 && secondSummary.CaseCount == 2
                && secondSummary.PassedCheckCount == 1 && secondSummary.ObservedCaseCount == 1
                && ProbeReportIo.ReadSummary(path, Guid.NewGuid()).CaseCount == 0,
                "ReadSummary reconstructs only matching result records, not runtime or summary claims");
            using (JsonDocument start = JsonDocument.Parse(File.ReadLines(path).First()))
                assert(start.RootElement.GetProperty("pair").GetProperty("apiLabel").GetString() == "API"
                    && start.RootElement.GetProperty("nativeVersions").GetProperty("missing.dll").ValueKind == JsonValueKind.Null
                    && start.RootElement.GetProperty("sourcePath").GetString() == @"D:\source\a.cs",
                    "runtime metadata uses camelCase and retains null native-version dictionary values");
            using (var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                assert(ProbeReportIo.ReadSummary(path, firstId).CheckCount == 1,
                    "ReadSummary can read while a writer holds FileShare.Read");
            byte[] beforeRefusal = File.ReadAllBytes(path);
            Throws<IOException>(() => ProbeReportIo.Create(path), "nonempty existing report is never overwritten");
            assert(File.ReadAllBytes(path).SequenceEqual(beforeRefusal), "existing report bytes survive Create refusal");

            byte[] completedPrefix = File.ReadAllBytes(path);
            File.AppendAllText(path, "{\"type\":\"result\",\"partial\":\"" + new string('x', 10000), new UTF8Encoding(false));
            assert(ProbeReportIo.ReadSummary(path, firstId).CheckCount == 1,
                "ReadSummary ignores only the unfinished final nonterminated line");
            ProbeReportIo.Append(path, Event(firstId, "after recovery", true));
            byte[] recovered = File.ReadAllBytes(path);
            assert(recovered.AsSpan(0, completedPrefix.Length).SequenceEqual(completedPrefix),
                "partial-tail recovery preserves every complete prior record byte");
            string[] recoveredLines = File.ReadAllLines(path);
            using JsonDocument warning = JsonDocument.Parse(recoveredLines[^2]);
            assert(warning.RootElement.GetProperty("type").GetString() == "reportWarning"
                && warning.RootElement.GetProperty("requestId").GetGuid() == firstId
                && warning.RootElement.GetProperty("error").GetString()!.Contains("uncommitted"),
                "partial-tail recovery emits a warning before the new event");
            assert(ProbeReportIo.ReadSummary(path, firstId).CheckCount == 2 && recovered[^1] == '\n',
                "new durable event is readable after partial-tail recovery");

            string recoveryRace = Path.Combine(folder, "recovery-race.jsonl");
            ProbeReportIo.Create(recoveryRace);
            ProbeReportIo.Append(recoveryRace, Event(firstId, "baseline", true));
            string baselineLine = File.ReadAllText(recoveryRace);
            File.WriteAllText(recoveryRace, string.Concat(Enumerable.Repeat(baselineLine, 2000)), new UTF8Encoding(false));
            var startRace = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task recoveringWriter = Task.Run(async () =>
            {
                await startRace.Task;
                byte[] partial = Encoding.UTF8.GetBytes("{\"unfinished\":\"" + new string('x', 65536));
                for (int i = 0; i < 6; i++)
                {
                    using (var writer = new FileStream(recoveryRace, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                    {
                        writer.Seek(0, SeekOrigin.End);
                        writer.Write(partial);
                        writer.Flush(flushToDisk: true);
                    }
                    ProbeReportIo.Append(recoveryRace, new ProbeReportEvent
                    {
                        Type = "result", RequestId = firstId,
                        Result = new ProbeObservation { Case = "recovered" + i, Passed = true, Details = new string('y', 65536) },
                    });
                }
            });
            Task<bool>[] racingReaders = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
            {
                await startRace.Task;
                for (int i = 0; i < 6; i++)
                {
                    int checks = ProbeReportIo.ReadSummary(recoveryRace, firstId).CheckCount;
                    if (checks is < 2000 or > 2006) return false;
                }
                return true;
            })).ToArray();
            startRace.SetResult();
            await recoveringWriter;
            assert((await Task.WhenAll(racingReaders)).All(valid => valid)
                && ProbeReportIo.ReadSummary(recoveryRace, firstId).CheckCount == 2006,
                "readers retain a coherent committed prefix during concurrent partial-tail recovery");

            string onlyTail = Path.Combine(folder, "tail-only.jsonl");
            ProbeReportIo.Create(onlyTail);
            File.AppendAllText(onlyTail, "{\"type\":", new UTF8Encoding(false));
            ProbeReportIo.Append(onlyTail, Event(firstId, "first committed", true));
            assert(File.ReadAllLines(onlyTail).Length == 2 && ProbeReportIo.ReadSummary(onlyTail, firstId).CheckCount == 1,
                "a wholly interrupted first record is recovered without losing the next event");

            string malformed = Path.Combine(folder, "malformed-report.jsonl");
            File.WriteAllText(malformed, "{}\n", new UTF8Encoding(false));
            Throws<FormatException>(() => ProbeReportIo.ReadSummary(malformed, firstId),
                "invalid complete report line is an error");
            File.WriteAllText(malformed, "{bad\n{\"unfinished\":", new UTF8Encoding(false));
            Throws<FormatException>(() => ProbeReportIo.ReadSummary(malformed, firstId),
                "invalid complete line is not hidden by a final interrupted tail");
            ProbeReportIo.Append(malformed, Event(firstId, "after malformed line", true));
            assert(File.ReadAllText(malformed).StartsWith("{bad\n", StringComparison.Ordinal),
                "recovery does not truncate a malformed but newline-terminated prior record");
            Throws<FormatException>(() => ProbeReportIo.ReadSummary(malformed, firstId),
                "recovery preserves visible corruption in complete prior lines");
            File.WriteAllText(malformed,
                $"{{\"type\":\"result\",\"requestId\":\"{secondId}\",\"result\":{{\"case\":\"bad\",\"passed\":null}}}}\n",
                new UTF8Encoding(false));
            Throws<FormatException>(() => ProbeReportIo.ReadSummary(malformed, firstId),
                "malformed complete observations are rejected even under a different request ID");
            File.WriteAllBytes(malformed, [0xff, (byte)'\n']);
            Throws<FormatException>(() => ProbeReportIo.ReadSummary(malformed, firstId),
                "invalid complete UTF-8 line is an error");
            File.WriteAllText(malformed,
                $"{{\"type\":\"result\",\"type\":\"start\",\"requestId\":\"{firstId}\"}}\n", new UTF8Encoding(false));
            Throws<FormatException>(() => ProbeReportIo.ReadSummary(malformed, firstId),
                "duplicate report envelope properties are rejected");

            string largePath = Path.Combine(folder, "large-report.jsonl");
            ProbeReportIo.Create(largePath);
            ProbeReportIo.Append(largePath, new ProbeReportEvent
            {
                Type = "result", RequestId = firstId,
                Result = new ProbeObservation { Case = "large", Passed = false, Details = new string('\u03bb', 20000) },
            });
            assert(ProbeReportIo.ReadSummary(largePath, firstId).FailureDetails.Single().Length > 20000,
                "streaming report reader handles records larger than its buffer");

            string concurrentPath = Path.Combine(folder, "concurrent-report.jsonl");
            ProbeReportIo.Create(concurrentPath);
            Parallel.For(0, 120, i => ProbeReportIo.Append(concurrentPath, Event(firstId, "case" + i % 6, i % 3 != 0)));
            ProbeReportSummary concurrent = ProbeReportIo.ReadSummary(concurrentPath, firstId);
            assert(concurrent.CheckCount == 120 && concurrent.FailedCheckCount == 40
                && File.ReadAllLines(concurrentPath).Length == 120,
                "concurrent Append never interleaves or drops durable complete records");

            using (var held = new FileStream(concurrentPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            {
                Task release = Task.Run(async () => { await Task.Delay(100); held.Dispose(); });
                ProbeReportIo.Append(concurrentPath, Event(firstId, "overlap", true));
                await release;
            }
            assert(ProbeReportIo.ReadSummary(concurrentPath, firstId).CheckCount == 121,
                "Append retries sharing violations while the other writer finishes");
            using (var held = new FileStream(concurrentPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                Throws<IOException>(() => ProbeReportIo.Append(concurrentPath, Event(firstId, "blocked", true)),
                    "sharing-violation retries are bounded and eventually surface the error");

            string missing = Path.Combine(folder, "deleted-report.jsonl");
            ProbeReportIo.Create(missing);
            File.Delete(missing);
            Throws<FileNotFoundException>(() => ProbeReportIo.Append(missing, Event(firstId, "deleted", true)),
                "Append does not recreate user-deleted output");
            Throws<FileNotFoundException>(() => ProbeReportIo.ReadSummary(missing, firstId),
                "ReadSummary does not silently swallow missing output");
            Throws<FormatException>(() => ProbeReportIo.Append(missing, new ProbeReportEvent
            {
                Type = "result", RequestId = firstId, Result = new ProbeObservation { Case = "", Passed = true },
            }), "serialization fails before opening the output file");
            using (var session = new ProbeReportSession(new Snippet { RequestId = firstId, ResultsPath = missing }, CancellationToken.None))
            {
                Throws<FileNotFoundException>(() =>
                    ProbeReportSession.RecordMessage("""@result {"case":"io failure","passed":true}"""),
                    "report output failure is surfaced to the probe");
                ProbeReportSummary failed = session.Seal();
                assert(failed.ReportingError is not null && failed.CheckCount == 1 && !File.Exists(missing),
                    "caught output error remains in summary and does not recreate output");
            }
            string readOnly = Path.Combine(folder, "readonly-report.jsonl");
            ProbeReportIo.Create(readOnly);
            File.SetAttributes(readOnly, FileAttributes.ReadOnly);
            try
            {
                using var session = new ProbeReportSession(new Snippet { RequestId = firstId, ResultsPath = readOnly }, CancellationToken.None);
                Throws<UnauthorizedAccessException>(() =>
                    ProbeReportSession.RecordMessage("""@result {"case":"readonly","passed":true}"""),
                    "unwritable report output is surfaced without retrying access errors");
                assert(session.Seal().ReportingError is not null && File.ReadAllBytes(readOnly).Length == 0,
                    "caught access error is remembered without changing output bytes");
            }
            finally
            {
                File.SetAttributes(readOnly, FileAttributes.Normal);
            }
            assert(new RunnerResult().SchemaVersion == 3
                && JsonSerializer.Deserialize<RunnerResult>("{}")!.ReportSummary is null,
                "Runner result schema 3 preserves legacy missing reporting summaries");
        }

        ProbeObservation Parse(string json) => ProbeObservation.ParseMessage("@result " + json)!;

        ProbeReportEvent Event(Guid requestId, string caseName, bool passed) => new()
        {
            Type = "result", RequestId = requestId, Result = new ProbeObservation { Case = caseName, Passed = passed },
        };

        void Throws<T>(Action action, string name) where T : Exception
        {
            try { action(); }
            catch (T) { assert(true, name); return; }
            throw new Exception("FAIL: " + name + " (no expected exception)");
        }
    }
}
