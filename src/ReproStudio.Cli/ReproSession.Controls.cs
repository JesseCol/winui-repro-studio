using ReproStudio.Shared;

namespace ReproStudio_Cli;

internal sealed partial class ReproSession
{
    private async Task ProcessControlsAsync(CancellationToken ct)
    {
        Guid lastId = Guid.Empty;
        try
        {
            while (true)
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
                RunnerControlRequest? command = RunnerControlIo.ReadRequest(_host.RequestPath);
                if (command is null || command.Id == Guid.Empty || command.Id == lastId) continue;
                lastId = command.Id;
                var response = new RunnerControlResponse { Id = command.Id, SessionId = _controlHost.SessionId };
                using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct);
                TimeSpan remaining = command.ExpiresUtc - DateTime.UtcNow;
                operation.CancelAfter(remaining <= TimeSpan.Zero ? TimeSpan.Zero
                    : remaining > TimeSpan.FromMinutes(5) ? TimeSpan.FromMinutes(5) : remaining);
                Task monitor = CancelAbandonedControlAsync(command, operation);
                try
                {
                    RequireCurrentControl(command);
                    if (command.Operation == "list")
                    {
                        // No gate during network lookup: ordinary editor saves remain live.
                        void ReportDateWarning(string warning)
                        {
                            response.VersionMetadataWarning = warning;
                            Log.Warn(warning);
                        }
                        IReadOnlyList<PackageVersionInfo> versions = command.Kind switch
                        {
                            "wasdk" => await _provisioner.ListWasdkVersionMetadataAsync(command.IncludePrerelease, operation.Token, ReportDateWarning).ConfigureAwait(false),
                            "winui" => await _provisioner.ListWinUiVersionMetadataAsync(command.IncludePrerelease, operation.Token, ReportDateWarning).ConfigureAwait(false),
                            _ => throw new ArgumentException("Choose WinAppSDK/WinAppRuntime or WinUI."),
                        };
                        response.VersionMetadata = versions.ToArray();
                        response.Versions = versions.Select(version => version.Version).ToArray();
                    }
                    else if (command.Operation == "apply")
                    {
                        await _gate.WaitAsync(operation.Token).ConfigureAwait(false);
                        try
                        {
                            await ApplyRuntimeControlAsync(command, response, operation.Token).ConfigureAwait(false);
                        }
                        finally
                        {
                            _gate.Release();
                        }
                    }
                    else throw new ArgumentException("Unknown Runner control operation.");
                }
                catch (OperationCanceledException)
                {
                    response.Error = "Version operation cancelled or timed out. Reopen Versions to retry.";
                }
#pragma warning disable CA1031 // Report a control-boundary failure without killing the watch loop.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    response.Error = ex.Message;
                    Log.Error("Runner control: " + ex.Message);
                }
                finally
                {
                    await operation.CancelAsync().ConfigureAwait(false);
                    await monitor.ConfigureAwait(false);
                }

                try
                {
                    RunnerControlIo.WriteResponse(_host.RequestPath, response);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Error("Could not acknowledge Runner control: " + ex.Message);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The watch loop drains this task before disposing its provisioner.
        }
    }

    private async Task CancelAbandonedControlAsync(RunnerControlRequest command, CancellationTokenSource operation)
    {
        try
        {
            while (!operation.IsCancellationRequested)
            {
                await Task.Delay(100, operation.Token).ConfigureAwait(false);
                if (RunnerControlIo.ReadRequest(_host.RequestPath)?.Id != command.Id
                    || _host.ProcessId != command.RunnerProcessId)
                {
                    await operation.CancelAsync().ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
    }

    private void RequireCurrentControl(RunnerControlRequest command)
    {
        if (command.SessionId != _controlHost.SessionId || command.ExpiresUtc <= DateTime.UtcNow
            || _host.ProcessId != command.RunnerProcessId
            || command.RenderRequestId != _requestId
            || (command.PairKey is not null && command.PairKey != _runningPair?.Key)
            || RunnerControlIo.ReadRequest(_host.RequestPath)?.Id != command.Id)
        {
            throw new InvalidOperationException("The preview or host session changed. Reopen Versions and retry.");
        }
    }

    private async Task ApplyRuntimeControlAsync(
        RunnerControlRequest command, RunnerControlResponse response, CancellationToken ct)
    {
        RequireCurrentControl(command);
        SdkRuntimeSelection selection;
        if (command.Selection is { } requested) selection = requested;
        else
        {
            string value = command.Value ?? string.Empty;
            RuntimeHeaderEdit.ValidateChoice(command.Kind, value);
            selection = new()
            {
                WinAppSdk = command.Sdk ?? "latest",
                WinAppRuntime = command.Kind == "wasdk" ? value : null,
                WinUiRuntime = command.Kind == "winui" ? value : null,
            };
        }
        selection = selection.Normalize();
        RuntimeHeaderEdit edit;
        try { edit = RuntimeHeaderEdit.Read(_filePath, _requestSourceText); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException("Cannot update SDK and runtime headers in " + _filePath
                + ". Check that the file exists, is writable and is not locked, then retry. " + ex.Message, ex);
        }
        ParsedSnippetFile parsed = SnippetFileParser.Parse(edit.Text);
        WinUiOverride? winui = await ResolveWinUiTokenAsync(selection.WinUiRuntime, ct).ConfigureAwait(false);
        WinUiOverride? sdkWinui = await ResolveWinUiTokenAsync(selection.WinUiSdk, ct).ConfigureAwait(false);
        RunnerPayload? payload = ResolvePayload(parsed.PayloadDir);
        var plan = new LaunchPlan(
            await ResolveVersionAsync(selection.WinAppRuntime, ct).ConfigureAwait(false),
            await ResolveSdkAsync(selection.WinAppSdk, ct).ConfigureAwait(false),
            selection.WinUiRuntime!,
            winui?.CacheKey ?? string.Empty,
            sdkWinui?.CacheKey ?? string.Empty,
            payload?.Fingerprint ?? string.Empty,
            parsed.ProcessLaunchKey,
            _options.Packaged ?? parsed.Packaged ?? false,
            parsed.Dpi ?? 100);

        Log.Event("preparing SDK and runtime selection: " + plan.Describe());
        // Deliberately provision even for a reselection. Local packages retain the
        // existing content hash/cache behavior; filenames are not freshness evidence.
        string exe = await _provisioner.EnsureRunnerAsync(
            plan.Version, _layout.BaseRunnerDir, winui, payload,
            new Progress<ProvisionProgress>(p => Log.Detail(p.Message)), ct, plan.Sdk, sdkWinui,
            selection: ResolvedSelection(plan, winui, sdkWinui), includePrerelease: _options.Prerelease).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        RequireCurrentControl(command);
        string updated = CommitVersionSelection(edit, selection);
        ParsedSnippetFile committed = SnippetFileParser.Parse(updated);
        Snippet snippet = BuildSnippet(committed, plan, winui, sdkWinui, selection);
        Log.Detail("SDK and runtime headers saved to " + _filePath
            + ". Startup --winappsdk/--winui-sdk/--winapp-runtime/--winui-runtime overrides and their legacy aliases retired for this session.");
        // Success is acknowledged after launch. The old client normally exits first;
        // the new Runner gets the actual selection in its initial render request.
        response.IsRestarting = true;
        if (!await LaunchPreparedAsync(plan, exe, snippet, updated, firstRun: false).ConfigureAwait(false))
            throw new InvalidOperationException("Headers were saved, but the Runner could not start. See the host console; save the file to retry.");
    }

    private string CommitVersionSelection(RuntimeHeaderEdit edit, SdkRuntimeSelection selection)
    {
        string updated = edit.Commit(_filePath, selection);
        _pendingHeaderReloadText = updated != edit.Text ? updated : null;
        // Only a committed UI choice retires all startup runtime/API overrides.
        _useRuntimeHeaders = true;
        return updated;
    }
}
