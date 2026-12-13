/*
 * Copyright 2026 Julien Bombled
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System.IO;
using Heimdall.App.Services;
using Heimdall.App.Services.Import;
using Heimdall.App.Services.PostConnect;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Import;
using Heimdall.Core.Logging;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// External tool launch logs record the tool name and outcome, never the executable path.
/// Read from the bytes the logger wrote, not from the source.
/// </summary>
[Collection(TunnelFailureLogFileCollection.Name)]
public sealed class ExternalToolLaunchPathLogTests : IDisposable
{
    private const int FlushIntervalMilliseconds = 60000;

    private readonly string _logDirectory;
    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;
    private readonly string _marker = "marker" + Guid.NewGuid().ToString("N");

    public ExternalToolLaunchPathLogTests()
    {
        _logDirectory = Path.Combine(Path.GetTempPath(), $"heimdall-tool-log-{Guid.NewGuid():N}");
        FileLogger.SetEnabled(true);
        FileLogger.Initialize(_logDirectory, flushIntervalMs: FlushIntervalMilliseconds);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is not worth failing a test over.
        }
    }

    [Fact]
    public void LaunchConfigured_SuccessAndFailure_LogsToolNameWithoutExecutablePath()
    {
        ExternalToolLaunchService succeeding = new(new StubDialogService(), static _ => null);
        ExternalToolLaunchService failing = new(
            new StubDialogService(),
            static _ => throw new InvalidOperationException("boom"));
        ExternalToolDefinition tool = new()
        {
            Name = "Audit Tool",
            ExecutablePath = $@"C:\Tools\{_marker}\audit-tool.exe",
            Arguments = "--status",
        };

        succeeding.LaunchConfigured(tool, server: null, static key => key);
        failing.LaunchConfigured(tool, server: null, static key => key);

        string log = ReadLog();
        Assert.Contains("Audit Tool", log, StringComparison.Ordinal);
        Assert.Contains("succeeded", log, StringComparison.Ordinal);
        Assert.Contains("failed", log, StringComparison.Ordinal);
        Assert.DoesNotContain(_marker, log, StringComparison.Ordinal);
    }

    [Fact]
    public void LaunchDetected_SuccessAndFailure_LogsToolNameWithoutExecutablePath()
    {
        ExternalToolLaunchService succeeding = new(new StubDialogService(), static _ => null);
        ExternalToolLaunchService failing = new(
            new StubDialogService(),
            static _ => throw new InvalidOperationException("boom"));
        ExternalToolInfo tool = new()
        {
            Id = "AUDIT",
            Name = "Detected Tool",
            ProviderName = "Audit Provider",
            ExecutablePath = $@"C:\Tools\{_marker}\detected-tool.exe",
            Arguments = "--host {Host}",
        };
        ServerItemViewModel server = ServerItemViewModel.FromDto(new ServerProfileDto
        {
            Id = "server-1",
            DisplayName = "Server",
            RemoteServer = "server.example.test",
            ConnectionType = "SSH",
        });

        succeeding.LaunchDetected(tool, server, static key => key);
        failing.LaunchDetected(tool, server, static key => key);

        string log = ReadLog();
        Assert.Contains("Audit Provider/Detected Tool", log, StringComparison.Ordinal);
        Assert.Contains("succeeded", log, StringComparison.Ordinal);
        Assert.Contains("failed", log, StringComparison.Ordinal);
        Assert.DoesNotContain(_marker, log, StringComparison.Ordinal);
    }

    private string ReadLog()
    {
        FileLogger.Flush();
        string path = Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Single();
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    private sealed class StubDialogService : IDialogService
    {
        public Task<bool> ShowConfirmAsync(string title, string message, string severity = "info") =>
            Task.FromResult(false);

        public Task<bool?> ShowSaveDiscardCancelAsync(string title, string message) =>
            Task.FromResult<bool?>(null);

        public Task<string?> ShowInputAsync(string title, string prompt, string? defaultValue = null) =>
            Task.FromResult<string?>(null);

        public Task<string?> ShowPasswordInputAsync(
            string title,
            string prompt,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<ServerDialogResult?> ShowServerDialogAsync(ServerDialogViewModel? editVm = null) =>
            Task.FromResult<ServerDialogResult?>(null);

        public Task<GatewayDialogResult?> ShowGatewayDialogAsync(GatewayDialogViewModel? editVm = null) =>
            Task.FromResult<GatewayDialogResult?>(null);

        public Task<ScheduledTaskDialogResult?> ShowScheduledTaskDialogAsync(
            ScheduledTaskDialogViewModel? editVm = null) =>
            Task.FromResult<ScheduledTaskDialogResult?>(null);

        public Task ShowPinDialogAsync(PinDialogViewModel viewModel) => Task.CompletedTask;

        public Task<PinSetupResult?> ShowPinSetupDialogAsync(PinSetupDialogViewModel viewModel) =>
            Task.FromResult<PinSetupResult?>(null);

        public Task<SnapshotRestoreDialogResult?> ShowSnapshotRestoreDialogAsync(
            SnapshotRestoreDialogViewModel viewModel) =>
            Task.FromResult<SnapshotRestoreDialogResult?>(null);

        public Task<RdpImportSelection?> ShowRdpImportDialogAsync(RdpImportDialogViewModel viewModel) =>
            Task.FromResult<RdpImportSelection?>(null);

        public Task<ImportOutcome?> ShowImportOpenSshConfigAsync(OpenSshParseResult parseResult) =>
            Task.FromResult<ImportOutcome?>(null);

        public Task<ImportOutcome?> ShowImportPuttySessionsAsync(PuttySessionParseResult parseResult) =>
            Task.FromResult<ImportOutcome?>(null);

        public Task<KnownHostsImportOutcome?> ShowImportKnownHostsAsync(KnownHostsImportPreview preview) =>
            Task.FromResult<KnownHostsImportOutcome?>(null);

        public Task ShowTrustedHostKeyDetailsAsync(TrustedHostKeyDetailsDialogViewModel viewModel) =>
            Task.CompletedTask;

        public Task<ImportKnownHostsConflictResolution?> ShowImportKnownHostsConflictAsync(
            ImportKnownHostsConflictDialogViewModel viewModel) =>
            Task.FromResult<ImportKnownHostsConflictResolution?>(null);

        public Task<CommandLibraryPickerResult?> ShowCommandLibraryPickerAsync(
            CommandLibraryPickerDialogViewModel viewModel,
            AutoPrefillContext? prefillContext = null,
            string? existingActionId = null,
            IReadOnlyDictionary<string, string>? existingValues = null) =>
            Task.FromResult<CommandLibraryPickerResult?>(null);

        public Task<int?> ShowBulkEditPortAsync(
            int count,
            int? initialPort,
            CancellationToken cancellationToken) =>
            Task.FromResult<int?>(null);

        public Task<string?> ShowBulkEditUsernameAsync(
            int count,
            string? initialUsername,
            CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);

        public Task<string?> ShowBulkEditPasswordAsync(
            int count,
            CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);

        public void ShowError(string title, string message)
        {
        }

        public void ShowInfo(string title, string message)
        {
        }

        public void ShowWarning(string title, string message)
        {
        }
    }
}
