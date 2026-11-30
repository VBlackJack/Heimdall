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
using System.Reflection;
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.App.Services.Import;
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;
using Heimdall.Core.Import;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.SessionDiagnostics;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using KnownHostsImporter = Heimdall.App.Services.Import.KnownHostsImporter;

namespace Heimdall.App.Tests;

/// <summary>
/// A host key the user rejected at the trust prompt is an answer, not a fault: the failed tab says
/// it and no error modal follows. Every other failure keeps its modal.
/// </summary>
public sealed class ServerListHostKeyAnswerReportTests
{
    [Theory]
    [InlineData("SSH", SshLocalizationKeys.ErrorHostKeyMismatch)]
    [InlineData("SSH", SshLocalizationKeys.ErrorSshCancelled)]
    [InlineData("SFTP", SshLocalizationKeys.ErrorHostKeyMismatch)]
    [InlineData("SFTP", SshLocalizationKeys.ErrorSshCancelled)]
    public async Task ARejectedHostKey_LeavesAFailedTabAndNoModal(string protocol, string messageKey)
    {
        await using Fixture fixture = await Fixture.CreateAsync(protocol, messageKey);

        await fixture.ViewModel.ConnectCommand.ExecuteAsync(fixture.ViewModel.Servers[0]);

        Assert.Empty(fixture.Errors);
        Assert.Equal(1, fixture.SessionFailedCount);
    }

    [Theory]
    [InlineData("SSH", SshLocalizationKeys.ErrorSshHostKeyRevoked)]
    [InlineData("SSH", SshLocalizationKeys.ErrorConnectionFailed)]
    [InlineData("SFTP", SshLocalizationKeys.ErrorSshHostKeyRevoked)]
    public async Task AnotherFailure_KeepsItsModal(string protocol, string messageKey)
    {
        await using Fixture fixture = await Fixture.CreateAsync(protocol, messageKey);

        await fixture.ViewModel.ConnectCommand.ExecuteAsync(fixture.ViewModel.Servers[0]);

        Assert.Single(fixture.Errors);
        Assert.Equal(1, fixture.SessionFailedCount);
    }

    [Fact]
    public async Task AnRdpFailureCarryingTheSameNumericCode_KeepsItsModal()
    {
        await using Fixture fixture = await Fixture.CreateAsync(
            "RDP",
            SshLocalizationKeys.ErrorConnectionFailed,
            (int)SshFailureCode.HostKeyMismatch);

        await fixture.ViewModel.ConnectCommand.ExecuteAsync(fixture.ViewModel.Servers[0]);

        Assert.Single(fixture.Errors);
    }

    [Fact]
    public async Task AnRdpFailureCarryingTheHostKeyMessageKey_KeepsItsModal()
    {
        await using Fixture fixture = await Fixture.CreateAsync("RDP", SshLocalizationKeys.ErrorHostKeyMismatch);

        await fixture.ViewModel.ConnectCommand.ExecuteAsync(fixture.ViewModel.Servers[0]);

        Assert.Single(fixture.Errors);
    }

    [Fact]
    public async Task ASilentAttempt_StaysSilentWhateverTheFailure()
    {
        await using Fixture fixture = await Fixture.CreateAsync("SSH", SshLocalizationKeys.ErrorHostKeyMismatch);

        await fixture.ViewModel.RestoreServerAsync(
            Fixture.ServerId,
            CancellationToken.None,
            failureReport: ConnectFailureReport.Silent);

        Assert.Empty(fixture.Errors);
        Assert.Equal(0, fixture.SessionFailedCount);
    }

    private sealed class FailingHandler(string protocol, SessionDiagnostic failure) : IProtocolHandler
    {
        public string Protocol { get; } = protocol;

        public Task<ConnectionResult> ConnectAsync(
            ServerProfileDto server,
            AppSettings settings,
            CancellationToken ct,
            RdpModeOverride rdpModeOverride = RdpModeOverride.UseProfile)
            => Task.FromResult(new ConnectionResult(false, "failed", null, failure));
    }

    private sealed class NullTunnelService : ITunnelService
    {
        public Task<TunnelSetupOutcome> SetupTunnelIfNeededAsync(
            ServerProfileDto server,
            int remotePort,
            AppSettings settings,
            CancellationToken ct,
            bool preferDistinctLoopback = false)
            => Task.FromResult(
                new TunnelSetupOutcome(true, false, server.RemoteServer, remotePort, (string?)null, null));

        public void UpdateSettings(AppSettings settings)
        {
        }

        public TunnelForwardedPortFailure? GetRecentForwardedPortFailure(int localPort) => null;

        public void ReleaseTunnelReference(int localPort)
        {
        }
    }

    private sealed class InlineUiDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => action();

        public T Invoke<T>(Func<T> function) => function();

        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }

        public Task InvokeAsync(Func<Task> function) => function();

        public bool CheckAccess() => true;
    }

    private sealed class UnusedRdpImportService : IRdpImportService
    {
        public Task<RdpImportPreview> PreviewAsync(string[] filePaths, CancellationToken ct)
            => throw new NotSupportedException();

        public Task<RdpImportResult> ApplyAsync(
            RdpImportPreview preview,
            RdpImportSelection selection,
            CancellationToken ct)
            => throw new NotSupportedException();
    }

    /// <summary>Counts the error notices and refuses every other dialog.</summary>
    private class CountingDialogProxy : DispatchProxy
    {
        public List<string> Errors { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IDialogService.ShowError))
            {
                Errors.Add(args?[1] as string ?? string.Empty);
                return null;
            }

            throw new NotSupportedException($"unexpected dialog call: {targetMethod?.Name}");
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        internal const string ServerId = "host-key-answer-test";

        private readonly string _rootPath;

        private Fixture(string rootPath, ServerListViewModel viewModel, CountingDialogProxy dialog)
        {
            _rootPath = rootPath;
            ViewModel = viewModel;
            Errors = dialog.Errors;
            viewModel.SessionFailed += (_, _, _, _, _, _) => SessionFailedCount++;
        }

        public ServerListViewModel ViewModel { get; }

        public List<string> Errors { get; }

        public int SessionFailedCount { get; private set; }

        public static async Task<Fixture> CreateAsync(string protocol, string messageKey, int? code = null)
        {
            string rootPath = Path.Combine(
                Path.GetTempPath(), "heimdall-hostkey-answer", Guid.NewGuid().ToString("N"));
            var configManager = new ConfigManager(rootPath);
            await configManager.InitializeAsync();

            var localizer = new LocalizationManager();
            await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");

            var handler = new FailingHandler(
                protocol,
                new SessionDiagnostic(SessionFailureStage.SshPreflight, messageKey, code));
            var connectionService = new ConnectionService(
                configManager, localizer, new NullTunnelService(), [handler]);

            IDialogService dialog = DispatchProxy.Create<IDialogService, CountingDialogProxy>();
            var viewModel = new ServerListViewModel(
                configManager,
                localizer,
                new InlineUiDispatcher(),
                new ConnectionStateMachine(),
                connectionService,
                dialog,
                new UnusedRdpImportService(),
                new PuttySessionImporter(new FakePuttySessionRegistrySource([]), configManager),
                new KnownHostsImporter(configManager, new HostKeyStore()));

            await configManager.SaveServersAsync(
            [
                new ServerProfileDto
                {
                    Id = ServerId,
                    DisplayName = "Host key answer",
                    ConnectionType = protocol,
                    RemoteServer = "server01.contoso.local",
                    SshPort = DefaultPorts.Ssh,
                    SshUsername = "operator",
                    UseDirectConnection = true
                }
            ]);
            viewModel.LoadServers(
                await configManager.LoadServersAsync(),
                await configManager.LoadSettingsAsync());

            return new Fixture(rootPath, viewModel, (CountingDialogProxy)(object)dialog);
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
            catch (IOException)
            {
            }

            return ValueTask.CompletedTask;
        }
    }
}
