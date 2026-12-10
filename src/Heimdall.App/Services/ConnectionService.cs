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

using System.Collections.Concurrent;
using Heimdall.App.Services.Handlers;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;

namespace Heimdall.App.Services;

/// <summary>
/// Thin router over protocol-specific connection handlers.
/// Maintains shared settings state and preflight checks while delegating
/// per-protocol connection work to handler implementations.
/// </summary>
public sealed class ConnectionService : IConnectionService
{
    private bool _disposed;

    /// <summary>
    /// The warning each successful connection ended with, by session id, until the session shell
    /// takes it to show beside the connected status (which would otherwise overwrite it).
    /// </summary>
    private readonly ConcurrentDictionary<string, string> _connectWarnings = new(StringComparer.Ordinal);

    private readonly IConfigManager _configManager;
    private readonly LocalizationManager _localizer;
    private readonly ITunnelService _tunnelService;
    private readonly Dictionary<string, IProtocolHandler> _handlers;
    private Action<string>? _setStatusText;
    private Func<ServerProfileDto, Task<bool>>? _confirmExecution;
    private Func<ServerProfileDto, Task<bool>>? _confirmSshStartupTrust;
    private Func<ServerProfileDto, Task<bool>>? _confirmRemoteForwardTrust;
    private Func<string, TimeSpan, CancellationToken, Task<TerminalSizeLookup>>? _resolveInitialTerminalSize;

    private Func<string, TimeSpan, CancellationToken, Task<TerminalSizeLookup>>? _resolveInitialTerminalSizeExtended;
    private Action<string>? _plinkRetryStarting;

    /// <summary>Cached snapshot of the latest application settings.</summary>
    private AppSettings? _currentSettings;

    /// <summary>Returns the latest cached settings snapshot, if any.</summary>
    public AppSettings? CurrentSettings => _currentSettings;

    /// <summary>
    /// Protocol identifiers exposed by the handlers registered in this process.
    /// UI protocol filters consume this list so they cannot drift from the
    /// connection router's real capabilities.
    /// </summary>
    public IReadOnlyList<string> RegisteredProtocols { get; }

    /// <summary>Relay wired by the shell to surface transient status messages.</summary>
    internal Action<string>? SetStatusText
    {
        get => _setStatusText;
        set
        {
            _setStatusText = value;
            if (_handlers.TryGetValue("SSH", out var handler) && handler is SshHandler sshHandler)
            {
                sshHandler.SetStatusText = value;
            }
        }
    }

    /// <summary>
    /// Relay wired by the shell so the SSH handler can create the PTY at the size the terminal
    /// page reported for a session id, waiting at most the given time for its first report.
    /// </summary>
    internal Func<string, TimeSpan, CancellationToken, Task<TerminalSizeLookup>>? ResolveInitialTerminalSize
    {
        get => _resolveInitialTerminalSize;
        set
        {
            _resolveInitialTerminalSize = value;
            if (_handlers.TryGetValue("SSH", out IProtocolHandler? handler) && handler is SshHandler sshHandler)
            {
                sshHandler.ResolveInitialTerminalSize = value;
            }
        }
    }

    /// <summary>
    /// The same relay for a transport that cannot resize after launch (Plink): it may wait past the
    /// configured time while the terminal surface is still starting.
    /// </summary>
    internal Func<string, TimeSpan, CancellationToken, Task<TerminalSizeLookup>>? ResolveInitialTerminalSizeExtended
    {
        get => _resolveInitialTerminalSizeExtended;
        set
        {
            _resolveInitialTerminalSizeExtended = value;
            if (_handlers.TryGetValue("SSH", out IProtocolHandler? handler) && handler is SshHandler sshHandler)
            {
                sshHandler.ResolveInitialTerminalSizeExtended = value;
            }
        }
    }

    /// <summary>
    /// Relay wired by the shell so the SSH handler can say, with the server id, that an
    /// authentication failure is being retried through Plink and the pending file panel will
    /// never connect.
    /// </summary>
    internal Action<string>? PlinkRetryStarting
    {
        get => _plinkRetryStarting;
        set
        {
            _plinkRetryStarting = value;
            if (_handlers.TryGetValue("SSH", out IProtocolHandler? handler) && handler is SshHandler sshHandler)
            {
                sshHandler.PlinkRetryStarting = value;
            }
        }
    }

    /// <summary>
    /// Relay wired by the shell to confirm and trust execution of an imported profile's
    /// local-execution payload before connecting. Returns true to proceed, false to block.
    /// </summary>
    internal Func<ServerProfileDto, Task<bool>>? ConfirmExecution
    {
        get => _confirmExecution;
        set => _confirmExecution = value;
    }

    /// <summary>
    /// Relay wired by the shell to confirm an unconfirmed SSH startup command or <c>SetEnv</c>
    /// variable before opening the SSH session so approved payloads run on the first connection.
    /// </summary>
    internal Func<ServerProfileDto, Task<bool>>? ConfirmSshStartupTrust
    {
        get => _confirmSshStartupTrust;
        set => _confirmSshStartupTrust = value;
    }

    /// <summary>
    /// Relay wired by the shell to confirm an unconfirmed remote forward (<c>ssh -R</c>) before it
    /// is opened. Returns true to open it, false to connect without it.
    /// </summary>
    internal Func<ServerProfileDto, Task<bool>>? ConfirmRemoteForwardTrust
    {
        get => _confirmRemoteForwardTrust;
        set => _confirmRemoteForwardTrust = value;
    }

    public ConnectionService(
        IConfigManager configManager,
        LocalizationManager localizer,
        ITunnelService tunnelService,
        IEnumerable<IProtocolHandler> handlers)
    {
        _configManager = configManager;
        _localizer = localizer;
        _tunnelService = tunnelService;
        _handlers = handlers.ToDictionary(h => h.Protocol, StringComparer.OrdinalIgnoreCase);
        RegisteredProtocols = _handlers.Keys
            .OrderBy(protocol => protocol, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (_handlers.TryGetValue("SSH", out var handler) && handler is SshHandler sshHandler)
        {
            sshHandler.SetStatusText = _setStatusText;
            sshHandler.ResolveInitialTerminalSize = _resolveInitialTerminalSize;
            sshHandler.ResolveInitialTerminalSizeExtended = _resolveInitialTerminalSizeExtended;
            sshHandler.PlinkRetryStarting = _plinkRetryStarting;
        }

        _configManager.SettingsChanged += OnSettingsChanged;
        Core.Logging.FileLogger.Info($"ConnectionService: registered {_handlers.Count} protocol handler skeleton(s)");
    }

    /// <summary>Updates the cached settings when the configuration is saved.</summary>
    private void OnSettingsChanged(AppSettings newSettings)
    {
        _currentSettings = newSettings;
        _tunnelService.UpdateSettings(newSettings);
        Core.Logging.FileLogger.Info("ConnectionService: settings refreshed at runtime");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _configManager.SettingsChanged -= OnSettingsChanged;
    }

    /// <summary>Runs authentication preflight checks for a server's gateway.</summary>
    public PreflightResult RunPreflight(ServerProfileDto server, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(settings);

        if (SshGatewayRoute.GatewayIdFor(server, settings.GroupDefaults) is not { } gatewayId)
        {
            return PreflightResult.Ok();
        }

        var gateway = settings.SshGateways.FirstOrDefault(
            g => string.Equals(g.Id, gatewayId, StringComparison.OrdinalIgnoreCase));

        if (gateway is null)
        {
            return PreflightResult.Fail(
                SshFailureCode.Unknown,
                _localizer.Format("ErrorGatewayNotFound", gatewayId, server.DisplayName));
        }

        PreflightResult? unreadable = FindUnreadableGatewaySecret(gateway, settings.SshGateways);
        if (unreadable is not null)
        {
            return unreadable;
        }

        var connParams = ConnectionHelpers.CreateGatewayConnectionParams(
            gateway,
            settings.SshAgentPreference);
        bool isTunnel = server.ConnectionType?.Equals("RDP", StringComparison.OrdinalIgnoreCase) == true;
        return AuthPreflightChecker.Check(connParams, isTunnelMode: isTunnel);
    }

    /// <summary>
    /// Finds a gateway on the route whose stored password or passphrase cannot be decrypted.
    /// </summary>
    /// <remarks>
    /// A secret that does not decrypt - a configuration copied from another machine or Windows
    /// account, a tampered value - came back as no secret at all. The hop was then treated as
    /// agent-only, and the user was told that no SSH agent was running, or that the server had
    /// refused an agent key, when the actual problem was a password Heimdall could not read.
    /// Every hop is checked, since the unreadable one can be a parent of the gateway the session
    /// names. A route that does not resolve is left to the connection to report.
    /// </remarks>
    private PreflightResult? FindUnreadableGatewaySecret(
        SshGatewayDto gateway,
        IReadOnlyList<SshGatewayDto> gateways)
    {
        IReadOnlyList<SshGatewayDto> route;
        try
        {
            route = GatewayChainResolver.ResolveChainDtos(gateway.Id, gateways);
        }
        catch (Exception ex) when (ex is ArgumentException or GatewayChainException)
        {
            route = [gateway];
        }

        foreach (SshGatewayDto hop in route)
        {
            if (IsUnreadable(hop.SshPasswordEncrypted)
                || IsUnreadable(hop.SshKeyPassphraseEncrypted)
                || IsUnreadable(hop.SshProxyPasswordEncrypted))
            {
                return PreflightResult.Fail(
                    SshFailureCode.CredentialUnreadable,
                    _localizer.Format("ErrorGatewayCredentialUnreadable", hop.Name));
            }
        }

        return null;

        // A vault secret behind a locked vault throws instead of returning null. That is not an
        // unreadable secret, and the connection path already asks for the vault to be unlocked.
        static bool IsUnreadable(string? encrypted)
        {
            if (string.IsNullOrEmpty(encrypted))
            {
                return false;
            }

            try
            {
                return ConnectionHelpers.DecryptPassword(encrypted) is null;
            }
            catch (Heimdall.Core.Security.Vault.VaultLockedException)
            {
                return false;
            }
        }
    }

    // --- Protocol dispatch -------------------------------------------------

    public Task<ConnectionResult> ConnectRdpAsync(
        ServerProfileDto server,
        AppSettings settings,
        CancellationToken ct = default,
        RdpModeOverride rdpModeOverride = RdpModeOverride.UseProfile)
        => DispatchAsync("RDP", server, settings, ct, rdpModeOverride);

    public Task<ConnectionResult> ConnectSshAsync(
        ServerProfileDto server,
        AppSettings settings,
        CancellationToken ct = default)
        => DispatchAsync("SSH", server, settings, ct);

    public Task<ConnectionResult> ConnectSftpAsync(
        ServerProfileDto server,
        AppSettings settings,
        CancellationToken ct = default)
        => DispatchAsync("SFTP", server, settings, ct);

    public Task<ConnectionResult> ConnectSftpAsync(
        ServerProfileDto server,
        AppSettings settings,
        PinnedFingerprintVerifier? preResolvedHostKeyVerifier,
        CancellationToken ct = default)
        => DispatchAsync("SFTP", server, settings, ct, preResolvedHostKeyVerifier: preResolvedHostKeyVerifier);

    public Task<ConnectionResult> ConnectVncAsync(
        ServerProfileDto server,
        AppSettings settings,
        CancellationToken ct = default)
        => DispatchAsync("VNC", server, settings, ct);

    public Task<ConnectionResult> ConnectWebAsync(
        ServerProfileDto server,
        AppSettings settings,
        CancellationToken ct = default)
        => DispatchAsync("WEB", server, settings, ct);

    public Task<ConnectionResult> ConnectTelnetAsync(
        ServerProfileDto server,
        AppSettings settings,
        CancellationToken ct = default)
        => DispatchAsync("TELNET", server, settings, ct);

    public Task<ConnectionResult> ConnectFtpAsync(
        ServerProfileDto server,
        AppSettings settings,
        CancellationToken ct = default)
        => DispatchAsync("FTP", server, settings, ct);

    public Task<ConnectionResult> ConnectCitrixAsync(
        ServerProfileDto server,
        AppSettings settings,
        CancellationToken ct = default)
        => DispatchAsync("CITRIX", server, settings, ct);

    public Task<ConnectionResult> ConnectLocalShellAsync(
        ServerProfileDto server,
        AppSettings settings,
        CancellationToken ct = default)
        => DispatchAsync("LOCAL", server, settings, ct);

    public Task<ConnectionResult> ConnectWinRmAsync(
        ServerProfileDto server,
        AppSettings settings,
        CancellationToken ct = default)
        => DispatchAsync("WINRM", server, settings, ct);

    /// <summary>The status text followed by the connection warning, when there is one.</summary>
    internal static string WithConnectWarning(string status, string? warning)
        => string.IsNullOrEmpty(warning) ? status : status + " " + warning;

    /// <summary>
    /// Returns, and forgets, the warning the connection of this session ended with; null when
    /// there is none. Single use: a second call for the same session returns null.
    /// </summary>
    internal string? TakeConnectWarning(string sessionId)
    {
        return !string.IsNullOrEmpty(sessionId) && _connectWarnings.TryRemove(sessionId, out string? warning)
            ? warning
            : null;
    }

    /// <summary>
    /// The stop of an automatic connection whose post-connect commands are not confirmed. Logs the
    /// host and the protocol only: the display name of a quick-connect profile carries a user name.
    /// </summary>
    private ConnectionResult PostConnectConsentStop(ServerProfileDto server, string protocol)
    {
        Core.Logging.FileLogger.Info(
            $"Post-connect commands of {Core.Logging.LogIdentity.Profile(server.InventoryProfileId)} need confirmation: background connection stopped (protocol={protocol}).");
        return new ConnectionResult(
            false,
            _localizer.Format(BackgroundPrompts.PostConnectNeedKey, BackgroundPrompts.NameFor(server)),
            null);
    }

    private async Task<ConnectionResult> DispatchAsync(
        string protocol,
        ServerProfileDto server,
        AppSettings settings,
        CancellationToken ct,
        RdpModeOverride rdpModeOverride = RdpModeOverride.UseProfile,
        PinnedFingerprintVerifier? preResolvedHostKeyVerifier = null)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(settings);

        if (ProfileExecutionTrust.RequiresExecutionConfirmation(server))
        {
            // Only an answer counts as a decline: with nothing to ask, the refusal is a plain error.
            Func<ServerProfileDto, Task<bool>>? confirm = _confirmExecution;
            bool askable = confirm is not null;
            bool approved = confirm is not null
                && await confirm(server).ConfigureAwait(false);

            if (!approved)
            {
                Core.Logging.FileLogger.Info(
                    $"Connection to {Core.Logging.LogIdentity.Profile(server.InventoryProfileId)} blocked: unconfirmed local-execution payload (protocol={protocol}).");
                return new ConnectionResult(
                    false,
                    _localizer["StatusExecutionBlockedUnconfirmed"],
                    null,
                    Declined: askable);
            }
        }

        // Every path that opens a connection lands here, the split pane and its reconnect
        // included, which used to skip the group defaults and open direct where the tab tunnelled.
        GroupDefaultsDto.ApplyInherited(server, settings.GroupDefaults);

        // A connection the application made on its own never asks: with a forward that is not
        // confirmed it stops here, before any question of its own (the startup one included), and
        // records what waits for the user so the tab offers an interactive Reconnect, which asks.
        if (string.Equals(protocol, "SSH", StringComparison.OrdinalIgnoreCase)
            && ProfileExecutionTrust.RequiresRemoteForwardConfirmation(server)
            && BackgroundConnectGate.Peek(server) is { } backgroundRecorder)
        {
            backgroundRecorder.RemoteForwardNeeded = true;
            Core.Logging.FileLogger.Info(
                $"Remote forward of {Core.Logging.LogIdentity.Profile(server.InventoryProfileId)} needs confirmation: background connection stopped (protocol={protocol}).");
            return new ConnectionResult(
                false,
                _localizer.Format(BackgroundPrompts.RemoteForwardNeedKey, BackgroundPrompts.NameFor(server)),
                null);
        }

        // The steps run only on the embedded client (the SSH.NET path): an external or OpenSSH
        // connection never reaches them, so an unconfirmed set of steps does not stop it.
        if (string.Equals(protocol, "SSH", StringComparison.OrdinalIgnoreCase)
            && BackgroundConnectGate.Peek(server) is { PostConnectStepsPending: true } stepsRecorder
            && !string.Equals(server.SshMode, "External", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(server.SshMode, "OpenSsh", StringComparison.OrdinalIgnoreCase))
        {
            stepsRecorder.PostConnectConsentNeeded = true;
            return PostConnectConsentStop(server, protocol);
        }

        bool startupDeclined = false;
        if (string.Equals(protocol, "SSH", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(server.SshMode, "External", StringComparison.OrdinalIgnoreCase)
            && (!string.IsNullOrWhiteSpace(server.SshStartupCommand)
                || server.SshEnvironmentVariables is { Count: > 0 }))
        {
            if (SharedSessionIds.IsSharedProfile(server) || !server.ExecutionConfirmed)
            {
                bool startupApproved = _confirmSshStartupTrust is not null
                    && await _confirmSshStartupTrust(server).ConfigureAwait(false);
                if (!startupApproved
                    && BackgroundConnectGate.Peek(server) is { PostConnectConsentNeeded: true })
                {
                    // The question was refused for an automatic connection: nothing is written to
                    // the trust gate, the status line or the forward; the tab offers Reconnect.
                    return PostConnectConsentStop(server, protocol);
                }

                startupDeclined = !startupApproved && _confirmSshStartupTrust is not null;
                SshStartupTrustGate.Set(server, startupApproved);
                if (!startupApproved && _confirmSshStartupTrust is not null)
                {
                    _setStatusText?.Invoke(_localizer.Format(
                        "StatusPostConnectDeclined",
                        ExecutionTrustDescriber.Visible(server.DisplayName)));
                }
            }
            else
            {
                SshStartupTrustGate.Set(server, approved: true);
            }
        }

        if (ProfileExecutionTrust.RequiresRemoteForwardConfirmation(server))
        {
            await ResolveRemoteForwardAsync(protocol, server, startupDeclined).ConfigureAwait(false);
        }

        if (_handlers.TryGetValue(protocol, out var handler))
        {
            var result = preResolvedHostKeyVerifier is not null && handler is SftpHandler sftpHandler
                ? await sftpHandler.ConnectCompanionAsync(server, settings, preResolvedHostKeyVerifier, ct)
                : await handler.ConnectAsync(server, settings, ct, rdpModeOverride);
            if (result.Success
                && string.Equals(protocol, "SSH", StringComparison.OrdinalIgnoreCase)
                && AgentConfirmCoverage.IsUncovered(
                    settings.SshConfirmAgentSigning,
                    server.ConnectionType,
                    AgentConfirmCoverage.ConnectedPath(server.SshMode, result.Session),
                    server.SshAgentForwarding))
            {
                string notApplied = _localizer["StatusSshAgentConfirmNotApplied"];
                result = result with
                {
                    Warning = string.IsNullOrEmpty(result.Warning)
                        ? notApplied
                        : result.Warning + " " + notApplied,
                };
                Core.Logging.FileLogger.Warn("SSH agent signing confirmation does not apply to this connection.");
            }

            if (result.Success && !string.IsNullOrEmpty(result.Warning))
            {
                _setStatusText?.Invoke(result.Warning);
                Core.Logging.FileLogger.Warn(
                    $"Connection warning shown for {Core.Logging.LogIdentity.Profile(server.InventoryProfileId)} protocol={protocol} (the text can name a host and is not logged; the kind of warning is not known here)");
                if (string.Equals(protocol, "SSH", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrEmpty(server.Id))
                {
                    _connectWarnings[server.Id] = result.Warning;
                }
            }

            return result;
        }

        var message = _localizer.Format("ErrorUnsupportedConnectionType", protocol);
        Core.Logging.FileLogger.Error(message);
        return new ConnectionResult(false, message, null);
    }

    /// <summary>
    /// Decides whether the remote forward of <paramref name="server"/> may open: an SSH connection
    /// asks, every other protocol never opens it. A forward that is not approved is cleared on the
    /// per-connect profile, so every route (library session, external client, Plink, gateway
    /// tunnel) connects without it, and the connection goes on.
    /// </summary>
    /// <remarks>
    /// A startup command that was just declined stands for the forward too, so nothing more is
    /// asked. An approval of the startup command never does: a stored approval (a shared
    /// session's) was given for the commands alone, and the forward was not necessarily shown.
    /// </remarks>
    private async Task ResolveRemoteForwardAsync(string protocol, ServerProfileDto server, bool startupDeclined)
    {
        bool isSsh = string.Equals(protocol, "SSH", StringComparison.OrdinalIgnoreCase);
        bool approved = false;
        if (isSsh && !startupDeclined)
        {
            Func<ServerProfileDto, Task<bool>>? confirm = _confirmRemoteForwardTrust;
            approved = confirm is not null && await confirm(server).ConfigureAwait(false);
        }

        if (approved)
        {
            return;
        }

        server.RemoteBindPort = 0;
        server.RemoteLocalPort = 0;
        Core.Logging.FileLogger.Info(
            $"Remote forward of {Core.Logging.LogIdentity.Profile(server.InventoryProfileId)} not opened: not approved (protocol={protocol}).");

        // Said for every protocol but the SFTP companion of an SSH session, which would overwrite
        // the status of the session it belongs to.
        if (!string.Equals(protocol, "SFTP", StringComparison.OrdinalIgnoreCase))
        {
            _setStatusText?.Invoke(_localizer.Format(
                "StatusRemoteForwardDeclined",
                ExecutionTrustDescriber.Visible(server.DisplayName)));
        }
    }
}
