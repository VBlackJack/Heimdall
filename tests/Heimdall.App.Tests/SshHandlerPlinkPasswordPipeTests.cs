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
using System.IO.Pipes;
using System.Text;
using System.Text.RegularExpressions;
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.App.Services.Import;
using Heimdall.App.Services.PostConnect;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Core.Import;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.Ssh.Plink;
using Heimdall.TestSupport;

namespace Heimdall.App.Tests;

/// <summary>
/// An attested bundled launcher receives the password through a named pipe in terminal sessions,
/// never through a file. Any other launcher keeps the quoted password file.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class SshHandlerPlinkPasswordPipeTests : IDisposable
{
    private const string TrustedHost = "server01.contoso.local";
    private const string TrustedFingerprint = "SHA256:stored-test-fingerprint";
    private const int TunnelLocalPort = 49171;
    private const string ValidPipePath = @"\\.\pipe\heimdall-pw-0123456789abcdef0123456789abcdef";

    private static readonly Regex PipeArgument = new(
        @"-pwfile \\\\\.\\pipe\\(heimdall-pw-[0-9a-f]{32})(?: |$)",
        RegexOptions.CultureInvariant);

    private static readonly Regex FileArgument = new(
        "-pwfile \"([^\"]+)\"",
        RegexOptions.CultureInvariant);

    private static readonly string LocalesPath = Path.Combine(AppContext.BaseDirectory, "locales");

    // Protects a stored password through the process-global protector: pinned to the no-vault
    // baseline so a writer scheduled before this class cannot leave it locked.
    private readonly CredentialProtectorStateScope _scope = new();

    public void Dispose()
    {
        _scope.Dispose();
    }

    [Fact]
    public async Task AnAttestedLauncherGetsAPipeArgumentAndNoPasswordFileIsEverDeleted()
    {
        string? args = null;

        Outcome outcome = await ConnectAsync(attested: true, onStart: (_, a) => args = a);

        Assert.True(outcome.Result.Success, outcome.Result.ErrorMessage);
        Assert.Matches(PipeArgument, args!);
        Assert.DoesNotContain("-pwfile \"", args, StringComparison.Ordinal);
        Assert.Empty(outcome.DeletedPaths);
    }

    [Fact]
    public async Task AnUnattestedLauncherKeepsTheQuotedPasswordFile()
    {
        string? args = null;

        Outcome outcome = await ConnectAsync(attested: false, onStart: (_, a) => args = a);

        Assert.True(outcome.Result.Success, outcome.Result.ErrorMessage);
        Assert.Matches(FileArgument, args!);
        Assert.DoesNotMatch(PipeArgument, args!);
        Assert.DoesNotContain("pipe", args, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATypedPasswordWithAnAttestedLauncherAlsoTravelsThroughThePipe()
    {
        string? args = null;

        Outcome outcome = await ConnectAsync(
            attested: true,
            stored: false,
            typedPassword: "typed-password",
            onStart: (_, a) => args = a);

        Assert.True(outcome.Result.Success, outcome.Result.ErrorMessage);
        Assert.Matches(PipeArgument, args!);
        Assert.Empty(outcome.DeletedPaths);
    }

    [Fact]
    public async Task AnEmptyPasswordLaunchHasNeitherAPipeNorAFile()
    {
        string? args = null;

        Outcome outcome = await ConnectAsync(
            attested: true,
            stored: false,
            typedPassword: string.Empty,
            onStart: (_, a) => args = a);

        Assert.True(outcome.Result.Success, outcome.Result.ErrorMessage);
        Assert.DoesNotContain("-pwfile", args, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALauncherThatConnectsReadsEndOfStreamWhenNoProcessIdIsKnown()
    {
        // The fake launcher has no process, so the pipe has nobody to compare the client with:
        // it must close without a write. A client that connected at the launch reads end of stream.
        NamedPipeClientStream? client = null;
        try
        {
            Outcome outcome = await ConnectAsync(
                attested: true,
                onStart: (_, a) =>
                {
                    client = new NamedPipeClientStream(".", PipeName(a), PipeDirection.In);
                    client.Connect(5000);
                },
                disposeSession: false);

            Assert.True(outcome.Result.Success, outcome.Result.ErrorMessage);
            byte[] buffer = new byte[16];
            int read = await Task.Run(() => client!.Read(buffer, 0, buffer.Length)).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, read);
            ((TerminalSessionResult)outcome.Result.Session!).Session.Dispose();
        }
        finally
        {
            client?.Dispose();
        }
    }

    [Fact]
    public async Task AFailedLaunchLeavesNoPipeBehind()
    {
        string? name = null;

        Outcome outcome = await ConnectAsync(
            attested: true,
            onStart: (_, a) =>
            {
                name = PipeName(a);
                throw new InvalidOperationException("launch refused");
            });

        Assert.False(outcome.Result.Success);
        Assert.NotNull(name);
        AssertPipeGone(name!);
    }

    [Fact]
    public async Task ADisposedSessionLeavesNoPipeBehind()
    {
        string? name = null;
        Outcome outcome = await ConnectAsync(
            attested: true,
            onStart: (_, a) => name = PipeName(a),
            disposeSession: false);

        Assert.True(outcome.Result.Success, outcome.Result.ErrorMessage);
        ((TerminalSessionResult)outcome.Result.Session!).Session.Dispose();

        AssertPipeGone(name!);
    }

    [Fact]
    public void TheBuilderEmitsThePipePathRawAndUnquoted()
    {
        string args = SshHandler.BuildPipeModeArguments(
            keyPath: null,
            compression: false,
            agentForwarding: false,
            x11Forwarding: false,
            port: 22,
            target: "operator@server01",
            hostKeyFingerprint: "SHA256:abc",
            passwordPipePath: ValidPipePath);

        Assert.Equal(
            "-ssh -t -no-antispoof -batch -P 22 -hostkey \"SHA256:abc\" -pwfile " + ValidPipePath + " operator@server01",
            args);
    }

    [Fact]
    public void TheBuilderRefusesBothAFileAndAPipe()
    {
        Assert.Throws<ArgumentException>(() => SshHandler.BuildPipeModeArguments(
            keyPath: null,
            compression: false,
            agentForwarding: false,
            x11Forwarding: false,
            port: 22,
            target: "operator@server01",
            hostKeyFingerprint: null,
            passwordFilePath: @"C:\Temp\heimdall_ssh_pw_x",
            passwordPipePath: ValidPipePath));
    }

    [Theory]
    [InlineData(@"C:\Temp\pw")]
    [InlineData(@"\\.\pipe\")]
    [InlineData(@"\\.\pipe\Heimdall-PW")]
    [InlineData(@"\\.\pipe\a b")]
    [InlineData("\\\\.\\pipe\\a\"b")]
    [InlineData(@"\\.\pipe\heimdall-pw-0123456789ABCDEF0123456789abcdef")]
    [InlineData(@"\\.\pipe\heimdall-pw-0123456789abcdef0123456789abcde")]
    [InlineData(@"\\.\pipe\heimdall-pw-0123456789abcdef0123456789abcdef0")]
    [InlineData(@"\\.\pipe\0123456789abcdef0123456789abcdef")]
    public void TheBuilderRefusesAPathThatIsNotAHeimdallPipePath(string path)
    {
        Assert.Throws<ArgumentException>(() => SshHandler.BuildPipeModeArguments(
            keyPath: null,
            compression: false,
            agentForwarding: false,
            x11Forwarding: false,
            port: 22,
            target: "operator@server01",
            hostKeyFingerprint: null,
            passwordPipePath: path));
    }

    private static string PipeName(string args)
    {
        Match match = PipeArgument.Match(args);
        Assert.True(match.Success, args);
        return match.Groups[1].Value;
    }

    private static void AssertPipeGone(string name)
    {
        Assert.Throws<TimeoutException>(() =>
        {
            using NamedPipeClientStream client = new(".", name, PipeDirection.In);
            client.Connect(200);
        });
    }

    private sealed record Outcome(ConnectionResult Result, IReadOnlyList<string> DeletedPaths);

    private static async Task<Outcome> ConnectAsync(
        bool attested,
        Action<string, string>? onStart = null,
        bool stored = true,
        string? typedPassword = null,
        bool disposeSession = true)
    {
        string plinkPath = Path.GetTempFileName();
        string pinnedImage = Path.GetTempFileName();
        List<string> deleted = [];
        ConnectionResult? result = null;
        try
        {
            LocalizationManager localizer = new();
            await localizer.LoadAsync(LocalesPath, "en");
            HostKeyStore hostKeyStore = new();
            hostKeyStore.Trust(TrustedHost, DefaultPorts.Ssh, TrustedFingerprint);
            using SshHandler handler = new(
                new NoTunnelService(),
                new ConnectionStateMachine(),
                localizer,
                new HostKeyStore(),
                new HostKeyTrustService(hostKeyStore),
                AutoAcceptHostKeyVerifier.Instance,
                new X11ServerManager(new InMemoryConfigManager(), localizer),
                new PasswordDialogService(typedPassword),
                plinkHostKeyProbe: new NeverProbedPlinkHostKeyProbe(),
                plinkPasswordFileJanitor: new PlinkPasswordFileJanitor(enumerateFiles: static _ => []),
                deletePlinkPasswordFile: path =>
                {
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        lock (deleted)
                        {
                            deleted.Add(path);
                        }

                        File.Delete(path);
                    }
                },
                plinkAttestation: attested
                    ? _ => new PlinkAttestationLease(
                        new FileStream(pinnedImage, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete),
                        pinnedImage)
                    : _ => PlinkAttestationLease.NotAttested,
                agentRegistryFactory: static _ => new SshAgentRegistry([]),
                startPipeModeSession: (_, executable, arguments, _, _, _) =>
                {
                    onStart?.Invoke(executable, arguments);
                    return Task.CompletedTask;
                },
                puttySessionRegistry: new InMemoryPuttySessionRegistry());
            handler.ResolveInitialTerminalSize = static (_, _, _) =>
                Task.FromResult(TerminalSizeLookup.Reported(new TerminalSize(120, 30)));

            ServerProfileDto server = new()
            {
                Id = "ssh-pwpipe",
                DisplayName = "pwpipe",
                ConnectionType = "SSH",
                RemoteServer = TrustedHost,
                SshPort = DefaultPorts.Ssh,
                SshMode = "Embedded",
                SshUsername = "operator",
                SshGatewayId = "gateway-01",
            };
            if (stored)
            {
                server.SshPasswordEncrypted = CredentialProtector.Protect("stored-password");
            }

            result = await handler.ConnectSshViaPlinkAsync(
                server,
                new AppSettings { PlinkPath = plinkPath },
                "127.0.0.1",
                TunnelLocalPort,
                usesTunnel: true,
                originalFailure: null,
                CancellationToken.None);
            return new Outcome(result, deleted.ToArray());
        }
        finally
        {
            if (disposeSession && result?.Session is TerminalSessionResult terminal)
            {
                terminal.Session.Dispose();
            }

            TemporaryFileCleanup.Delete(plinkPath);
            TemporaryFileCleanup.Delete(pinnedImage);
        }
    }

    /// <summary>A direct connection: no tunnel is set up and none is released.</summary>
    private sealed class NoTunnelService : ITunnelService
    {
        public Task<TunnelSetupOutcome> SetupTunnelIfNeededAsync(
            ServerProfileDto server,
            int remotePort,
            AppSettings settings,
            CancellationToken ct,
            bool preferDistinctLoopback = false) =>
            Task.FromResult(
                new TunnelSetupOutcome(true, false, server.RemoteServer, remotePort, null, null));

        public void UpdateSettings(AppSettings settings)
        {
        }

        public TunnelForwardedPortFailure? GetRecentForwardedPortFailure(int localPort) => null;

        public void ReleaseTunnelReference(int localPort)
        {
        }
    }

    private sealed class NeverProbedPlinkHostKeyProbe : IPlinkHostKeyProbe
    {
        public Task<PlinkHostKeyPresentation?> ProbeAsync(
            string plinkPath,
            string host,
            int port,
            string? username,
            int timeoutMs,
            CancellationToken ct) =>
            Task.FromResult<PlinkHostKeyPresentation?>(null);
    }

    /// <summary>
    /// Answers the password prompt with the configured text and fails any other dialog, so a
    /// test that reaches one by mistake is loud.
    /// </summary>
    private sealed class PasswordDialogService(string? typedPassword) : IDialogService
    {
        public Task<string?> ShowPasswordInputAsync(
            string title,
            string prompt,
            CancellationToken cancellationToken = default) =>
            typedPassword is null
                ? throw new NotImplementedException()
                : Task.FromResult<string?>(typedPassword);

        public Task<bool> ShowConfirmAsync(string title, string message, string severity = "info") =>
            throw new NotImplementedException();

        public Task<bool?> ShowSaveDiscardCancelAsync(string title, string message) =>
            throw new NotImplementedException();

        public Task<string?> ShowInputAsync(string title, string prompt, string? defaultValue = null) =>
            throw new NotImplementedException();

        public Task<ServerDialogResult?> ShowServerDialogAsync(ServerDialogViewModel? editVm = null) =>
            throw new NotImplementedException();

        public Task<GatewayDialogResult?> ShowGatewayDialogAsync(GatewayDialogViewModel? editVm = null) =>
            throw new NotImplementedException();

        public Task<ScheduledTaskDialogResult?> ShowScheduledTaskDialogAsync(
            ScheduledTaskDialogViewModel? editVm = null) =>
            throw new NotImplementedException();

        public Task ShowPinDialogAsync(PinDialogViewModel viewModel) =>
            throw new NotImplementedException();

        public Task<PinSetupResult?> ShowPinSetupDialogAsync(PinSetupDialogViewModel viewModel) =>
            throw new NotImplementedException();

        public Task<SnapshotRestoreDialogResult?> ShowSnapshotRestoreDialogAsync(
            SnapshotRestoreDialogViewModel viewModel) =>
            throw new NotImplementedException();

        public Task<RdpImportSelection?> ShowRdpImportDialogAsync(RdpImportDialogViewModel viewModel) =>
            throw new NotImplementedException();

        public Task<ImportOutcome?> ShowImportOpenSshConfigAsync(OpenSshParseResult parseResult) =>
            throw new NotImplementedException();

        public Task<ImportOutcome?> ShowImportPuttySessionsAsync(PuttySessionParseResult parseResult) =>
            throw new NotImplementedException();

        public Task<KnownHostsImportOutcome?> ShowImportKnownHostsAsync(KnownHostsImportPreview preview) =>
            throw new NotImplementedException();

        public Task ShowTrustedHostKeyDetailsAsync(TrustedHostKeyDetailsDialogViewModel viewModel) =>
            throw new NotImplementedException();

        public Task<ImportKnownHostsConflictResolution?> ShowImportKnownHostsConflictAsync(
            ImportKnownHostsConflictDialogViewModel viewModel) =>
            throw new NotImplementedException();

        public Task<CommandLibraryPickerResult?> ShowCommandLibraryPickerAsync(
            CommandLibraryPickerDialogViewModel viewModel,
            AutoPrefillContext? prefillContext = null,
            string? existingActionId = null,
            IReadOnlyDictionary<string, string>? existingValues = null) =>
            throw new NotImplementedException();

        public Task<int?> ShowBulkEditPortAsync(int count, int? initialPort, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<string?> ShowBulkEditUsernameAsync(
            int count,
            string? initialUsername,
            CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<string?> ShowBulkEditPasswordAsync(int count, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public void ShowError(string title, string message) => throw new NotImplementedException();

        public void ShowInfo(string title, string message) => throw new NotImplementedException();

        public void ShowWarning(string title, string message) => throw new NotImplementedException();
    }
}
