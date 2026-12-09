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
using Heimdall.App.Services.Handlers;
using Heimdall.App.Services.Import;
using Heimdall.App.Services.PostConnect;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Import;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using KnownHostsImporter = Heimdall.App.Services.Import.KnownHostsImporter;

namespace Heimdall.App.Tests;

/// <summary>
/// The "Require Credential Guard" setting covers every RDP launch, embedded or external: an
/// external mstsc launch must not be a way around it.
/// </summary>
public sealed class CredentialGuardExternalLaunchTests
{
    [Theory]
    [InlineData(CredentialGuardState.Inactive)]
    [InlineData(CredentialGuardState.Indeterminate)]
    public async Task Handler_ExternalLaunchIsRefusedWithoutActiveGuard(CredentialGuardState state)
    {
        var tunnel = new CountingTunnelService();
        var detector = new StubGuard(state);
        var launcher = new CountingLauncher();
        var localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        RdpHandler handler = new(
            tunnel, new ConnectionStateMachine(), localizer, launcher, detector);

        ConnectionResult result = await handler.ConnectAsync(
            CreateServer(),
            ExternalSettings(requireGuard: true),
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.False(result.Success);
        Assert.Null(result.Session);
        Assert.Equal(localizer["ErrorEmbeddedCredentialGuardRequired"], result.ErrorMessage);
        Assert.DoesNotContain("mbedded", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(1, detector.CallCount);
        Assert.Equal(0, tunnel.SetupCallCount);
        Assert.Equal(0, launcher.LaunchCallCount);
    }

    [Fact]
    public async Task Handler_ExternalLaunchProceedsWhenGuardIsRunning()
    {
        var tunnel = new CountingTunnelService();
        var detector = new StubGuard(CredentialGuardState.Active);
        var launcher = new CountingLauncher();
        RdpHandler handler = new(
            tunnel, new ConnectionStateMachine(), new LocalizationManager(), launcher, detector);

        ConnectionResult result = await handler.ConnectAsync(
            CreateServer(),
            ExternalSettings(requireGuard: true),
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);
        Assert.Equal(1, detector.CallCount);
        Assert.Equal(1, launcher.LaunchCallCount);
    }

    [Theory]
    [InlineData(CredentialGuardState.Active)]
    [InlineData(CredentialGuardState.Inactive)]
    [InlineData(CredentialGuardState.Indeterminate)]
    public async Task Handler_ExternalLaunchProceedsWhateverTheGuardWhenSettingIsOff(
        CredentialGuardState state)
    {
        var tunnel = new CountingTunnelService();
        var detector = new StubGuard(state);
        var launcher = new CountingLauncher();
        RdpHandler handler = new(
            tunnel, new ConnectionStateMachine(), new LocalizationManager(), launcher, detector);

        ConnectionResult result = await handler.ConnectAsync(
            CreateServer(),
            ExternalSettings(requireGuard: false),
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);
        Assert.Equal(0, detector.CallCount);
        Assert.Equal(1, launcher.LaunchCallCount);
    }

    [Theory]
    [InlineData(CredentialGuardState.Inactive, RdpModeOverride.ForceExternal)]
    [InlineData(CredentialGuardState.Indeterminate, RdpModeOverride.ForceExternal)]
    [InlineData(CredentialGuardState.Inactive, RdpModeOverride.ForceEmbedded)]
    public async Task ServerList_PreCheckRefusesExternalAndEmbeddedWithoutActiveGuard(
        CredentialGuardState state,
        RdpModeOverride mode)
    {
        var detector = new StubGuard(state);
        var dialog = new RecordingDialogService();
        await using var fixture = await Fixture.CreateAsync(detector, dialog);

        bool allowed = await fixture.ViewModel.EnforceCredentialGuardAsync(
            CreateServer(),
            new AppSettings { RequireCredentialGuard = true },
            mode,
            CancellationToken.None,
            showMessage: true);

        Assert.False(allowed);
        Assert.Equal(1, detector.CallCount);
        Assert.Equal(1, dialog.ErrorCount);
        Assert.DoesNotContain("mbedded", dialog.LastErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ServerList_PreCheckAllowsExternalWhenGuardIsRunning()
    {
        var detector = new StubGuard(CredentialGuardState.Active);
        var dialog = new RecordingDialogService();
        await using var fixture = await Fixture.CreateAsync(detector, dialog);

        bool allowed = await fixture.ViewModel.EnforceCredentialGuardAsync(
            CreateServer(),
            new AppSettings { RequireCredentialGuard = true },
            RdpModeOverride.ForceExternal,
            CancellationToken.None,
            showMessage: true);

        Assert.True(allowed);
        Assert.Equal(0, dialog.ErrorCount);
    }

    [Fact]
    public async Task ServerList_PreCheckSkipsDetectionWhenSettingIsOff()
    {
        var detector = new StubGuard(CredentialGuardState.Inactive);
        var dialog = new RecordingDialogService();
        await using var fixture = await Fixture.CreateAsync(detector, dialog);

        bool allowed = await fixture.ViewModel.EnforceCredentialGuardAsync(
            CreateServer(),
            new AppSettings { RequireCredentialGuard = false },
            RdpModeOverride.ForceExternal,
            CancellationToken.None,
            showMessage: true);

        Assert.True(allowed);
        Assert.Equal(0, detector.CallCount);
        Assert.Equal(0, dialog.ErrorCount);
    }

    private static AppSettings ExternalSettings(bool requireGuard) => new()
    {
        RequireCredentialGuard = requireGuard,
        RdpArtifactCleanupDelayMs = 1,
        RdpCredentialAutofillTimeoutMs = 1
    };

    private static ServerProfileDto CreateServer() =>
        new()
        {
            Id = $"credential-guard-external-{Guid.NewGuid():N}",
            DisplayName = "Credential Guard external test",
            RemoteServer = "127.0.0.1",
            RemotePort = 3389,
            ConnectionType = "RDP",
            RdpMode = "Embedded",
            UseDirectConnection = true
        };

    private sealed class StubGuard(CredentialGuardState state) : ICredentialGuardService
    {
        public int CallCount { get; private set; }

        public Task<CredentialGuardStatus> GetStatusAsync(
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            string? failureReason = state is CredentialGuardState.Indeterminate
                ? "temporary WMI failure"
                : null;
            return Task.FromResult(new CredentialGuardStatus(state, failureReason));
        }
    }

    private sealed class CountingLauncher : IRdpExternalClientLauncher
    {
        public int LaunchCallCount { get; private set; }

        public ILaunchedRdpClientProcess? Launch(string rdpFilePath)
        {
            LaunchCallCount++;
            return new StubProcess();
        }
    }

    private sealed class StubProcess : ILaunchedRdpClientProcess
    {
        public int Id => 4242;

        public int ExitCode => 0;

        public bool EnableRaisingEvents { get; set; }

        public event EventHandler Exited
        {
            add
            {
            }
            remove
            {
            }
        }

        public void Dispose()
        {
        }
    }

    private sealed class CountingTunnelService : ITunnelService
    {
        public int SetupCallCount { get; private set; }

        public Task<TunnelSetupOutcome> SetupTunnelIfNeededAsync(
            ServerProfileDto server,
            int remotePort,
            AppSettings settings,
            CancellationToken ct,
            bool preferDistinctLoopback = false)
        {
            SetupCallCount++;
            return Task.FromResult(new TunnelSetupOutcome(
                true, false, server.RemoteServer, remotePort, (string?)null, null));
        }

        public void UpdateSettings(AppSettings settings)
        {
        }

        public Heimdall.Ssh.TunnelForwardedPortFailure? GetRecentForwardedPortFailure(
            int localPort) => null;

        public void ReleaseTunnelReference(int localPort)
        {
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _rootPath;

        private Fixture(string rootPath, ServerListViewModel viewModel)
        {
            _rootPath = rootPath;
            ViewModel = viewModel;
        }

        public ServerListViewModel ViewModel { get; }

        public static async Task<Fixture> CreateAsync(
            ICredentialGuardService guard,
            IDialogService dialog)
        {
            var rootPath = Path.Combine(
                Path.GetTempPath(), "heimdall-credential-guard-external", Guid.NewGuid().ToString("N"));
            var configManager = new ConfigManager(rootPath);
            await configManager.InitializeAsync();

            var localizer = new LocalizationManager();
            await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");

            var connectionService = new ConnectionService(
                configManager,
                localizer,
                new CountingTunnelService(),
                Array.Empty<IProtocolHandler>());

            var viewModel = new ServerListViewModel(
                configManager,
                localizer,
                new FakeUiDispatcher(),
                new ConnectionStateMachine(),
                connectionService,
                dialog,
                new NullRdpImportService(),
                new PuttySessionImporter(new FakePuttySessionRegistrySource([]), configManager),
                new KnownHostsImporter(configManager, new HostKeyStore()),
                credentialGuardService: guard);

            return new Fixture(rootPath, viewModel);
        }

        public ValueTask DisposeAsync()
        {
            ViewModel.Dispose();

            try
            {
                if (Directory.Exists(_rootPath))
                {
                    Directory.Delete(_rootPath, recursive: true);
                }
            }
            catch (DirectoryNotFoundException)
            {
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class NullRdpImportService : IRdpImportService
    {
        public Task<RdpImportPreview> PreviewAsync(string[] filePaths, CancellationToken ct) =>
            Task.FromResult(new RdpImportPreview
            {
                Entries = [],
                FilesNotFound = [],
                FilesUnreadable = []
            });

        public Task<RdpImportResult> ApplyAsync(
            RdpImportPreview preview,
            RdpImportSelection selection,
            CancellationToken ct) =>
            Task.FromResult(new RdpImportResult());
    }

    private sealed class RecordingDialogService : IDialogService
    {
        public int ErrorCount { get; private set; }

        public string? LastErrorMessage { get; private set; }

        public void ShowError(string title, string message)
        {
            ErrorCount++;
            LastErrorMessage = message;
        }

        public Task<bool> ShowConfirmAsync(string title, string message, string severity = "info") => Task.FromResult(false);

        public Task<bool?> ShowSaveDiscardCancelAsync(string title, string message) => Task.FromResult<bool?>(null);

        public Task<string?> ShowInputAsync(string title, string prompt, string? defaultValue = null) => Task.FromResult<string?>(null);

        public Task<string?> ShowPasswordInputAsync(string title, string prompt, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

        public Task<int?> ShowBulkEditPortAsync(int count, int? initialPort, CancellationToken cancellationToken) => Task.FromResult<int?>(null);

        public Task<string?> ShowBulkEditUsernameAsync(int count, string? initialUsername, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task<string?> ShowBulkEditPasswordAsync(int count, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task<ServerDialogResult?> ShowServerDialogAsync(ServerDialogViewModel? editVm = null) => Task.FromResult<ServerDialogResult?>(null);

        public Task<GatewayDialogResult?> ShowGatewayDialogAsync(GatewayDialogViewModel? editVm = null) => Task.FromResult<GatewayDialogResult?>(null);

        public Task<ScheduledTaskDialogResult?> ShowScheduledTaskDialogAsync(ScheduledTaskDialogViewModel? editVm = null) => Task.FromResult<ScheduledTaskDialogResult?>(null);

        public Task ShowPinDialogAsync(PinDialogViewModel viewModel) => Task.CompletedTask;

        public Task<PinSetupResult?> ShowPinSetupDialogAsync(PinSetupDialogViewModel viewModel) => Task.FromResult<PinSetupResult?>(null);

        public Task<SnapshotRestoreDialogResult?> ShowSnapshotRestoreDialogAsync(SnapshotRestoreDialogViewModel viewModel) => Task.FromResult<SnapshotRestoreDialogResult?>(null);

        public Task<RdpImportSelection?> ShowRdpImportDialogAsync(RdpImportDialogViewModel viewModel) => Task.FromResult<RdpImportSelection?>(null);

        public Task<ImportOutcome?> ShowImportOpenSshConfigAsync(OpenSshParseResult parseResult) => Task.FromResult<ImportOutcome?>(null);

        public Task<ImportOutcome?> ShowImportPuttySessionsAsync(PuttySessionParseResult parseResult) => Task.FromResult<ImportOutcome?>(null);

        public Task<KnownHostsImportOutcome?> ShowImportKnownHostsAsync(KnownHostsImportPreview preview) => Task.FromResult<KnownHostsImportOutcome?>(null);

        public Task ShowTrustedHostKeyDetailsAsync(TrustedHostKeyDetailsDialogViewModel viewModel) => Task.CompletedTask;

        public Task<ImportKnownHostsConflictResolution?> ShowImportKnownHostsConflictAsync(ImportKnownHostsConflictDialogViewModel viewModel)
            => Task.FromResult<ImportKnownHostsConflictResolution?>(null);

        public Task<CommandLibraryPickerResult?> ShowCommandLibraryPickerAsync(
            CommandLibraryPickerDialogViewModel viewModel,
            AutoPrefillContext? prefillContext = null,
            string? existingActionId = null,
            IReadOnlyDictionary<string, string>? existingValues = null)
            => Task.FromResult<CommandLibraryPickerResult?>(null);

        public void ShowInfo(string title, string message)
        {
        }

        public void ShowWarning(string title, string message)
        {
        }
    }
}
