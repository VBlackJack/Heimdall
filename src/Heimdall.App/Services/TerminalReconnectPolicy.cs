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

using Heimdall.App.Localization;
using Heimdall.App.ViewModels;
using Heimdall.Ssh;

namespace Heimdall.App.Services;

/// <summary>
/// Decides whether a process-backed terminal session should auto-reconnect when its
/// process exits with a non-zero code. Connection-backed protocols reconnect; local
/// or handed-off process protocols do not.
/// </summary>
internal static class TerminalReconnectPolicy
{
    internal static readonly TimeSpan ConnectTimeExitWindow = TimeSpan.FromSeconds(15);

    private const string AuthenticationFailureLogMessage = "The SSH client ended after an authentication failure.";

    public static bool ReconnectsOnProcessExit(string? connectionType)
    {
        // Local / handed-off process sessions: a non-zero exit means the process ended
        // or auth failed, never a transient drop, so do not auto-reconnect.
        if (string.Equals(connectionType, "LOCAL", StringComparison.OrdinalIgnoreCase)
            || string.Equals(connectionType, "WINRM", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Everything else (SSH via plink or native ssh.exe, Telnet, unknown) is treated as a network
        // session that may have dropped, so auto-reconnect stays enabled.
        return true;
    }

    /// <summary>
    /// Locale key of the generic explanation shown when a WinRM tab's PowerShell host ends
    /// without the remote session ever having been entered, or null for any other exit.
    /// Whatever PowerShell printed above is untranslated and unstructured, so this is the
    /// one actionable line every such failure gets, specific diagnostics aside.
    /// </summary>
    public static string? ResolveWinRmNotEnteredMessageKey(string? connectionType, int exitCode)
        => string.Equals(connectionType, "WINRM", StringComparison.OrdinalIgnoreCase)
            && exitCode == Heimdall.App.Services.WinRm.WinRmPowerShellLaunchBuilder.RemoteSessionNotEnteredExitCode
                ? "ErrorWinRmSessionNotEntered"
                : null;

    /// <summary>
    /// Locale key of the hint shown when a session launched without any credential (Kerberos or
    /// a Pageant key) ended with a failure inside the connect-time window, or null otherwise.
    /// <paramref name="connectTimeExit"/> is the result of
    /// <see cref="SuppressesConnectTimeProcessExit"/>, so the window is defined in one place.
    /// A user-initiated disconnect kills the process with a non-zero code, which is not a
    /// server refusal, so it never gets the hint.
    /// </summary>
    public static string? ResolveCredentialFreeExitMessageKey(
        bool credentialFree,
        int exitCode,
        bool connectTimeExit,
        bool userInitiatedDisconnect)
        => credentialFree && exitCode != 0 && connectTimeExit && !userInitiatedDisconnect
            ? SshLocalizationKeys.ErrorSshPasswordlessSignInFailed
            : null;

    /// <summary>
    /// Text of the disconnected panel's detail block: the resolved reason first, then the
    /// generic disconnect detail (the exit code) on a second line. Either part may be absent.
    /// </summary>
    public static string? ComposePanelDetail(string? reason, string? disconnectDetail)
    {
        bool hasReason = !string.IsNullOrWhiteSpace(reason);
        bool hasDetail = !string.IsNullOrWhiteSpace(disconnectDetail);
        if (hasReason && hasDetail)
        {
            return reason + "\n" + disconnectDetail;
        }

        return hasReason ? reason : hasDetail ? disconnectDetail : null;
    }

    /// <summary>
    /// Whether a late early-output diagnostic may still write the handed-off status. The session
    /// output and its exit are delivered by separate threads, so the last chunk can reach the
    /// dispatcher after the end of the session was already applied: writing the handed-off status
    /// then would leave a dead session looking alive (no Reconnect, Disconnect shown, counted at
    /// quit). The pane status is the fact that the session is over: it is written on the
    /// dispatcher only, and a re-attach writes the connected status again, which lifts the guard.
    /// </summary>
    public static bool MayWriteHandedOffDiagnostic(string? currentPaneStatus)
        => !string.Equals(currentPaneStatus, SessionStatusTokens.Disconnected, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(currentPaneStatus, SessionStatusTokens.Error, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Classifies a terminal process exit into a disconnect info: exit code 0 is a clean
    /// end; a non-zero exit is auto-reconnect-eligible only when the session is
    /// connection-backed, otherwise it is surfaced but not reconnected.
    /// </summary>
    /// <param name="authenticationFailure">
    /// The sign-in failure the process named before it ended, when a non-zero exit is known to be one.
    /// It is carried as a classified failure that is never retried: the same credentials would be
    /// refused again, so a retry would only spend the attempt count on the same refusal.
    /// </param>
    public static SshSessionDisconnectInfo ClassifyProcessExit(
        int exitCode,
        bool autoReconnectOnProcessExit,
        bool suppressAutoReconnect = false,
        SshFailureCode? authenticationFailure = null)
    {
        // The detail is named by locale key and carries the exit code; the view formats it,
        // so the terminal marker reads in the user's language instead of composed English.
        SshSessionDisconnectInfo disconnect;
        if (exitCode == 0)
        {
            disconnect = SshSessionDisconnectInfo.Clean();
        }
        else if (authenticationFailure is { } failureCode)
        {
            // The message is a fixed log fallback: what the process printed is never carried here.
            disconnect = new SshSessionDisconnectInfo(
                null,
                new SshFailureInfo(failureCode, AuthenticationFailureLogMessage, IsFatal: true),
                IsClean: false)
            {
                SuppressAutoReconnect = true
            };
        }
        else
        {
            disconnect = autoReconnectOnProcessExit && !suppressAutoReconnect
                ? SshSessionDisconnectInfo.Unclassified(null)
                : SshSessionDisconnectInfo.TerminalEnded(null);
        }

        return disconnect.WithMessageKey(SshLocalizationKeys.SshDisconnectProcessExited, exitCode);
    }

    /// <summary>
    /// Whether the disconnect is a sign-in failure the process named, as built by
    /// <see cref="ClassifyProcessExit"/> from an authentication failure code.
    /// </summary>
    public static bool IsAuthenticationFailure(SshSessionDisconnectInfo disconnect)
    {
        ArgumentNullException.ThrowIfNull(disconnect);
        return !disconnect.IsClean
            && disconnect.Failure is { } failure
            && Heimdall.Ssh.Plink.PlinkSessionExitClassifier.IsAuthenticationFailureCode(failure.Code);
    }

    /// <summary>
    /// Whether an SSH terminal process that exited with an error inside the connect window, before
    /// anything was typed, must not be retried automatically: a process that dies this early never
    /// reached a shell, so retrying it would only repeat the same connect failure.
    /// </summary>
    /// <param name="isPipeModeSession">
    /// True when the terminal is backed by a process: a plink pipe session or a native ssh.exe
    /// ConPTY session. The name is historical.
    /// </param>
    public static bool SuppressesConnectTimeProcessExit(
        string? connectionType,
        bool isPipeModeSession,
        bool hasTerminalInput,
        TimeSpan processRuntime,
        TimeSpan? connectTimeExitWindow = null)
    {
        TimeSpan effectiveExitWindow = connectTimeExitWindow ?? ConnectTimeExitWindow;

        return string.Equals(connectionType, "SSH", StringComparison.OrdinalIgnoreCase)
            && isPipeModeSession
            && !hasTerminalInput
            && processRuntime >= TimeSpan.Zero
            && processRuntime <= effectiveExitWindow;
    }

    /// <summary>
    /// Whether a shell session that ended <paramref name="sinceAttach"/> after it was attached
    /// should skip auto-reconnect. A device that closes right after opening the shell (a session
    /// limit, an access list) would otherwise be retried at the shortest delay on every drop. A
    /// session the user typed into is a real session.
    /// </summary>
    public static bool SuppressesConnectTimeShellDisconnect(
        bool hasTerminalInput,
        TimeSpan sinceAttach,
        TimeSpan? connectTimeExitWindow = null)
    {
        TimeSpan effectiveExitWindow = connectTimeExitWindow ?? ConnectTimeExitWindow;

        return !hasTerminalInput
            && sinceAttach >= TimeSpan.Zero
            && sinceAttach <= effectiveExitWindow;
    }

    /// <summary>
    /// Whether a session that just ended had reached the remote shell, which is what restarts the
    /// auto-reconnect attempt count. A transport that separates the remote output from the client's
    /// own output (the built-in client, a plink pipe) reaches the shell with the first remote output;
    /// one that does not (a native ssh.exe or a Telnet console, where a refused sign-in prints on the
    /// same stream as a shell) reaches it only when the user typed.
    /// </summary>
    public static bool HasReachedShell(bool separatesRemoteOutput, bool remoteOutputSeen, bool userTyped)
        => separatesRemoteOutput ? remoteOutputSeen : userTyped;

    public static TimeSpan ResolveConnectTimeExitWindow(int? configuredSeconds)
    {
        return configuredSeconds.HasValue
            ? TimeSpan.FromSeconds(configuredSeconds.Value)
            : ConnectTimeExitWindow;
    }
}
