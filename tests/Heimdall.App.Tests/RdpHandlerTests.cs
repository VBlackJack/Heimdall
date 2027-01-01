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

using System.Diagnostics;
using System.IO;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.StateMachine;

namespace Heimdall.App.Tests;

[Collection(CredentialProtectorAppCollection.Name)]
public sealed class RdpHandlerTests : IDisposable
{

    /// <summary>
    /// This class reaches CredentialProtector through the code under test without naming it.
    /// The runtime guard found it on 2026-09-20; the source census never nominated it.
    /// </summary>
    private readonly CredentialProtectorStateScope _protectorState = new();

    /// <inheritdoc />
    public void Dispose() => _protectorState.Dispose();
    [Fact]
    public async Task ProtectedFileFailureStopsLaunchAndReleasesOwnedCredential()
    {
        TrackingRdpExternalClientLauncher launcher = new();
        TrackingRdpCredentialManager credentials = new() { CredentialWritten = true };
        bool artifactDeleted = false;
        RdpHandler handler = new(
            new PassThroughTunnelService(), new ConnectionStateMachine(), new LocalizationManager(), launcher,
            credentialManager: credentials,
            decryptPassword: _ => "synthetic-password",
            deleteRdpFile: _ => artifactDeleted = true,
            sweepStaleRdpArtifacts: () => { },
            writeProtectedRdpFile: (_, _) => throw new UnauthorizedAccessException("Protection unavailable"));
        ServerProfileDto server = CreateServer("External");
        server.RdpUsername = "synthetic-user";
        server.RdpPasswordEncrypted = "synthetic-encrypted-value";

        ConnectionResult result = await handler.ConnectAsync(server, new AppSettings(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(0, launcher.LaunchCalls);
        Assert.Equal(1, credentials.WriteCalls);
        Assert.Equal(1, credentials.DeleteCalls);
        Assert.True(artifactDeleted);
    }

    /// <summary>Budget for observing a detached autofill task reach - or not reach - its fake.</summary>
    private static readonly TimeSpan AutofillObservationBudget = TimeSpan.FromSeconds(5);

    /// <summary>Budget for observing the deferred cleanup task run - or stay put.</summary>
    private static readonly TimeSpan CleanupObservationBudget = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task ConnectAsync_ForceEmbeddedUsesEmbeddedPathWithoutMutatingProfile()
    {
        var launcher = new TrackingRdpExternalClientLauncher();
        var handler = CreateHandler(launcher);
        var server = CreateServer("External");
        var settings = new AppSettings();

        var result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceEmbedded);

        Assert.True(result.Success);
        Assert.IsType<RdpSessionResult>(result.Session);
        Assert.Equal(0, launcher.LaunchCalls);
        Assert.Equal("External", server.RdpMode);
    }

    [Fact]
    public async Task ConnectAsync_ForceExternalUsesExternalLauncherWithoutMutatingProfile()
    {
        var launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        var handler = CreateHandler(launcher);
        var server = CreateServer("Embedded");
        var settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        var result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);
        Assert.Null(result.Session);
        Assert.Equal(1, launcher.LaunchCalls);
        Assert.False(string.IsNullOrWhiteSpace(launcher.LastRdpFilePath));
        Assert.Equal("Embedded", server.RdpMode);
    }

    [Fact]
    public async Task ConnectAsync_ExternalModeRequestsDistinctLoopbackTunnel()
    {
        FakeTunnelService tunnelService = new FakeTunnelService();
        var launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        var handler = CreateHandler(tunnelService, launcher);
        var server = CreateServer("Embedded");
        var settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        var result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);
        Assert.Equal(true, tunnelService.LastPreferDistinctLoopback);
    }

    [Fact]
    public async Task ConnectAsync_EmbeddedModeDoesNotRequestDistinctLoopbackTunnel()
    {
        FakeTunnelService tunnelService = new FakeTunnelService();
        var launcher = new TrackingRdpExternalClientLauncher();
        var handler = CreateHandler(tunnelService, launcher);
        var server = CreateServer("External");
        var settings = new AppSettings();

        var result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceEmbedded);

        Assert.True(result.Success);
        Assert.IsType<RdpSessionResult>(result.Session);
        Assert.Equal(false, tunnelService.LastPreferDistinctLoopback);
        Assert.Equal(0, launcher.LaunchCalls);
    }

    // The certificate question's "Reached through" line names a gateway, and it may only name
    // the gateway the tunnel carrying THIS connection was dialled through. The pane is
    // materialised later and re-reads the application's settings, which are handed out as a
    // fresh deep clone each time, so a gateway edited during a slow tunnel establishment reached
    // the question while the certificate had come through the old host. The tunnel layer settles
    // the route at the dial; the result is what carries that text across the gap.
    [Fact]
    public async Task ConnectAsync_Embedded_CarriesTheRouteTheTunnelLayerSettled()
    {
        FakeTunnelService tunnelService = new FakeTunnelService
        {
            UsesTunnel = true,
            TargetHost = "127.0.0.1",
            TargetPort = 51001,
            GatewayRoute = "Paris datacentre"
        };
        RdpHandler handler = CreateHandler(tunnelService, new TrackingRdpExternalClientLauncher());
        ServerProfileDto server = CreateServer("Embedded");
        server.UseDirectConnection = false;
        server.SshGatewayId = "gw-paris";

        // Deliberately naming a DIFFERENT city than the tunnel reported. These are the settings
        // the pane would re-read; a handler that resolved the route from them instead of taking
        // what the tunnel settled would answer "Berlin datacentre" here.
        AppSettings settings = new AppSettings
        {
            SshGateways =
            [
                new SshGatewayDto { Id = "gw-paris", Name = "Berlin datacentre", Host = "berlin" }
            ]
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceEmbedded);

        Assert.True(result.Success);
        RdpSessionResult session = Assert.IsType<RdpSessionResult>(result.Session);
        Assert.Equal("Paris datacentre", session.GatewayRoute);
    }

    // And the case that made withholding the route untenable. A tunnel that was already open is
    // reused on a hash over the chain's gateway IDENTIFIERS, which editing a gateway's host
    // leaves alone, and which two different profiles reaching one target through one chain share.
    // What shipped answered that case with no route line at all - honest, and useless in exactly
    // the situation the line exists for: two profiles named "Production", one reaching Paris and
    // one reaching Berlin, both reusing a tunnel, both asking about a certificate for "srv01"
    // with nothing on either question to tell the two sites apart.
    //
    // The tunnel layer now reports what the reused tunnel was OPENED through, so the route is
    // carried for a reused tunnel exactly as for a fresh one.
    [Fact]
    public async Task ConnectAsync_Embedded_ReusedTunnel_CarriesTheRouteThatTunnelWasOpenedThrough()
    {
        FakeTunnelService tunnelService = new FakeTunnelService
        {
            UsesTunnel = true,
            TargetHost = "127.0.0.1",
            TargetPort = 51001,
            ReusesExistingTunnel = true,
            GatewayRoute = "Paris datacentre"
        };
        RdpHandler handler = CreateHandler(tunnelService, new TrackingRdpExternalClientLauncher());
        ServerProfileDto server = CreateServer("Embedded");
        server.UseDirectConnection = false;
        server.SshGatewayId = "gw-paris";
        AppSettings settings = new AppSettings
        {
            SshGateways =
            [
                new SshGatewayDto { Id = "gw-paris", Name = "Berlin datacentre", Host = "berlin" }
            ]
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceEmbedded);

        Assert.True(result.Success);
        RdpSessionResult session = Assert.IsType<RdpSessionResult>(result.Session);

        // Paris, which is what the tunnel was dialled through. Not Berlin, which is what these
        // settings say now, and not null, which is what shipped.
        Assert.Equal("Paris datacentre", session.GatewayRoute);
        Assert.NotNull(session.GatewayRoute);
    }

    [Fact]
    public async Task ConnectAsync_ForceExternalLaunchExceptionReturnsLocalizedMstscError()
    {
        const string rawExceptionMessage = "raw mstsc launch exception";
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ExceptionToThrow = new InvalidOperationException(rawExceptionMessage)
        };
        LocalizationManager localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        RdpHandler handler = CreateHandler(new PassThroughTunnelService(), localizer, launcher);
        ServerProfileDto server = CreateServer("Embedded");
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.False(result.Success);
        Assert.Equal("mstsc.exe did not start.", result.ErrorMessage);
        Assert.NotEqual(rawExceptionMessage, result.ErrorMessage);
        Assert.Equal(1, launcher.LaunchCalls);
        Assert.False(File.Exists(launcher.LastRdpFilePath));
    }

    [Fact]
    public async Task ConnectAsync_ForceExternalInvalidGatewayReturnsLocalizedAttestationErrorWithoutLaunching()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher();
        LocalizationManager localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        RdpHandler handler = CreateHandler(new PassThroughTunnelService(), localizer, launcher);
        ServerProfileDto server = CreateServer("Embedded");
        server.RdpGateway = "invalid gateway!";
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.False(result.Success);
        Assert.Equal(localizer["RdpGatewayAttestationFailed"], result.ErrorMessage);
        Assert.Equal(0, launcher.LaunchCalls);
    }

    [Fact]
    public async Task ConnectAsync_ForeignCredential_ContinuesWithNoticeWithoutWriteOrDelete()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = false
        };
        LocalizationManager localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        int autofillCalls = 0;
        TaskCompletionSource autofillEntered =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RdpHandler handler = CreateHandler(
            launcher,
            credentialManager,
            localizer,
            (_, _, _, _, _) =>
            {
                Interlocked.Increment(ref autofillCalls);
                autofillEntered.TrySetResult();
                return Task.FromResult(true);
            });
        ServerProfileDto server = CreateCredentialedServer();
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);
        Assert.Equal(
            "An existing Windows credential is being used; Heimdall's stored credential was not injected.",
            result.Warning);
        Assert.Equal(1, credentialManager.WriteCalls);
        Assert.Equal(0, credentialManager.DeleteCalls);
        Assert.Equal(1, launcher.LaunchCalls);

        // Assert-absence. Its positive control is
        // ConnectAsync_OwnCredential_InvokesTheAutofillDelegate, which proves this very
        // fake is reached well inside the same budget when the credential is Heimdall's.
        Task settled = await Task.WhenAny(autofillEntered.Task, Task.Delay(AutofillObservationBudget));

        Assert.NotSame(autofillEntered.Task, settled);
        Assert.Equal(0, Volatile.Read(ref autofillCalls));
    }

    [Fact]
    public async Task ConnectAsync_EarlierLaunchInFlightForAnotherAccount_RefusesWithoutLaunching()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            Outcome = Heimdall.Rdp.DomainCredentialWriteOutcome.LaunchInFlightForAnotherAccount
        };
        LocalizationManager localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        RdpHandler handler = CreateHandler(launcher, credentialManager, localizer);
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            CreateCredentialedServer(),
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.False(result.Success);
        Assert.Equal(localizer["RdpErrorLaunchInFlightForAnotherAccount"], result.ErrorMessage);
        Assert.NotEqual("RdpErrorLaunchInFlightForAnotherAccount", result.ErrorMessage);
        Assert.Equal(1, credentialManager.WriteCalls);
        Assert.Equal(0, credentialManager.DeleteCalls);
        Assert.Equal(0, launcher.LaunchCalls);
    }

    [Fact]
    public async Task ConnectAsync_EarlierLaunchInFlightWithAnotherPassword_RefusesWithoutLaunching()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            Outcome = Heimdall.Rdp.DomainCredentialWriteOutcome.LaunchInFlightWithAnotherPassword
        };
        LocalizationManager localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        RdpHandler handler = CreateHandler(launcher, credentialManager, localizer);
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            CreateCredentialedServer(),
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.False(result.Success);
        Assert.Equal(localizer["RdpErrorLaunchInFlightWithAnotherPassword"], result.ErrorMessage);
        Assert.NotEqual("RdpErrorLaunchInFlightWithAnotherPassword", result.ErrorMessage);
        Assert.Equal(1, credentialManager.WriteCalls);
        Assert.Equal(0, credentialManager.DeleteCalls);
        Assert.Equal(0, launcher.LaunchCalls);
    }

    [Fact]
    public async Task ConnectAsync_UnknownCredentialOutcome_RefusesWithoutLaunching()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            Outcome = (Heimdall.Rdp.DomainCredentialWriteOutcome)int.MaxValue
        };
        LocalizationManager localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        RdpHandler handler = CreateHandler(launcher, credentialManager, localizer);
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            CreateCredentialedServer(),
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.False(result.Success);
        Assert.Equal(localizer["RdpErrorStoreCredentials"], result.ErrorMessage);
        Assert.NotEqual("RdpErrorStoreCredentials", result.ErrorMessage);
        Assert.Equal(1, credentialManager.WriteCalls);
        Assert.Equal(0, credentialManager.DeleteCalls);
        Assert.Equal(0, launcher.LaunchCalls);
    }

    [Theory]
    [InlineData("alice", "CORP", "CORP\\alice")]
    [InlineData("alice", " CORP ", "CORP\\alice")]
    [InlineData("alice", null, "alice")]
    [InlineData("alice", "  ", "alice")]
    [InlineData("OTHER\\alice", "CORP", "OTHER\\alice")]
    [InlineData("alice@corp.example", "CORP", "alice@corp.example")]
    public async Task ConnectAsync_External_StagesTheWindowsCredentialUnderTheDomainAccount(
        string userName,
        string? domain,
        string expected)
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            Outcome = Heimdall.Rdp.DomainCredentialWriteOutcome.LaunchInFlightForAnotherAccount
        };
        RdpHandler handler = CreateHandler(launcher, credentialManager, new LocalizationManager());
        ServerProfileDto server = CreateCredentialedServer();
        server.RdpUsername = userName;
        server.RdpDomain = domain;

        await handler.ConnectAsync(
            server,
            new AppSettings(),
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.Equal(expected, credentialManager.LastWriteUserName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConnectAsync_ExternalWithoutServerAuthentication_NeitherStagesNorAutofills(
        bool useGlobalDefaults)
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = true
        };
        LocalizationManager localizer = new LocalizationManager();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        int autofillCalls = 0;
        TaskCompletionSource autofillEntered =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RdpHandler handler = CreateHandler(
            launcher,
            credentialManager,
            localizer,
            (_, _, _, _, _) =>
            {
                Interlocked.Increment(ref autofillCalls);
                autofillEntered.TrySetResult();
                return Task.FromResult(true);
            });
        ServerProfileDto server = CreateCredentialedServer();
        server.RdpUseGlobalDefaults = useGlobalDefaults;
        server.RdpNla = false;
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1,
            RdpDefaultNla = false
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);
        Assert.Equal(localizer["RdpExternalNoServerAuthenticationNotice"], result.Warning);
        Assert.NotEqual("RdpExternalNoServerAuthenticationNotice", result.Warning);
        Assert.Equal(0, credentialManager.WriteCalls);
        Assert.Equal(1, launcher.LaunchCalls);

        // Assert-absence; the positive control is ConnectAsync_OwnCredential_InvokesTheAutofillDelegate,
        // which reaches this very fake inside the same budget once the server is authenticated.
        Task settled = await Task.WhenAny(autofillEntered.Task, Task.Delay(AutofillObservationBudget));

        Assert.NotSame(autofillEntered.Task, settled);
        Assert.Equal(0, Volatile.Read(ref autofillCalls));
    }

    [Fact]
    public async Task ConnectAsync_OwnCredential_InvokesTheAutofillDelegate()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = true
        };
        int autofillCalls = 0;
        TaskCompletionSource autofillEntered =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RdpHandler handler = CreateHandler(
            launcher,
            credentialManager,
            new LocalizationManager(),
            (_, _, _, _, _) =>
            {
                Interlocked.Increment(ref autofillCalls);
                autofillEntered.TrySetResult();
                return Task.FromResult(true);
            });
        ServerProfileDto server = CreateCredentialedServer();
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);

        await autofillEntered.Task.WaitAsync(AutofillObservationBudget);

        Assert.Equal(1, Volatile.Read(ref autofillCalls));
    }

    [Theory]
    [InlineData("gateway.example.test", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData(null, true)]
    [InlineData("  ", true)]
    public async Task ConnectAsync_External_StartsTheAutofillWatcherOnlyWithoutAGateway(
        string? gateway,
        bool watched)
    {
        FakeLaunchedRdpClientProcess process = new FakeLaunchedRdpClientProcess(4242);
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = process
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = true
        };
        int autofillCalls = 0;
        TaskCompletionSource autofillEntered =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RdpHandler handler = CreateHandler(
            launcher,
            credentialManager,
            new LocalizationManager(),
            (_, _, _, _, _) =>
            {
                Interlocked.Increment(ref autofillCalls);
                autofillEntered.TrySetResult();
                return Task.FromResult(true);
            });
        ServerProfileDto server = CreateCredentialedServer();
        server.RdpGateway = gateway;
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);
        Assert.Equal(1, credentialManager.WriteCalls);

        // Settled when ConnectAsync returns, so nothing is waited for: the watcher task is
        // started only when this source exists, and the exit handler holds it.
        Assert.Equal(watched, WatcherSourceOf(process) is not null);

        if (watched)
        {
            await autofillEntered.Task.WaitAsync(AutofillObservationBudget);
        }

        Assert.Equal(watched ? 1 : 0, Volatile.Read(ref autofillCalls));
    }

    /// <summary>
    /// The watcher's cancellation source, read from what the client's exit handler captured.
    /// Fails when the handler captures no such variable, so a rename cannot pass as "none".
    /// </summary>
    private static CancellationTokenSource? WatcherSourceOf(FakeLaunchedRdpClientProcess process)
    {
        const System.Reflection.BindingFlags Fields = System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.NonPublic;

        Queue<object> scopes = new Queue<object>();
        scopes.Enqueue(Assert.IsAssignableFrom<object>(process.ExitedTarget));

        while (scopes.TryDequeue(out object? scope))
        {
            foreach (System.Reflection.FieldInfo field in scope.GetType().GetFields(Fields))
            {
                if (field.FieldType == typeof(CancellationTokenSource)
                    && field.Name.Contains("autofillCancellation", StringComparison.Ordinal))
                {
                    return (CancellationTokenSource?)field.GetValue(scope);
                }

                if (field.Name.StartsWith("CS$<>", StringComparison.Ordinal)
                    && field.GetValue(scope) is object outer)
                {
                    scopes.Enqueue(outer);
                }
            }
        }

        Assert.Fail("The exit handler captures no watcher cancellation source.");
        return null;
    }

    [Fact]
    public async Task ConnectAsync_ExternalClientExits_CancelsTheAutofillWatcher()
    {
        FakeLaunchedRdpClientProcess process = new FakeLaunchedRdpClientProcess(4242);
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = process
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = true
        };
        CancellationToken observedToken = default;
        TaskCompletionSource autofillEntered =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RdpHandler handler = CreateHandler(
            launcher,
            credentialManager,
            new LocalizationManager(),
            async (_, _, _, _, token) =>
            {
                observedToken = token;
                autofillEntered.TrySetResult();
                // Model the real watcher: it polls until its own deadline and only stops
                // early when the token it was handed is cancelled.
                await Task.Delay(Timeout.Infinite, token);
                return true;
            });
        ServerProfileDto server = CreateCredentialedServer();
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 90000
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);
        await autofillEntered.Task.WaitAsync(AutofillObservationBudget);

        process.RaiseExited();

        Assert.True(
            await WaitForCancellationAsync(observedToken, AutofillObservationBudget),
            "The autofill watcher kept a token that the external client's exit cannot cancel.");
    }

    [Fact]
    public async Task ConnectAsync_ConnectTokenCancelledAfterLaunch_DoesNotBringCleanupForward()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = true
        };
        RdpHandler handler = CreateHandler(launcher, credentialManager, new LocalizationManager());
        ServerProfileDto server = CreateCredentialedServer();
        using CancellationTokenSource connectCancellation = new CancellationTokenSource();
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 60000,
            RdpCredentialAutofillTimeoutMs = 1
        };

        try
        {
            ConnectionResult result = await handler.ConnectAsync(
                server,
                settings,
                connectCancellation.Token,
                RdpModeOverride.ForceExternal);

            Assert.True(result.Success);

            // The command's own CTS is cancelled as soon as the user launches anything else.
            connectCancellation.Cancel();

            // Assert-absence. Its positive control is
            // ConnectAsync_Success_TransfersCredentialToDelayedCleanup, which proves the
            // very same cleanup path does fire once the configured delay elapses.
            Task settled = await Task.WhenAny(
                credentialManager.DeleteObserved.Task,
                Task.Delay(CleanupObservationBudget));

            Assert.NotSame(credentialManager.DeleteObserved.Task, settled);
            Assert.Equal(0, credentialManager.DeleteCalls);
            Assert.True(File.Exists(launcher.LastRdpFilePath));
        }
        finally
        {
            // The 60 s cleanup outlives this test: the artifact is ours to remove.
            if (launcher.LastRdpFilePath is not null && File.Exists(launcher.LastRdpFilePath))
            {
                File.Delete(launcher.LastRdpFilePath);
            }
        }
    }

    [Fact]
    public async Task ConnectAsync_CredentialWrittenThenLaunchFails_ReleasesImmediately()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher();
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = true
        };
        RdpHandler handler = CreateHandler(launcher, credentialManager, new LocalizationManager());
        ServerProfileDto server = CreateCredentialedServer();
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 60000,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.False(result.Success);
        Assert.Equal(1, credentialManager.WriteCalls);
        Assert.Equal(1, credentialManager.DeleteCalls);
        Assert.Equal(credentialManager.LastWriteMarker, credentialManager.LastDeleteMarker);
    }

    [Fact]
    public async Task ConnectAsync_Success_TransfersCredentialToDelayedCleanup()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = true
        };
        TaskCompletionSource cleanupDelayElapsed =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TimeSpan? requestedDelay = null;
        RdpHandler handler = CreateHandler(
            launcher,
            credentialManager,
            new LocalizationManager(),
            artifactCleanupDelay: delay =>
            {
                requestedDelay = delay;
                return cleanupDelayElapsed.Task;
            });
        ServerProfileDto server = CreateCredentialedServer();
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 60000,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);
        Assert.Equal(0, credentialManager.DeleteCalls);

        cleanupDelayElapsed.SetResult();
        await credentialManager.DeleteObserved.Task.WaitAsync(CleanupObservationBudget);

        Assert.Equal(TimeSpan.FromMilliseconds(60000), requestedDelay);
        Assert.Equal(1, credentialManager.DeleteCalls);
        Assert.Equal(credentialManager.LastWriteMarker, credentialManager.LastDeleteMarker);
    }

    // The deferred cleanup is a task nobody awaits, so it dies with the process. An exit inside
    // the window releases the entry itself, and the delayed task then finds nothing left to do.
    [Fact]
    public async Task FlushPendingCleanups_ReleasesTheCredentialAndTheFileOnce_BeforeTheDelayElapses()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = true
        };
        TaskCompletionSource cleanupDelayElapsed =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<string> deletedFiles = [];
        RdpHandler handler = CreateHandler(
            launcher,
            credentialManager,
            new LocalizationManager(),
            deleteRdpFile: path =>
            {
                deletedFiles.Add(path);
                File.Delete(path);
            },
            artifactCleanupDelay: _ => cleanupDelayElapsed.Task);
        ServerProfileDto server = CreateCredentialedServer();
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 60000,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);
        Assert.True(result.Success);
        Assert.Equal(0, credentialManager.DeleteCalls);

        int flushed = handler.FlushPendingCleanups();

        Assert.Equal(1, flushed);
        Assert.Equal(1, credentialManager.DeleteCalls);
        Assert.Equal(credentialManager.LastWriteMarker, credentialManager.LastDeleteMarker);
        Assert.Equal([launcher.LastRdpFilePath!], deletedFiles);

        // The delay now elapses in a process that is still alive: the entry is already gone.
        cleanupDelayElapsed.SetResult();
        await Task.Delay(50);
        Assert.Equal(1, credentialManager.DeleteCalls);
        Assert.Single(deletedFiles);
        Assert.Equal(0, handler.FlushPendingCleanups());
    }

    [Fact]
    public async Task FlushPendingCleanups_AfterTheDelayRan_HasNothingLeftToFlush()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = true
        };
        RdpHandler handler = CreateHandler(
            launcher,
            credentialManager,
            new LocalizationManager(),
            deleteRdpFile: File.Delete,
            artifactCleanupDelay: _ => Task.CompletedTask);
        ServerProfileDto server = CreateCredentialedServer();
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);
        Assert.True(result.Success);
        await credentialManager.DeleteObserved.Task.WaitAsync(CleanupObservationBudget);

        Assert.Equal(0, handler.FlushPendingCleanups());
        Assert.Equal(1, credentialManager.DeleteCalls);
    }

    [Fact]
    public async Task ConnectAsync_ForceExternal_DefaultSweepAlsoSweepsStaleCredentials()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = true
        };
        RdpHandler handler = CreateHandler(
            launcher,
            credentialManager,
            new LocalizationManager(),
            deleteRdpFile: File.Delete,
            artifactCleanupDelay: _ => Task.CompletedTask);
        ServerProfileDto server = CreateCredentialedServer();
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);
        Assert.Equal(1, credentialManager.SweepCalls);
    }

    [Fact]
    public async Task ConnectAsync_LauncherReturnsNull_DeletesRdpFileBeforeReturningAndReleasesCredentialOnce()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher();
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = true
        };
        RdpHandler handler = CreateHandler(launcher, credentialManager, new LocalizationManager());
        ServerProfileDto server = CreateCredentialedServer();
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 60000,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.False(result.Success);
        Assert.Equal(1, launcher.LaunchCalls);
        Assert.True(launcher.FileExistedAtLaunch);
        Assert.False(File.Exists(launcher.LastRdpFilePath));
        Assert.Equal(1, credentialManager.DeleteCalls);
        Assert.Equal(credentialManager.LastWriteMarker, credentialManager.LastDeleteMarker);
    }

    [Fact]
    public async Task ConnectAsync_CredentialReleaseThrows_StillFailsNormallyAndDeletesRdpFile()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher();
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = true,
            DeleteException = new InvalidOperationException("credential provider failure")
        };
        RdpHandler handler = CreateHandler(launcher, credentialManager, new LocalizationManager());
        ServerProfileDto server = CreateCredentialedServer();
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 60000,
            RdpCredentialAutofillTimeoutMs = 1
        };

        try
        {
            ConnectionResult result = await handler.ConnectAsync(
                server,
                settings,
                CancellationToken.None,
                RdpModeOverride.ForceExternal);

            Assert.False(result.Success);
            Assert.Equal(1, launcher.LaunchCalls);
            Assert.True(launcher.FileExistedAtLaunch);
            Assert.False(File.Exists(launcher.LastRdpFilePath));
            Assert.Equal(1, credentialManager.DeleteCalls);
        }
        finally
        {
            // Defensive: if the artifact survived, this test must not litter %TEMP%.
            if (launcher.LastRdpFilePath is not null)
            {
                File.Delete(launcher.LastRdpFilePath);
            }
        }
    }

    [Fact]
    public async Task ConnectAsync_LauncherThrows_DeletesRdpFileBeforeReturningAndReleasesCredentialOnce()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ExceptionToThrow = new InvalidOperationException("raw mstsc launch exception")
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = true
        };
        RdpHandler handler = CreateHandler(launcher, credentialManager, new LocalizationManager());
        ServerProfileDto server = CreateCredentialedServer();
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 60000,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.False(result.Success);
        Assert.Equal(1, launcher.LaunchCalls);
        Assert.True(launcher.FileExistedAtLaunch);
        Assert.False(File.Exists(launcher.LastRdpFilePath));
        Assert.Equal(1, credentialManager.DeleteCalls);
        Assert.Equal(credentialManager.LastWriteMarker, credentialManager.LastDeleteMarker);
    }

    [Fact]
    public async Task ConnectAsync_DeferredRdpFileDeletionThrowsUnauthorized_StillReleasesCredentialOnce()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = true
        };
        string? attemptedDeletePath = null;
        RdpHandler handler = CreateHandler(
            launcher,
            credentialManager,
            new LocalizationManager(),
            deleteRdpFile: (string path) =>
            {
                attemptedDeletePath = path;
                throw new UnauthorizedAccessException("access to the path is denied");
            });
        ServerProfileDto server = CreateCredentialedServer();
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        try
        {
            ConnectionResult result = await handler.ConnectAsync(
                server,
                settings,
                CancellationToken.None,
                RdpModeOverride.ForceExternal);

            Assert.True(result.Success);

            await credentialManager.DeleteObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(1, credentialManager.DeleteCalls);
            Assert.Equal(credentialManager.LastWriteMarker, credentialManager.LastDeleteMarker);
            Assert.Equal(launcher.LastRdpFilePath, attemptedDeletePath);
        }
        finally
        {
            // The injected seam never deleted anything: this test owns the artifact.
            if (launcher.LastRdpFilePath is not null)
            {
                File.Delete(launcher.LastRdpFilePath);
            }
        }
    }

    [Fact]
    public async Task ConnectAsync_SuccessfulLaunch_DefersRdpFileDeletionThenDeletesItWithTheCredential()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = true
        };
        TaskCompletionSource deleteObserved =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource cleanupDelayElapsed =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? deletedPath = null;
        RdpHandler handler = CreateHandler(
            launcher,
            credentialManager,
            new LocalizationManager(),
            deleteRdpFile: (string path) =>
            {
                deletedPath = path;
                File.Delete(path);
                deleteObserved.TrySetResult();
            },
            artifactCleanupDelay: _ => cleanupDelayElapsed.Task);
        ServerProfileDto server = CreateCredentialedServer();
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 60000,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);
        Assert.True(launcher.FileExistedAtLaunch);
        Assert.True(File.Exists(launcher.LastRdpFilePath));
        Assert.Null(deletedPath);
        Assert.Equal(0, credentialManager.DeleteCalls);

        cleanupDelayElapsed.SetResult();
        await deleteObserved.Task.WaitAsync(CleanupObservationBudget);
        await credentialManager.DeleteObserved.Task.WaitAsync(CleanupObservationBudget);

        Assert.Equal(launcher.LastRdpFilePath, deletedPath);
        Assert.False(File.Exists(launcher.LastRdpFilePath));
        Assert.Equal(1, credentialManager.DeleteCalls);
        Assert.Equal(credentialManager.LastWriteMarker, credentialManager.LastDeleteMarker);
    }

    [Fact]
    public async Task ConnectAsync_ForceExternalDecryptFailureReturnsFailureBeforeLaunching()
    {
        var launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        var handler = CreateHandler(launcher);
        var server = CreateServer("Embedded");
        server.RdpUsername = "user";
        server.RdpPasswordEncrypted = "not-valid-base64-at-all!!!";
        var settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        var result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.False(result.Success);
        Assert.NotNull(result.Failure);
        Assert.Equal(0, launcher.LaunchCalls);
    }

    [Fact]
    public async Task ConnectAsync_ForceExternalDecryptFailureReleasesTunnelReference()
    {
        FakeTunnelService tunnelService = new FakeTunnelService
        {
            UsesTunnel = true,
            TargetHost = "127.0.0.1",
            TargetPort = 53389
        };
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        RdpHandler handler = CreateHandler(tunnelService, launcher);
        ServerProfileDto server = CreateServer("Embedded");
        server.RdpUsername = "user";
        server.RdpPasswordEncrypted = "not-valid-base64-at-all!!!";
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.False(result.Success);
        Assert.NotNull(result.Failure);
        Assert.Equal(0, launcher.LaunchCalls);
        Assert.Equal(1, tunnelService.ReleaseCount);
        Assert.Equal(53389, tunnelService.ReleasedLocalPort);
    }

    [Fact]
    public async Task ConnectAsync_ForceExternalPostTunnelLaunchFailureReleasesTunnelReference()
    {
        FakeTunnelService tunnelService = new FakeTunnelService
        {
            UsesTunnel = true,
            TargetHost = "127.0.0.1",
            TargetPort = 53389
        };
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher();
        RdpHandler handler = CreateHandler(tunnelService, launcher);
        ServerProfileDto server = CreateServer("Embedded");
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.False(result.Success);
        Assert.Equal(1, launcher.LaunchCalls);
        Assert.Equal(1, tunnelService.ReleaseCount);
        Assert.Equal(53389, tunnelService.ReleasedLocalPort);
    }

    [Fact]
    public async Task ConnectAsync_ForceExternalSuccessReleasesTunnelReferenceOnProcessExit()
    {
        FakeTunnelService tunnelService = new FakeTunnelService
        {
            UsesTunnel = true,
            TargetHost = "127.0.0.1",
            TargetPort = 53389
        };
        FakeLaunchedRdpClientProcess process = new FakeLaunchedRdpClientProcess(4242);
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = process
        };
        RdpHandler handler = CreateHandler(tunnelService, launcher);
        ServerProfileDto server = CreateServer("Embedded");
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);
        Assert.Equal(0, tunnelService.ReleaseCount);

        process.RaiseExited();

        Assert.Equal(1, tunnelService.ReleaseCount);
        Assert.Equal(53389, tunnelService.ReleasedLocalPort);
    }

    [Fact]
    public async Task ConnectAsync_ForceExternal_ExitSignalCompletesWhenTheClientExits()
    {
        FakeLaunchedRdpClientProcess process = new FakeLaunchedRdpClientProcess(4242);
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = process
        };
        RdpHandler handler = CreateHandler(launcher);
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            CreateServer("Embedded"),
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);
        Assert.NotNull(result.ExternalClientExited);
        Assert.False(result.ExternalClientExited.IsCompleted);

        process.RaiseExited();

        await result.ExternalClientExited.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(result.ExternalClientExited.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task ConnectAsync_ForceExternal_ExitAfterTeardownLeavesNoStateEntry()
    {
        const string ServerId = "rdp-test";
        ConnectionStateMachine stateMachine = new ConnectionStateMachine();
        FakeLaunchedRdpClientProcess process = new FakeLaunchedRdpClientProcess(4242);
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = process
        };
        RdpHandler handler = new RdpHandler(
            new PassThroughTunnelService(),
            stateMachine,
            new LocalizationManager(),
            launcher,
            credentialManager: new TrackingRdpCredentialManager(),
            sessionSignOnMayApply: () => false);
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };
        stateMachine.TryTransition(ServerId, ConnectionState.Initializing);

        ConnectionResult result = await handler.ConnectAsync(
            CreateServer("Embedded"),
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);
        Assert.Equal(ConnectionState.LaunchedExternalClient, stateMachine.GetStateData(ServerId)?.CurrentState);

        // The pipeline tears the entry down once the launch is handed to the shell.
        stateMachine.Teardown(ServerId);
        process.RaiseExited();

        Assert.Null(stateMachine.GetStateData(ServerId));
    }

    [Fact]
    public async Task ConnectAsync_ForceExternal_ExitBeforeTeardownMovesTheEntryToDisconnected()
    {
        const string ServerId = "rdp-test";
        ConnectionStateMachine stateMachine = new ConnectionStateMachine();
        FakeLaunchedRdpClientProcess process = new FakeLaunchedRdpClientProcess(4242);
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = process
        };
        RdpHandler handler = new RdpHandler(
            new PassThroughTunnelService(),
            stateMachine,
            new LocalizationManager(),
            launcher,
            credentialManager: new TrackingRdpCredentialManager(),
            sessionSignOnMayApply: () => false);
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };
        stateMachine.TryTransition(ServerId, ConnectionState.Initializing);

        await handler.ConnectAsync(
            CreateServer("Embedded"),
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        // Proves the handler really got there: without it the final assertion could hold on an
        // entry that never left Disconnected.
        Assert.Equal(ConnectionState.LaunchedExternalClient, stateMachine.GetStateData(ServerId)?.CurrentState);

        process.RaiseExited();

        Assert.Equal(ConnectionState.Disconnected, stateMachine.GetStateData(ServerId)?.CurrentState);
    }

    [Fact]
    public void CreateStartInfo_ResolvesMstscUnderTheSystemDirectoryWithAnExplicitWorkingDirectory()
    {
        string systemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
        Assert.False(
            string.IsNullOrEmpty(systemDirectory),
            "This assertion documents the precondition: the system directory must be known.");

        ProcessStartInfo startInfo = MstscRdpExternalClientLauncher.CreateStartInfo(
            @"C:\Temp\heimdall_srv_0.rdp");

        Assert.True(
            Path.IsPathFullyQualified(startInfo.FileName),
            $"mstsc.exe must not be resolved through the CreateProcess search order: '{startInfo.FileName}'.");
        Assert.Equal(
            Path.Combine(systemDirectory, MstscRdpExternalClientLauncher.MstscExecutableName),
            startInfo.FileName);
        Assert.Equal(systemDirectory, startInfo.WorkingDirectory);
        Assert.False(startInfo.UseShellExecute);
        Assert.Equal("\"C:\\Temp\\heimdall_srv_0.rdp\"", startInfo.Arguments);
    }

    [Fact]
    public void SweepStaleRdpArtifacts_DeletesOnlyTheOrphansOlderThanTheThreshold()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"heimdall-sweep-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            DateTime utcNow = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
            string stale = WriteArtifact(directory, "heimdall_srv_stale.rdp", utcNow.AddHours(-2));
            string fresh = WriteArtifact(directory, "heimdall_srv_fresh.rdp", utcNow.AddSeconds(-30));
            string foreign = WriteArtifact(directory, "someone_else.rdp", utcNow.AddHours(-2));
            string otherKind = WriteArtifact(directory, "heimdall_ssh_pw_old.tmp", utcNow.AddHours(-2));
            List<string> deleted = [];

            int count = RdpHandler.SweepStaleRdpArtifacts(
                directory,
                RdpHandler.StaleRdpArtifactMaxAge,
                utcNow,
                path =>
                {
                    deleted.Add(path);
                    File.Delete(path);
                });

            Assert.Equal(1, count);
            Assert.Equal([stale], deleted);
            Assert.False(File.Exists(stale));
            Assert.True(File.Exists(fresh));
            Assert.True(File.Exists(foreign));
            Assert.True(File.Exists(otherKind));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SweepStaleRdpArtifacts_MissingDirectory_ReportsNothingSweptWithoutThrowing()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"heimdall-absent-{Guid.NewGuid():N}");
        bool deleteCalled = false;

        int count = RdpHandler.SweepStaleRdpArtifacts(
            directory,
            RdpHandler.StaleRdpArtifactMaxAge,
            DateTime.UtcNow,
            _ => deleteCalled = true);

        Assert.Equal(0, count);
        Assert.False(deleteCalled);
    }

    [Fact]
    public async Task ConnectAsync_ForceExternal_SweepsStaleArtifactsBeforeCreatingTheNewOne()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            CredentialWritten = true
        };
        int sweepCalls = 0;
        bool artifactExistedAtSweep = true;
        RdpHandler handler = CreateHandler(
            launcher,
            credentialManager,
            new LocalizationManager(),
            deleteRdpFile: File.Delete,
            artifactCleanupDelay: _ => Task.CompletedTask,
            sweepStaleRdpArtifacts: () =>
            {
                sweepCalls++;
                artifactExistedAtSweep = launcher.LastRdpFilePath is not null;
            });
        ServerProfileDto server = CreateCredentialedServer();
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);
        Assert.Equal(1, sweepCalls);
        Assert.False(artifactExistedAtSweep);
        Assert.NotNull(launcher.LastRdpFilePath);
        Assert.Matches(
            "^heimdall_.*\\.rdp$",
            Path.GetFileName(launcher.LastRdpFilePath!));
    }

    [Fact]
    public async Task ConnectAsync_ForceEmbedded_DoesNotSweep()
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher();
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager();
        int sweepCalls = 0;
        RdpHandler handler = CreateHandler(
            launcher,
            credentialManager,
            new LocalizationManager(),
            sweepStaleRdpArtifacts: () => sweepCalls++);
        ServerProfileDto server = CreateCredentialedServer();

        ConnectionResult result = await handler.ConnectAsync(
            server,
            new AppSettings(),
            CancellationToken.None,
            RdpModeOverride.ForceEmbedded);

        Assert.True(result.Success);
        Assert.Equal(0, sweepCalls);
    }

    private static string WriteArtifact(string directory, string fileName, DateTime lastWriteUtc)
    {
        string path = Path.Combine(directory, fileName);
        File.WriteAllText(path, "full address:s:127.0.0.1");
        File.SetLastWriteTimeUtc(path, lastWriteUtc);
        return path;
    }

    [Theory]
    [InlineData("External", RdpModeOverride.UseProfile, "External")]
    [InlineData("Embedded", RdpModeOverride.ForceExternal, "External")]
    [InlineData("External", RdpModeOverride.ForceEmbedded, "Embedded")]
    public void ResolveEffectiveMode_HonorsOneShotOverride(
        string profileMode,
        RdpModeOverride rdpModeOverride,
        string expectedMode)
    {
        var server = CreateServer(profileMode);

        var actualMode = RdpHandler.ResolveEffectiveMode(server, rdpModeOverride);

        Assert.Equal(expectedMode, actualMode);
        Assert.Equal(profileMode, server.RdpMode);
    }

    /// <summary>The line that makes the client ask for the sign-in.</summary>
    private const string PromptLine = "prompt for credentials:i:1";

    [Theory]
    [InlineData(Heimdall.Rdp.RdpClientStoredEntry.StagedByHeimdall, false, true)]
    [InlineData(Heimdall.Rdp.RdpClientStoredEntry.StagedByHeimdall, true, true)]
    [InlineData(Heimdall.Rdp.RdpClientStoredEntry.SavedOutsideHeimdall, false, false)]
    [InlineData(Heimdall.Rdp.RdpClientStoredEntry.SavedOutsideHeimdall, true, false)]
    [InlineData(Heimdall.Rdp.RdpClientStoredEntry.None, false, true)]
    [InlineData(Heimdall.Rdp.RdpClientStoredEntry.None, true, false)]
    public async Task ConnectAsync_ExternalWithoutStoredPassword_AsksForTheSignInAccordingToTheStoredEntry(
        Heimdall.Rdp.RdpClientStoredEntry entry,
        bool sessionSignOnMayApply,
        bool expectPrompt)
    {
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager { StoredEntry = entry };
        ServerProfileDto server = CreateServer("External");
        server.RdpUsername = "user";

        string content = await LaunchAndCaptureFileAsync(credentialManager, server, sessionSignOnMayApply);

        Assert.Equal(1, credentialManager.FindCalls);
        Assert.Equal(server.RemoteServer, credentialManager.LastFindHost);
        Assert.Equal(expectPrompt, content.Contains(PromptLine, StringComparison.Ordinal));
        Assert.DoesNotContain("prompt for credentials:i:0", content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConnectAsync_ExternalWithoutUserNameAndNothingStored_AsksForTheSignIn()
    {
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager();

        string content = await LaunchAndCaptureFileAsync(credentialManager, CreateServer("External"));

        Assert.Contains(PromptLine, content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConnectAsync_ExternalWithoutServerAuthentication_NeitherLooksUpNorAsks(bool storedPassword)
    {
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            StoredEntry = Heimdall.Rdp.RdpClientStoredEntry.StagedByHeimdall
        };
        ServerProfileDto server = storedPassword ? CreateCredentialedServer() : CreateServer("External");
        server.RdpUseGlobalDefaults = false;
        server.RdpNla = false;

        string content = await LaunchAndCaptureFileAsync(credentialManager, server);

        Assert.Contains("enablecredsspsupport:i:0", content, StringComparison.Ordinal);
        Assert.DoesNotContain(PromptLine, content, StringComparison.Ordinal);
        Assert.Equal(0, credentialManager.FindCalls);
    }

    [Theory]
    [InlineData(Heimdall.Rdp.DomainCredentialWriteOutcome.Written)]
    [InlineData(Heimdall.Rdp.DomainCredentialWriteOutcome.ExistingEntryKept)]
    public async Task ConnectAsync_ExternalWithStoredPassword_NeitherLooksUpNorAsks(
        Heimdall.Rdp.DomainCredentialWriteOutcome outcome)
    {
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            Outcome = outcome,
            StoredEntry = Heimdall.Rdp.RdpClientStoredEntry.StagedByHeimdall
        };

        string content = await LaunchAndCaptureFileAsync(credentialManager, CreateCredentialedServer());

        Assert.DoesNotContain(PromptLine, content, StringComparison.Ordinal);
        Assert.Equal(0, credentialManager.FindCalls);
    }

    [Fact]
    public async Task ConnectAsync_ExternalWithoutStoredPassword_LooksUpAfterTheSweep()
    {
        List<string> steps = [];
        TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
        {
            OnFindEntry = () => steps.Add("lookup")
        };

        await LaunchAndCaptureFileAsync(
            credentialManager,
            CreateServer("External"),
            sweep: () => steps.Add("sweep"));

        Assert.Equal(["sweep", "lookup"], steps);
    }

    private static async Task<string> LaunchAndCaptureFileAsync(
        TrackingRdpCredentialManager credentialManager,
        ServerProfileDto server,
        bool sessionSignOnMayApply = false,
        Action? sweep = null)
    {
        TrackingRdpExternalClientLauncher launcher = new TrackingRdpExternalClientLauncher
        {
            ProcessToReturn = new FakeLaunchedRdpClientProcess(4242)
        };
        string? content = null;
        RdpHandler handler = CreateHandler(
            launcher,
            credentialManager,
            new LocalizationManager(),
            credentialAutofill: (_, _, _, _, _) => Task.FromResult(true),
            deleteRdpFile: _ => { },
            artifactCleanupDelay: _ => Task.CompletedTask,
            sweepStaleRdpArtifacts: sweep ?? (() => { }),
            writeProtectedRdpFile: (_, written) => content = written,
            sessionSignOnMayApply: () => sessionSignOnMayApply);
        AppSettings settings = new AppSettings
        {
            RdpArtifactCleanupDelayMs = 1,
            RdpCredentialAutofillTimeoutMs = 1
        };

        ConnectionResult result = await handler.ConnectAsync(
            server,
            settings,
            CancellationToken.None,
            RdpModeOverride.ForceExternal);

        Assert.True(result.Success);
        Assert.Equal(1, launcher.LaunchCalls);
        Assert.NotNull(content);
        return content;
    }

    /// <summary>
    /// The lookup failures read the log file, and the logger has one instance, so these run alone.
    /// </summary>
    [Collection(TunnelFailureLogFileCollection.Name)]
    public sealed class StoredEntryLookupFailureTests : IDisposable
    {
        private const string CustomerHost = "payroll-rdp01.contoso.example";

        private readonly string _logDirectory =
            Path.Combine(Path.GetTempPath(), $"heimdall-rdp-lookup-log-{Guid.NewGuid():N}");

        public StoredEntryLookupFailureTests()
        {
            Heimdall.Core.Logging.FileLogger.SetEnabled(true);
            Heimdall.Core.Logging.FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
        }

        public void Dispose()
        {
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
        public async Task ConnectAsync_LookupThrows_LaunchesAsksAndLogsNothingAboutIt()
        {
            const string Sentinel = "sentinel: the log is being written";
            InvalidOperationException failure = new InvalidOperationException("lookup failed for " + CustomerHost);
            TrackingRdpCredentialManager credentialManager = new TrackingRdpCredentialManager
            {
                FindException = failure
            };

            string content = await LaunchAndCaptureFileAsync(credentialManager, CreateCustomerServer());
            Heimdall.Core.Logging.FileLogger.Warn(Sentinel);

            Assert.Equal(1, credentialManager.FindCalls);
            Assert.Contains(PromptLine, content, StringComparison.Ordinal);
            string log = ReadLog();
            Assert.Contains(Sentinel, log, StringComparison.Ordinal);
            Assert.DoesNotContain(nameof(InvalidOperationException), log, StringComparison.Ordinal);
            Assert.DoesNotContain($"0x{failure.HResult:X8}", log, StringComparison.Ordinal);
            Assert.DoesNotContain("lookup", log, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("stored sign-in", log, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("contoso", log, StringComparison.OrdinalIgnoreCase);
        }

        private static ServerProfileDto CreateCustomerServer()
        {
            ServerProfileDto server = CreateServer("External");
            server.RemoteServer = CustomerHost;
            return server;
        }

        private string ReadLog()
        {
            Heimdall.Core.Logging.FileLogger.Flush();
            return string.Join(
                Environment.NewLine,
                Directory.EnumerateFiles(_logDirectory, "heimdall_*.log").Select(File.ReadAllText));
        }
    }

    /// <summary>
    /// The gateway line is read from the log file, and the logger has one instance, so these run
    /// alone.
    /// </summary>
    [Collection(TunnelFailureLogFileCollection.Name)]
    public sealed class GatewayPromptLogTests : IDisposable
    {
        private const string Line = "RDP prompts left to the user";
        private const string Gateway = "gateway01.contoso.example";
        private const string Host = "payroll-rdp01.contoso.example";
        private const string UserName = "alice-operator";

        private readonly string _logDirectory =
            Path.Combine(Path.GetTempPath(), $"heimdall-rdp-gateway-log-{Guid.NewGuid():N}");

        public GatewayPromptLogTests()
        {
            Heimdall.Core.Logging.FileLogger.SetEnabled(true);
            Heimdall.Core.Logging.FileLogger.Initialize(_logDirectory, flushIntervalMs: 60000);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_logDirectory, recursive: true);
            }
            catch (IOException)
            {
                // A leftover temp folder is not worth failing a test over.
            }
        }

        // The same line with and without a stored password, so the log does not tell which.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ConnectAsync_ExternalGatewayProfile_LogsTheSameLineNamingNothing(bool storedPassword)
        {
            ServerProfileDto server = storedPassword ? CreateCredentialedServer() : CreateServer("External");
            server.RemoteServer = Host;
            server.RdpUsername = UserName;
            server.RdpGateway = Gateway;

            await LaunchAndCaptureFileAsync(new TrackingRdpCredentialManager(), server);

            string written = Assert.Single(ReadLogLines(), line => line.Contains(Line, StringComparison.Ordinal));
            Assert.EndsWith(
                Line + ": the profile names an RD Gateway "
                    + Heimdall.Core.Logging.LogIdentity.Profile(server.Id),
                written,
                StringComparison.Ordinal);
            Assert.DoesNotContain(Gateway, written, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Host, written, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("contoso", written, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(UserName, written, StringComparison.OrdinalIgnoreCase);
        }

        private string[] ReadLogLines()
        {
            Heimdall.Core.Logging.FileLogger.Flush();
            return Directory.EnumerateFiles(_logDirectory, "heimdall_*.log")
                .SelectMany(File.ReadAllLines)
                .ToArray();
        }
    }

    private static RdpHandler CreateHandler(IRdpExternalClientLauncher launcher)
    {
        return CreateHandler(new PassThroughTunnelService(), launcher);
    }

    private static RdpHandler CreateHandler(
        ITunnelService tunnelService,
        IRdpExternalClientLauncher launcher)
    {
        return CreateHandler(tunnelService, new LocalizationManager(), launcher);
    }

    private static RdpHandler CreateHandler(
        ITunnelService tunnelService,
        LocalizationManager localizer,
        IRdpExternalClientLauncher launcher)
    {
        return new RdpHandler(
            tunnelService,
            new ConnectionStateMachine(),
            localizer,
            launcher,
            credentialManager: new TrackingRdpCredentialManager(),
            sessionSignOnMayApply: () => false);
    }

    private static RdpHandler CreateHandler(
        IRdpExternalClientLauncher launcher,
        IRdpCredentialManager credentialManager,
        LocalizationManager localizer,
        RdpCredentialAutofillOperation? credentialAutofill = null,
        Action<string>? deleteRdpFile = null,
        Func<TimeSpan, Task>? artifactCleanupDelay = null,
        Action? sweepStaleRdpArtifacts = null,
        Action<string, string>? writeProtectedRdpFile = null,
        Func<bool>? sessionSignOnMayApply = null)
    {
        return new RdpHandler(
            new PassThroughTunnelService(),
            new ConnectionStateMachine(),
            localizer,
            launcher,
            credentialManager: credentialManager,
            decryptPassword: _ => "password",
            credentialAutofill: credentialAutofill,
            deleteRdpFile: deleteRdpFile,
            artifactCleanupDelay: artifactCleanupDelay,
            sweepStaleRdpArtifacts: sweepStaleRdpArtifacts,
            writeProtectedRdpFile: writeProtectedRdpFile,
            sessionSignOnMayApply: sessionSignOnMayApply ?? (() => false));
    }

    /// <summary>
    /// Completes when the token is cancelled. Returns false immediately for a token no
    /// source can ever cancel, so a watcher wired to CancellationToken.None is reported as
    /// uncancellable rather than as a slow cancellation.
    /// </summary>
    private static async Task<bool> WaitForCancellationAsync(CancellationToken token, TimeSpan budget)
    {
        if (!token.CanBeCanceled)
        {
            return false;
        }

        TaskCompletionSource cancelled =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (token.Register(() => cancelled.TrySetResult()))
        {
            Task settled = await Task.WhenAny(cancelled.Task, Task.Delay(budget));
            return ReferenceEquals(settled, cancelled.Task);
        }
    }

    private static ServerProfileDto CreateServer(string rdpMode) =>
        new()
        {
            Id = "rdp-test",
            DisplayName = "RDP Test",
            RemoteServer = "127.0.0.1",
            RemotePort = 3389,
            ConnectionType = "RDP",
            RdpMode = rdpMode,
            UseDirectConnection = true
        };

    private static ServerProfileDto CreateCredentialedServer()
    {
        ServerProfileDto server = CreateServer("External");
        server.RdpUsername = "user";
        server.RdpPasswordEncrypted = "encrypted";
        return server;
    }

    private sealed class PassThroughTunnelService : ITunnelService
    {
        public Task<TunnelSetupOutcome> SetupTunnelIfNeededAsync(
            ServerProfileDto server,
            int remotePort,
            AppSettings settings,
            CancellationToken ct,
            bool preferDistinctLoopback = false)
        {
            return Task.FromResult(new TunnelSetupOutcome(true, false, server.RemoteServer, remotePort, (string?)null, null));
        }

        public void UpdateSettings(AppSettings settings)
        {
        }

        public Heimdall.Ssh.TunnelForwardedPortFailure? GetRecentForwardedPortFailure(int localPort) => null;

        public void ReleaseTunnelReference(int localPort)
        {
        }
    }

    private sealed class FakeTunnelService : ITunnelService
    {
        public bool UsesTunnel { get; init; }

        /// <summary>Whether setup hands back a tunnel that was already open.</summary>
        public bool ReusesExistingTunnel { get; init; }
        public string TargetHost { get; init; } = "";
        public int TargetPort { get; init; }
        public int ReleaseCount { get; private set; }
        public int ReleasedLocalPort { get; private set; }
        public bool? LastPreferDistinctLoopback { get; private set; }

        /// <summary>
        /// The settings instance the tunnel was asked to resolve its gateway chain from.
        /// </summary>
        public AppSettings? LastSettings { get; private set; }

        /// <summary>
        /// The route the tunnel layer reports this connection was carried over, standing in for
        /// what <c>TunnelService</c> composes at the dial and reads back off a reused tunnel.
        /// </summary>
        public string? GatewayRoute { get; init; }

        public Task<TunnelSetupOutcome> SetupTunnelIfNeededAsync(
            ServerProfileDto server,
            int remotePort,
            AppSettings settings,
            CancellationToken ct,
            bool preferDistinctLoopback = false)
        {
            LastPreferDistinctLoopback = preferDistinctLoopback;
            LastSettings = settings;
            string host = UsesTunnel ? TargetHost : server.RemoteServer;
            int port = UsesTunnel ? TargetPort : remotePort;
            return Task.FromResult(
                new TunnelSetupOutcome(true, UsesTunnel, host, port, (string?)null, null)
                {
                    ReusedExistingTunnel = ReusesExistingTunnel,
                    GatewayRoute = GatewayRoute,
                });
        }

        public void UpdateSettings(AppSettings settings)
        {
        }

        public Heimdall.Ssh.TunnelForwardedPortFailure? GetRecentForwardedPortFailure(int localPort) => null;

        public void ReleaseTunnelReference(int localPort)
        {
            ReleaseCount++;
            ReleasedLocalPort = localPort;
        }
    }

    private sealed class TrackingRdpExternalClientLauncher : IRdpExternalClientLauncher
    {
        public int LaunchCalls { get; private set; }

        public string? LastRdpFilePath { get; private set; }

        public bool? FileExistedAtLaunch { get; private set; }

        public ILaunchedRdpClientProcess? ProcessToReturn { get; init; }

        public Exception? ExceptionToThrow { get; init; }

        public ILaunchedRdpClientProcess? Launch(string rdpFilePath)
        {
            LaunchCalls++;
            LastRdpFilePath = rdpFilePath;
            FileExistedAtLaunch = File.Exists(rdpFilePath);
            if (ExceptionToThrow is not null)
            {
                throw ExceptionToThrow;
            }

            return ProcessToReturn;
        }
    }

    private sealed class TrackingRdpCredentialManager : IRdpCredentialManager
    {
        public bool CredentialWritten { get; init; }

        /// <summary>When set, the write outcome reported instead of the one CredentialWritten implies.</summary>
        public Heimdall.Rdp.DomainCredentialWriteOutcome? Outcome { get; init; }

        public Exception? DeleteException { get; init; }

        public int WriteCalls { get; private set; }

        public int DeleteCalls { get; private set; }

        public string? LastWriteMarker { get; private set; }

        public string? LastWriteUserName { get; private set; }

        public string? LastDeleteMarker { get; private set; }

        public TaskCompletionSource DeleteObserved { get; } =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public string CreateOwnershipMarker()
        {
            return "Heimdall:RDP:test-launch";
        }

        public bool WriteDomainCredential(
            string targetName,
            string username,
            string password,
            string ownershipMarker,
            out Heimdall.Rdp.DomainCredentialWriteOutcome outcome,
            out string? error)
        {
            WriteCalls++;
            LastWriteUserName = username;
            LastWriteMarker = ownershipMarker;
            outcome = Outcome ?? (CredentialWritten
                ? Heimdall.Rdp.DomainCredentialWriteOutcome.Written
                : Heimdall.Rdp.DomainCredentialWriteOutcome.ExistingEntryKept);
            error = null;
            return true;
        }

        public bool DeleteCredential(
            string targetName,
            string ownershipMarker,
            out bool credentialDeleted,
            out string? error)
        {
            DeleteCalls++;
            LastDeleteMarker = ownershipMarker;
            if (DeleteException is not null)
            {
                throw DeleteException;
            }

            credentialDeleted = true;
            error = null;
            DeleteObserved.TrySetResult();
            return true;
        }

        public int SweepCalls { get; private set; }

        public int SweepStaleCredentials(Action<string>? warn)
        {
            SweepCalls++;
            return 0;
        }

        /// <summary>What the lookup of a stored entry reports.</summary>
        public Heimdall.Rdp.RdpClientStoredEntry StoredEntry { get; init; }

        public Exception? FindException { get; init; }

        /// <summary>Runs inside the lookup, so a test can see what had happened before it.</summary>
        public Action? OnFindEntry { get; init; }

        public int FindCalls { get; private set; }

        public string? LastFindHost { get; private set; }

        public Heimdall.Rdp.RdpClientStoredEntry FindEntryForRdpClient(string host)
        {
            FindCalls++;
            LastFindHost = host;
            OnFindEntry?.Invoke();
            if (FindException is not null)
            {
                throw FindException;
            }

            return StoredEntry;
        }
    }

    private sealed class FakeLaunchedRdpClientProcess(int id) : ILaunchedRdpClientProcess
    {
        private EventHandler? exited;

        public int Id { get; } = id;

        public int ExitCode => 0;

        /// <summary>What the subscribed exit handler captured.</summary>
        public object? ExitedTarget => exited?.Target;

        public bool EnableRaisingEvents { get; set; }

        public event EventHandler Exited
        {
            add => exited += value;
            remove => exited -= value;
        }

        public void RaiseExited()
        {
            EventHandler? handler = exited;
            handler?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
        }
    }
}
