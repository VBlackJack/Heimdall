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

using System.Buffers.Binary;
using System.IO;
using System.Text;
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
/// A password that reaches Plink through the temporary password file stays on disk until the
/// session ends when the launcher is not attested as the bundled build, because the first byte of
/// output proves nothing about the file having been read. The connect result says so once.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed partial class SshHandlerPlinkPasswordFileWarningTests : IDisposable
{
    private const string TrustedHost = "server01.contoso.local";
    private const string TrustedFingerprint = "SHA256:stored-test-fingerprint";
    private const int TunnelLocalPort = 49161;

    private static readonly string LocalesPath = Path.Combine(AppContext.BaseDirectory, "locales");

    // Protects a stored password through the process-global protector: pinned to the no-vault
    // baseline so a writer scheduled before this class cannot leave it locked.
    private readonly CredentialProtectorStateScope _scope = new();

    public void Dispose()
    {
        _scope.Dispose();
    }

    private enum PasswordSource
    {
        Stored,
        Typed,
        None,
    }

    [Fact]
    public async Task StoredPasswordWithAnUnattestedLauncherCarriesTheNotice()
    {
        LocalizationManager localizer = await LoadLocalizerAsync("en");

        ConnectionResult result = await ConnectAsync(
            localizer,
            PasswordSource.Stored,
            attested: false);

        string expected = localizer[SshLocalizationKeys.StatusSshPasswordFileHeldForSession];
        Assert.True(result.Success, result.ErrorMessage);
        Assert.NotEqual(SshLocalizationKeys.StatusSshPasswordFileHeldForSession, expected);
        Assert.Equal(expected, result.Warning);
    }

    [Fact]
    public async Task StoredPasswordWithTheAttestedBundledLauncherCarriesNoNotice()
    {
        LocalizationManager localizer = await LoadLocalizerAsync("en");

        ConnectionResult result = await ConnectAsync(
            localizer,
            PasswordSource.Stored,
            attested: true);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Null(result.Warning);
    }

    [Fact]
    public async Task ACredentialFreeLaunchWithAnUnattestedLauncherCarriesNoNotice()
    {
        LocalizationManager localizer = await LoadLocalizerAsync("en");

        // No password and a key file: no password file is written, so there is nothing to hold.
        ConnectionResult result = await ConnectAsync(
            localizer,
            PasswordSource.None,
            attested: false,
            withKeyFile: true);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Null(result.Warning);
    }

    [Fact]
    public async Task AnEmptyAnswerToThePasswordDialogCarriesNoNotice()
    {
        LocalizationManager localizer = await LoadLocalizerAsync("en");

        ConnectionResult result = await ConnectAsync(
            localizer,
            PasswordSource.Typed,
            attested: false,
            typedPassword: string.Empty);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Null(result.Warning);
    }

    [Fact]
    public async Task ATypedPasswordWithAnUnattestedLauncherCarriesTheNotice()
    {
        LocalizationManager localizer = await LoadLocalizerAsync("en");

        ConnectionResult result = await ConnectAsync(
            localizer,
            PasswordSource.Typed,
            attested: false,
            typedPassword: "typed-password");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(
            localizer[SshLocalizationKeys.StatusSshPasswordFileHeldForSession],
            result.Warning);
    }

    [Fact]
    public async Task ATypedPasswordWithTheAttestedBundledLauncherCarriesNoNotice()
    {
        LocalizationManager localizer = await LoadLocalizerAsync("en");

        ConnectionResult result = await ConnectAsync(
            localizer,
            PasswordSource.Typed,
            attested: true,
            typedPassword: "typed-password");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Null(result.Warning);
    }

    [Fact]
    public async Task AFailedLaunchCarriesNoNotice()
    {
        LocalizationManager localizer = await LoadLocalizerAsync("en");

        ConnectionResult result = await ConnectAsync(
            localizer,
            PasswordSource.Stored,
            attested: false,
            startFails: true);

        Assert.False(result.Success);
        Assert.Null(result.Warning);
    }

    [Fact]
    public async Task TheNoticeIsJoinedToTheCertificateWarningNotReplacedByIt()
    {
        LocalizationManager localizer = await LoadLocalizerAsync("en");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string certPath = Path.Combine(Path.GetTempPath(), $"heimdall-cert-{Guid.NewGuid():N}.pub");
        File.WriteAllText(certPath, BuildTestUserCertLine(now.AddDays(-10), now.AddDays(-1)));
        try
        {
            ConnectionResult result = await ConnectAsync(
                localizer,
                PasswordSource.Stored,
                attested: false,
                certificatePath: certPath);

            ServerProfileDto probe = new() { SshCertificatePath = certPath };
            string? certWarning = SshCertificateWarningHelper
                .EvaluateServerAndGateways(probe, new AppSettings(), localizer)
                .WarningMessage;
            string notice = localizer[SshLocalizationKeys.StatusSshPasswordFileHeldForSession];

            Assert.True(result.Success, result.ErrorMessage);
            Assert.False(string.IsNullOrWhiteSpace(certWarning));
            Assert.Equal($"{notice} {certWarning}", result.Warning);
        }
        finally
        {
            TemporaryFileCleanup.Delete(certPath);
        }
    }

    [Fact]
    public async Task TheCertificateWarningAloneIsKeptWhenNothingIsHeld()
    {
        LocalizationManager localizer = await LoadLocalizerAsync("en");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string certPath = Path.Combine(Path.GetTempPath(), $"heimdall-cert-{Guid.NewGuid():N}.pub");
        File.WriteAllText(certPath, BuildTestUserCertLine(now.AddDays(-10), now.AddDays(-1)));
        try
        {
            ConnectionResult result = await ConnectAsync(
                localizer,
                PasswordSource.Stored,
                attested: true,
                certificatePath: certPath);

            ServerProfileDto probe = new() { SshCertificatePath = certPath };
            string? certWarning = SshCertificateWarningHelper
                .EvaluateServerAndGateways(probe, new AppSettings(), localizer)
                .WarningMessage;

            Assert.True(result.Success, result.ErrorMessage);
            Assert.False(string.IsNullOrWhiteSpace(certWarning));
            Assert.Equal(certWarning, result.Warning);
        }
        finally
        {
            TemporaryFileCleanup.Delete(certPath);
        }
    }

    [Theory]
    [InlineData("en", "temporary")]
    [InlineData("fr", "temporaire")]
    [InlineData("es", "temporal")]
    public async Task TheNoticeIsTranslatedAndSaysTheFileStaysUntilTheSessionEnds(
        string locale,
        string temporaryWord)
    {
        LocalizationManager localizer = await LoadLocalizerAsync(locale);

        string text = localizer[SshLocalizationKeys.StatusSshPasswordFileHeldForSession];

        Assert.True(localizer.HasKey(SshLocalizationKeys.StatusSshPasswordFileHeldForSession));
        Assert.NotEqual(SshLocalizationKeys.StatusSshPasswordFileHeldForSession, text);
        Assert.Contains(temporaryWord, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(locale == "es" ? "sesi" : "session", text, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<LocalizationManager> LoadLocalizerAsync(string locale)
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(LocalesPath, locale);
        return localizer;
    }

    private static async Task<ConnectionResult> ConnectAsync(
        LocalizationManager localizer,
        PasswordSource passwordSource,
        bool attested,
        string? typedPassword = null,
        bool withKeyFile = false,
        bool startFails = false,
        string? certificatePath = null,
        Action<ServerProfileDto>? configure = null)
    {
        string plinkPath = Path.GetTempFileName();
        string keyPath = Path.GetTempFileName();
        string pinnedImage = Path.GetTempFileName();
        List<string> passwordFiles = [];
        ConnectionResult? result = null;
        try
        {
            HostKeyStore hostKeyStore = new();
            hostKeyStore.Trust(TrustedHost, DefaultPorts.Ssh, TrustedFingerprint);
            using SshHandler handler = CreateHandler(
                localizer,
                new HostKeyTrustService(hostKeyStore),
                new PasswordDialogService(typedPassword),
                attested
                    ? _ => new PlinkAttestationLease(
                        new FileStream(pinnedImage, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete),
                        pinnedImage)
                    : _ => PlinkAttestationLease.NotAttested,
                path =>
                {
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        lock (passwordFiles)
                        {
                            passwordFiles.Add(path);
                        }

                        File.Delete(path);
                    }
                },
                startFails
                    ? (_, _, _, _, _, _) => throw new InvalidOperationException("launch refused")
                    : (_, _, _, _, _, _) => Task.CompletedTask);
            handler.ResolveInitialTerminalSize = static (_, _, _) =>
                Task.FromResult(TerminalSizeLookup.Reported(new TerminalSize(120, 30)));

            ServerProfileDto server = new()
            {
                Id = "ssh-pwfile-notice",
                DisplayName = "pwfile notice",
                ConnectionType = "SSH",
                RemoteServer = TrustedHost,
                SshPort = DefaultPorts.Ssh,
                SshMode = "Embedded",
                SshUsername = "operator",
                SshGatewayId = "gateway-01",
                SshKeyPath = withKeyFile ? keyPath : null,
                SshCertificatePath = certificatePath,
            };
            if (passwordSource == PasswordSource.Stored)
            {
                server.SshPasswordEncrypted = CredentialProtector.Protect("stored-password");
            }

            configure?.Invoke(server);

            result = await handler.ConnectSshViaPlinkAsync(
                server,
                new AppSettings { PlinkPath = plinkPath },
                "127.0.0.1",
                TunnelLocalPort,
                usesTunnel: true,
                originalFailure: null,
                CancellationToken.None);
            return result;
        }
        finally
        {
            if (result?.Session is TerminalSessionResult terminal)
            {
                terminal.Session.Dispose();
            }

            lock (passwordFiles)
            {
                foreach (string file in passwordFiles)
                {
                    TemporaryFileCleanup.Delete(file);
                }
            }

            TemporaryFileCleanup.Delete(plinkPath);
            TemporaryFileCleanup.Delete(keyPath);
            TemporaryFileCleanup.Delete(pinnedImage);
        }
    }

    private static SshHandler CreateHandler(
        LocalizationManager localizer,
        IHostKeyTrustService hostKeyTrustService,
        IDialogService dialogService,
        Func<string?, PlinkAttestationLease> plinkAttestation,
        Action<string?> deletePlinkPasswordFile,
        SshHandler.StartPipeModeSession startPipeModeSession)
    {
        return new SshHandler(
            new NoTunnelService(),
            new ConnectionStateMachine(),
            localizer,
            new HostKeyStore(),
            hostKeyTrustService,
            AutoAcceptHostKeyVerifier.Instance,
            new X11ServerManager(new InMemoryConfigManager(), localizer),
            dialogService,
            plinkHostKeyProbe: new NeverProbedPlinkHostKeyProbe(),
            plinkPasswordFileJanitor: new PlinkPasswordFileJanitor(enumerateFiles: static _ => []),
            deletePlinkPasswordFile: deletePlinkPasswordFile,
            plinkAttestation: plinkAttestation,
            agentRegistryFactory: static _ => new SshAgentRegistry([]),
            startPipeModeSession: startPipeModeSession,
            puttySessionRegistry: new InMemoryPuttySessionRegistry());
    }

    private static string BuildTestUserCertLine(DateTimeOffset validAfter, DateTimeOffset validBefore)
    {
        using MemoryStream ms = new();
        WriteString(ms, Encoding.ASCII.GetBytes(OpenSshCertificateParser.CertEd25519));
        WriteString(ms, new byte[32]);
        WriteString(ms, new byte[32]);
        WriteUInt64(ms, 42);
        WriteUInt32(ms, (uint)OpenSshCertificateType.User);
        WriteString(ms, Encoding.UTF8.GetBytes("test-user"));
        WriteString(ms, []);
        WriteUInt64(ms, (ulong)validAfter.ToUnixTimeSeconds());
        WriteUInt64(ms, (ulong)validBefore.ToUnixTimeSeconds());
        WriteString(ms, []);
        WriteString(ms, []);
        WriteString(ms, []);
        WriteString(ms, new byte[32]);
        WriteString(ms, new byte[64]);
        return $"{OpenSshCertificateParser.CertEd25519} {Convert.ToBase64String(ms.ToArray())} test@heimdall";
    }

    private static void WriteString(Stream s, byte[] data)
    {
        WriteUInt32(s, (uint)data.Length);
        s.Write(data, 0, data.Length);
    }

    private static void WriteUInt32(Stream s, uint value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buf, value);
        s.Write(buf);
    }

    private static void WriteUInt64(Stream s, ulong value)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(buf, value);
        s.Write(buf);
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
