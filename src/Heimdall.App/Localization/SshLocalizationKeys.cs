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

namespace Heimdall.App.Localization;

/// <summary>
/// Compile-time constants for the SSH and tunnel-related localization keys
/// resolved through the i18n service. Centralizing these prevents typo-driven
/// regressions where a missing key silently surfaces as the literal key name
/// in the UI, and allows tooling to "find references" across the app.
/// </summary>
internal static class SshLocalizationKeys
{
    public const string InteractivePromptTitle = "SshInteractivePromptTitle";
    public const string InteractivePromptMessage = "SshInteractivePromptMessage";
    public const string ErrorConnectionFailed = "ErrorConnectionFailed";

    /// <summary>The PuTTY or Plink executable could not be found when it was launched.</summary>
    public const string ErrorSshLaunchFileNotFound = "ErrorSshLaunchFileNotFound";

    /// <summary>Windows refused to start the PuTTY or Plink executable.</summary>
    public const string ErrorSshLaunchAccessDenied = "ErrorSshLaunchAccessDenied";

    /// <summary>The files a Plink launch needs (temporary folder, PuTTY settings) could not be prepared.</summary>
    public const string ErrorSshLaunchPreparationFailed = "ErrorSshLaunchPreparationFailed";

    public const string ErrorHostKeyMismatch = "ErrorHostKeyMismatch";
    public const string ErrorHostKeyMismatchDetail = "ErrorHostKeyMismatchDetail";
    public const string ErrorInvalidSshUsername = "ErrorInvalidSshUsername";
    public const string ErrorInvalidTargetHost = "ErrorInvalidTargetHost";
    public const string ErrorInvalidTargetPort = "ErrorInvalidTargetPort";
    public const string ErrorPlinkNotConfigured = "ErrorPlinkNotConfigured";
    public const string ErrorPlinkNotConfiguredWithReason = "ErrorPlinkNotConfiguredWithReason";
    public const string ErrorPlinkOpenSshAgentUnsupported = "ErrorPlinkOpenSshAgentUnsupported";
    public const string ErrorPlinkKeyFileNotPpk = "ErrorPlinkKeyFileNotPpk";

    /// <summary>
    /// The Plink fallback only opens a local forward; a profile that needs a
    /// SOCKS proxy or a remote forward cannot be served by it.
    /// </summary>
    public const string ErrorPlinkForwardingModeUnsupported = "ErrorPlinkForwardingModeUnsupported";
    public const string ErrorPlinkPassphraseUnsupported = "ErrorPlinkPassphraseUnsupported";

    /// <summary>The clean PuTTY session a Plink tunnel loads could not be created in the registry.</summary>
    public const string ErrorPlinkCleanSessionUnavailable = "ErrorPlinkCleanSessionUnavailable";
    public const string ErrorSshTunnelPortOwnershipUnattested = "ErrorSshTunnelPortOwnershipUnattested";
    public const string ErrorSshUsernameRequiredForPassword = "ErrorSshUsernameRequiredForPassword";
    public const string PlinkPasswordPromptPasswordlessHint = "SshPlinkPasswordPromptPasswordlessHint";
    public const string ErrorSshUsernameRequired = "ErrorSshUsernameRequired";
    public const string ErrorPreflightFailed = "ErrorPreflightFailed";

    /// <summary>The session's chosen agent key is in no reachable agent; {0} is its fingerprint.</summary>
    public const string ErrorSshAgentKeyNotLoaded = "ErrorSshAgentKeyNotLoaded";

    /// <summary>The chosen agent key is not in Pageant, which the connection needs; {0} is its fingerprint.</summary>
    public const string ErrorSshAgentKeyNotInPageant = "ErrorSshAgentKeyNotInPageant";

    /// <summary>An external PuTTY window cannot be limited to the chosen agent key.</summary>
    public const string ErrorSshAgentKeyLauncherUnsupported = "ErrorSshAgentKeyLauncherUnsupported";

    /// <summary>Plink would take two identity files: the chosen agent key and the session's key file.</summary>
    public const string ErrorSshAgentKeyPlinkKeyFile = "ErrorSshAgentKeyPlinkKeyFile";

    /// <summary>The chosen key is of a type Plink cannot be limited to; {0} is its fingerprint.</summary>
    public const string ErrorSshAgentKeyPlinkKeyType = "ErrorSshAgentKeyPlinkKeyType";

    /// <summary>The Plink in use is not the bundled build, so it cannot be trusted to offer one key.</summary>
    public const string ErrorSshAgentKeyPlinkNotBundled = "ErrorSshAgentKeyPlinkNotBundled";
    public const string ErrorPuttyNotConfigured = "ErrorPuttyNotConfigured";
    public const string ErrorSshCancelled = "ErrorSshCancelled";
    public const string ErrorSshNetworkRefusedNoHost = "ErrorSshNetworkRefusedNoHost";
    public const string ErrorSshNetworkResetNoHost = "ErrorSshNetworkResetNoHost";
    public const string ErrorSshNetworkTimedOutNoHost = "ErrorSshNetworkTimedOutNoHost";

    /// <summary>A connection started without a password (Kerberos or a Pageant key) did not sign in.</summary>
    public const string ErrorSshPasswordlessSignInFailed = "ErrorSshPasswordlessSignInFailed";
    public const string ErrorSshHostKeyRejected = "ErrorSshHostKeyRejected";
    public const string ErrorSshHostKeyRevoked = "ErrorSshHostKeyRevoked";
    public const string ErrorSshHostCertificateInvalid = "ErrorSshHostCertificateInvalid";

    /// <summary>Title of the password prompt the SFTP handler raises after a refused connection.</summary>
    public const string DialogSftpPasswordPromptTitle = "DialogSftpPasswordPromptTitle";

    /// <summary>Asked when nothing usable was sent at all.</summary>
    public const string DialogSftpPasswordPromptNoCredential = "DialogSftpPasswordPromptNoCredential";

    /// <summary>Asked when something was sent and the server refused it.</summary>
    public const string DialogSftpPasswordPromptRefused = "DialogSftpPasswordPromptRefused";
    public const string ErrorSshHostKeyUnavailable = "ErrorSshHostKeyUnavailable";
    public const string ErrorSshServerHostKeyUnavailable = "ErrorSshServerHostKeyUnavailable";
    public const string StatusSshUserCertificateNotSent = "StatusSshUserCertificateNotSent";
    public const string ErrorSshHostKeyTypeUnsupported = "ErrorSshHostKeyTypeUnsupported";
    public const string ErrorSshKeyFileNotFound = "ErrorSshKeyFileNotFound";
    public const string ErrorSshKeyPathInvalid = "ErrorSshKeyPathInvalid";
    public const string ErrorSshKeyPathNotAbsolute = "ErrorSshKeyPathNotAbsolute";
    public const string ErrorTunnelFailed = "ErrorTunnelFailed";
    public const string ErrorTunnelNoLoopbackAlias = "ErrorTunnelNoLoopbackAlias";
    public const string ErrorTunnelPortConcurrent = "ErrorTunnelPortConcurrent";

    /// <summary>Route annotation of a tunnelled session; {0} is the gateway name or chain.</summary>
    public const string LabelTunnelRouteVia = "SessionGatewayBadgeVia";

    /// <summary>Headline of the disconnected panel when the SSH client ended because the sign-in was refused.</summary>
    public const string SshAuthenticationFailedMessage = "SshAuthenticationFailedMessage";

    /// <summary>Failure sentence of a Plink launch that carried credentials but met a prompt it cannot answer in batch mode.</summary>
    public const string SshPlinkInteractivePromptRefused = "SshPlinkInteractivePromptRefused";

    /// <summary>Disconnect detail of a process-backed terminal whose process exited; {0} is the exit code.</summary>
    public const string SshDisconnectProcessExited = "SshDisconnectProcessExited";

    /// <summary>Status shown when a macro expect step times out; {0} is the timeout in milliseconds.</summary>
    public const string StatusMacroExpectTimedOut = "StatusMacroExpectTimedOut";
    public const string StatusSshDirectCompressionUnavailable = "StatusSshDirectCompressionUnavailable";
    public const string StatusSshDirectX11AndCompressionUnavailable = "StatusSshDirectX11AndCompressionUnavailable";
    public const string StatusSshDirectX11Unavailable = "StatusSshDirectX11Unavailable";
    public const string StatusSshPlinkStrictCryptoUnavailable = "StatusSshPlinkStrictCryptoUnavailable";
    public const string StatusSshPlinkStartupCommandUnavailable = "StatusSshPlinkStartupCommandUnavailable";
    public const string StatusSshPlinkStrictCryptoAndStartupUnavailable = "StatusSshPlinkStrictCryptoAndStartupUnavailable";
    public const string StatusSshPortForwardFailed = "StatusSshPortForwardFailed";
    public const string StatusSshPasswordFileHeldForSession = "StatusSshPasswordFileHeldForSession";
    public const string SshErrorProxyUnsupportedOnPlink = "SshErrorProxyUnsupportedOnPlink";
    public const string SshErrorProxyUnsupportedOnPutty = "SshErrorProxyUnsupportedOnPutty";
    public const string SshErrorProxyUnsupportedOnOpenSsh = "SshErrorProxyUnsupportedOnOpenSsh";
    public const string ErrorOpenSshNotFound = "ErrorOpenSshNotFound";
    public const string ErrorOpenSshConPtyUnavailable = "ErrorOpenSshConPtyUnavailable";
    public const string ErrorOpenSshNotWindowsBuild = "ErrorOpenSshNotWindowsBuild";
    public const string ErrorOpenSshVersionUnreadable = "ErrorOpenSshVersionUnreadable";
    public const string ErrorOpenSshHostKeyUnavailable = "ErrorOpenSshHostKeyUnavailable";
    public const string ErrorOpenSshPathNotAllowed = "ErrorOpenSshPathNotAllowed";
    public const string ErrorOpenSshSetEnvUnsupported = "ErrorOpenSshSetEnvUnsupported";
    public const string ErrorOpenSshNoCommonKex = "ErrorOpenSshNoCommonKex";
    public const string ErrorOpenSshNoCommonCipher = "ErrorOpenSshNoCommonCipher";
    public const string ErrorOpenSshNoCommonMac = "ErrorOpenSshNoCommonMac";
    public const string ErrorOpenSshLaunchArguments = "ErrorOpenSshLaunchArguments";
    public const string StatusOpenSshEntriesNotApplied = "StatusOpenSshEntriesNotApplied";
    public const string StatusOpenSshEntriesNotAppliedOne = "StatusOpenSshEntriesNotAppliedOne";
    public const string StatusOpenSshAcceptEnvOnly = "StatusOpenSshAcceptEnvOnly";
    public const string StatusOpenSshAgentKeyNotHonoured = "StatusOpenSshAgentKeyNotHonoured";
    public const string StatusOpenSshAcceptEnvAndAgentKey = "StatusOpenSshAcceptEnvAndAgentKey";
    public const string TunnelErrorProxyUnsupportedOnPlink = "TunnelErrorProxyUnsupportedOnPlink";
    public const string ToolSshServerAuditProxyNotSupportedDirect = "ToolSshServerAuditProxyNotSupportedDirect";
    public const string X11ServerNotFound = "X11ServerNotFound";
    public const string StatusSshRetryingViaPlink = "StatusSshRetryingViaPlink";
}
