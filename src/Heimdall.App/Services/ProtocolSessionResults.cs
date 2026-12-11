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
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Heimdall.Core.SessionDiagnostics;
using Heimdall.Sftp;
using Heimdall.Ssh;

namespace Heimdall.App.Services;

/// <summary>
/// Immutable result of a connection attempt.
/// </summary>
/// <param name="Success">Whether the connection was established.</param>
/// <param name="ErrorMessage">Error description on failure; null on success.</param>
/// <param name="Session">Typed session result on success; null on failure.</param>
/// <param name="Failure">Optional structured failure details when the connection fails.</param>
/// <param name="Warning">Optional non-fatal warning to display on a successful connection.</param>
/// <param name="FallbackFrom">
/// The refusal the embedded SSH client met before the connection retried through Plink; null when
/// no such retry ran. A Plink terminal reports success once its process started, so without this
/// a password the server had just refused would read as a working connection.
/// </param>
/// <param name="ExternalClientExited">
/// Completes when the client process Heimdall launched has exited; null when no client was launched
/// or its end cannot be observed.
/// </param>
/// <param name="Declined">
/// True when the user answered the trust question with "do not run": a choice, not a failure, so
/// callers show a plain status rather than an error. False for every other failure, including the
/// fail-closed refusal made when nothing was there to ask.
/// </param>
public sealed record ConnectionResult(
    bool Success,
    string? ErrorMessage,
    ISessionResult? Session,
    SessionDiagnostic? Failure = null,
    string? Warning = null,
    SshFailureCode? FallbackFrom = null,
    Task? ExternalClientExited = null,
    bool Declined = false);

/// <summary>Wraps a <see cref="ServerProfileDto"/> for embedded RDP sessions.</summary>
/// <param name="Server">The profile the session runs on.</param>
/// <param name="TunnelPort">Local end of the SSH tunnel, or null for a direct connection.</param>
/// <param name="GatewayRoute">
/// The gateway chain the tunnel carrying this connection was opened through, as it read when
/// that tunnel was dialled; null for a direct connection and for a tunnel nothing recorded.
/// </param>
/// <remarks>
/// <para><b>Why the route travels with the result rather than being resolved on arrival.</b> The
/// pane is built from the profile snapshot the connection used, but it used to read the gateway
/// list from whatever settings the application held at the moment the pane was materialised.
/// Those are two different instants, and settings are read as a fresh deep clone each time
/// <c>ConfigManager.CurrentSettings</c> is asked, so the second instant genuinely carries edits
/// the first one never saw. Editing a gateway's host during a slow tunnel establishment then
/// named the new host in the certificate question while the certificate had come from the old
/// one - and the question's route line exists precisely to tell two machines apart.</para>
/// <para><b>Text, not the settings instance it came from.</b> Carrying the instance made this
/// record answerable only for a tunnel the same connection had just opened: a reused tunnel was
/// dialled by an earlier connection, possibly from settings this one never held, so there was
/// nothing truthful to hand over and <c>RdpHandler</c> passed null. That silence was itself the
/// defect - two identically named profiles reaching two different sites are exactly what the
/// line exists to distinguish, and both of them reusing a tunnel is precisely when both lines
/// vanished. <c>TunnelService</c> now records what each live tunnel was dialled through and
/// hands it back on reuse, so the answer is the same kind of fact in both cases.</para>
/// </remarks>
public sealed record RdpSessionResult(
    ServerProfileDto Server,
    int? TunnelPort = null,
    string? GatewayRoute = null) : ISessionResult;

/// <summary>Wraps an SSH.NET shell session.</summary>
public sealed record SshSessionResult(
    SshShellSession Session,
    bool? SessionLoggingOverride = null) : ISessionResult
{
    /// <summary>
    /// True when the connect-time execution trust prompt already ran and declined SSH startup
    /// payloads for this session so the post-connect sequence does not prompt a second time.
    /// </summary>
    public bool StartupTrustDeclined { get; init; }
}

/// <summary>Wraps a terminal session (Plink pipe mode, Telnet, or ConPTY).</summary>
public sealed record TerminalSessionResult(
    Heimdall.Terminal.ITerminalSession Session,
    string? Endpoint = null,
    bool? SessionLoggingOverride = null) : ISessionResult
{
    /// <summary>
    /// True when plink was launched with no password file and no private key file, so Kerberos or an
    /// agent key decides the sign-in. Plink always runs in batch mode; this drives the
    /// passwordless hint and the wording of a refused batch prompt.
    /// </summary>
    public bool CredentialFreeLaunch { get; init; }
}

/// <summary>
/// Bundles an SFTP browser session with the SSH connection parameters needed for sudo operations.
/// </summary>
public sealed record SftpSessionBundle(
    SftpBrowser Browser,
    SshConnectionParams SshParams,
    bool? SessionLoggingOverride = null) : ISessionResult;

/// <summary>
/// Bundles a local shell terminal session with the resolved working directory.
/// </summary>
public sealed record LocalShellBundle(
    Heimdall.Terminal.ITerminalSession? Session,
    string WorkingDirectory,
    string ShellExecutable,
    bool IsElevated = false,
    bool? SessionLoggingOverride = null,
    int? ExternalProcessId = null) : ISessionResult
{
    /// <summary>True when the shell was launched in a separate elevated window.</summary>
    public bool IsExternal => Session is null && ExternalProcessId is not null;
}

/// <summary>
/// Holds VNC connection parameters for the embedded noVNC view.
/// The proxy and WebView2 rendering are managed by <see cref="Views.EmbeddedVncView"/>.
/// </summary>
public sealed record VncSessionResult(
    string ServerId,
    string Host,
    int Port,
    string? Password = null,
    bool ViewOnly = false,
    bool? SessionLoggingOverride = null,
    string? ProfileId = null) : ISessionResult
{
    /// <summary>
    /// Lists every member but the password, which is only said to be present. The compiler's
    /// version printed it, so any log line or exception message formatting the result leaked it.
    /// </summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("ServerId = ").Append(ServerId)
            .Append(", Host = ").Append(Host)
            .Append(", Port = ").Append(Port)
            .Append(", Password = ").Append(Password is null ? "null" : "***")
            .Append(", ViewOnly = ").Append(ViewOnly)
            .Append(", SessionLoggingOverride = ").Append(SessionLoggingOverride)
            .Append(", ProfileId = ").Append(ProfileId);
        return true;
    }
}

/// <summary>
/// Holds what the embedded browser of a web profile needs. The view is
/// <see cref="Views.EmbeddedWebView"/>.
/// </summary>
/// <param name="Address">The validated http(s) address, built by <see cref="Core.Configuration.WebAddress"/>.</param>
/// <param name="Username">Answers an HTTP authentication challenge; null when the profile has none.</param>
/// <param name="Password">Decrypted password for the same challenge.</param>
public sealed record WebSessionResult(
    string ServerId,
    Uri Address,
    string? Username = null,
    string? Password = null,
    bool? SessionLoggingOverride = null) : ISessionResult
{
    /// <summary>The SSH gateway the console is reached through; null for a direct one.</summary>
    public string? GatewayId { get; init; }

    /// <summary>The local SOCKS port of that gateway's tunnel; null for a direct console.</summary>
    public int? ProxyPort { get; init; }

    /// <summary>The program the profile names for opening externally; null for the default browser.</summary>
    public string? ExternalProgram { get; init; }

    /// <summary>The arguments the profile gives that program, placeholders unexpanded.</summary>
    public string? ExternalArguments { get; init; }

    /// <summary>The profile's name, for the {ServerName} placeholder.</summary>
    public string? DisplayName { get; init; }

    /// <summary>
    /// The selector of the console's user name field, when the profile names a sign-in form;
    /// null leaves the form to the user.
    /// </summary>
    public string? SignInUsernameSelector { get; init; }

    /// <summary>The selector of that form's password field, which decides whether there is one to fill.</summary>
    public string? SignInPasswordSelector { get; init; }

    /// <summary>The selector of the button that submits the form, when the profile names one.</summary>
    public string? SignInSubmitSelector { get; init; }

    /// <summary>
    /// Whether the user has confirmed that this profile may start a local program. Decided when
    /// the session is built and false until a builder says otherwise, so a session whose builder
    /// forgot to decide asks rather than runs. It is mutable state of the tab and takes part in
    /// the record's generated equality; no caller compares sessions, which is why that is left.
    /// </summary>
    public bool ExternalExecutionConfirmed { get; set; }

    /// <summary>
    /// Whether the tab may offer to open the console outside it. Not through a gateway: an
    /// external program would not use the tunnel, which is why opening externally through one
    /// is refused at connect time too.
    /// </summary>
    public bool CanOpenExternally => ProxyPort is null;

    /// <summary>Lists every member but the password, which is only said to be present.</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("ServerId = ").Append(ServerId)
            .Append(", Address = ").Append(Address)
            .Append(", Username = ").Append(Username)
            .Append(", Password = ").Append(Password is null ? "null" : "***")
            .Append(", GatewayId = ").Append(GatewayId)
            .Append(", ProxyPort = ").Append(ProxyPort)
            .Append(", SessionLoggingOverride = ").Append(SessionLoggingOverride);
        return true;
    }
}

/// <summary>
/// Bundles an FTP browser session for use by the embedded SFTP/FTP view.
/// </summary>
public sealed record FtpSessionBundle(
    FtpBrowser Browser,
    bool? SessionLoggingOverride = null) : ISessionResult;

/// <summary>
/// Describes which Citrix launch path was selected for the current session.
/// </summary>
public enum CitrixLaunchMode
{
    Unknown = 0,
    SelfServiceCache,
    IcaFile,
    StoreFront
}

/// <summary>
/// Wraps a Citrix Workspace process handle for session lifecycle management.
/// </summary>
/// <param name="PreLaunchWindows">
/// Visible top-level windows captured immediately BEFORE the launcher process was started. The
/// view uses it to tell the new session window from a pre-existing one; taking it after the launch
/// would race single sign-on and a warm cache, which can surface the session window first.
/// </param>
public sealed record CitrixSessionResult(
    Process? Process,
    string? StoreFrontUrl = null,
    string? AppName = null,
    CitrixLaunchMode Mode = CitrixLaunchMode.Unknown,
    bool? SessionLoggingOverride = null,
    IReadOnlySet<nint>? PreLaunchWindows = null) : ISessionResult;
