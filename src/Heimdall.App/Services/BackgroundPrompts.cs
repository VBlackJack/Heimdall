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

using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.SessionDiagnostics;
using Heimdall.Core.Ssh;

namespace Heimdall.App.Services;

/// <summary>
/// What a background reconnect attempt found out it would have had to ask the user. One per
/// attempt, read after the attempt ends.
/// </summary>
internal sealed class BackgroundPromptRecorder
{
    private volatile bool _signInNeeded;
    private volatile bool _agentConfirmNeeded;
    private volatile bool _agentSignaturePending;
    private volatile bool _hostKeyUnknown;
    private volatile bool _hostKeyChanged;
    private volatile bool _remoteForwardNeeded;
    private volatile bool _postConnectConsentNeeded;
    private volatile bool _postConnectStepsPending;

    /// <summary>A sign-in answer (a verification code, a password dialog) was needed.</summary>
    public bool SignInNeeded
    {
        get => _signInNeeded;
        set => _signInNeeded = value;
    }

    /// <summary>An agent signature the confirmation setting guards was needed.</summary>
    public bool AgentConfirmNeeded
    {
        get => _agentConfirmNeeded;
        set => _agentConfirmNeeded = value;
    }

    /// <summary>A host key with no stored counterpart was presented and needed a decision.</summary>
    public bool HostKeyUnknown
    {
        get => _hostKeyUnknown;
        set => _hostKeyUnknown = value;
    }

    /// <summary>A host key that differs from the stored one was presented.</summary>
    public bool HostKeyChanged
    {
        get => _hostKeyChanged;
        set => _hostKeyChanged = value;
    }

    /// <summary>A remote forward the profile has not been confirmed for was due to open.</summary>
    public bool RemoteForwardNeeded
    {
        get => _remoteForwardNeeded;
        set => _remoteForwardNeeded = value;
    }

    /// <summary>
    /// The profile's startup command, SetEnv variables or post-connect steps have not been
    /// confirmed and the attempt may not ask.
    /// </summary>
    public bool PostConnectConsentNeeded
    {
        get => _postConnectConsentNeeded;
        set => _postConnectConsentNeeded = value;
    }

    /// <summary>
    /// A hint set by the reconnect chain before the attempt: the profile's post-connect steps
    /// are not confirmed. It is deliberately not part of <see cref="AnyNeeded"/>; the connection
    /// turns it into <see cref="PostConnectConsentNeeded"/> only when the attempt would run them.
    /// </summary>
    public bool PostConnectStepsPending
    {
        get => _postConnectStepsPending;
        set => _postConnectStepsPending = value;
    }

    /// <summary>
    /// An agent signature was asked for and has not come back. It is deliberately not part of
    /// <see cref="AnyNeeded"/>: a signature in progress asks nothing until the attempt is cut short.
    /// </summary>
    public bool AgentSignaturePending
    {
        get => _agentSignaturePending;
        set => _agentSignaturePending = value;
    }

    public bool AnyNeeded =>
        _signInNeeded
        || _agentConfirmNeeded
        || _hostKeyUnknown
        || _hostKeyChanged
        || _remoteForwardNeeded
        || _postConnectConsentNeeded;
}

/// <summary>
/// The answers of a connection that may not ask the user anything: it records the question and
/// answers it with a refusal, so the caller can stop and tell the user what is waiting for them.
/// </summary>
internal static class BackgroundPrompts
{
    /// <summary>The locale key of the sentence that says a remote forward waits for confirmation.</summary>
    internal const string RemoteForwardNeedKey = "StatusSessionReconnectNeedsRemoteForwardConfirm";

    /// <summary>The locale key of the sentence that says post-connect commands wait for confirmation.</summary>
    internal const string PostConnectNeedKey = "StatusSessionReconnectNeedsPostConnectConfirm";

    /// <summary>
    /// The consent question of a background attempt about post-connect commands: it records the
    /// need and refuses, so nothing runs and nobody is asked.
    /// </summary>
    internal static Func<Task<bool>> PostConnectConsent(BackgroundPromptRecorder recorder)
    {
        ArgumentNullException.ThrowIfNull(recorder);
        return () =>
        {
            recorder.PostConnectConsentNeeded = true;
            return Task.FromResult(false);
        };
    }

    /// <summary>
    /// A keyboard-interactive responder that answers nothing: null cancels the exchange before a
    /// response is sent, and the stored password was already spent on its own prompt before this
    /// runs.
    /// </summary>
    internal static Func<string, string?> Responder(BackgroundPromptRecorder recorder)
    {
        ArgumentNullException.ThrowIfNull(recorder);
        return _ =>
        {
            recorder.SignInNeeded = true;
            return null;
        };
    }

    /// <summary>
    /// The agent confirmation of a background attempt: with the setting on the signature is
    /// refused and the need recorded; with it off there is nothing to confirm, as for any other
    /// dial.
    /// </summary>
    internal static Func<ISshAgentKey, bool>? AgentConfirm(
        AppSettings settings,
        BackgroundPromptRecorder recorder)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(recorder);
        if (!settings.SshConfirmAgentSigning)
        {
            return null;
        }

        return _ =>
        {
            recorder.AgentConfirmNeeded = true;
            return false;
        };
    }

    /// <summary>A host key verifier that refuses every key it is asked about and records why.</summary>
    internal static IHostKeyVerifier HostKeyVerifier(BackgroundPromptRecorder recorder)
    {
        ArgumentNullException.ThrowIfNull(recorder);
        return new RefusingHostKeyVerifier(recorder);
    }

    /// <summary>
    /// The sentence that says what an attempt that stopped on a question is waiting for, or null
    /// when it asked nothing. A changed host key is never worded as an unknown one.
    /// </summary>
    internal static string? DescribeNeed(
        BackgroundPromptRecorder recorder,
        LocalizationManager localizer,
        string displayName)
    {
        ArgumentNullException.ThrowIfNull(recorder);
        ArgumentNullException.ThrowIfNull(localizer);

        string? key = recorder.HostKeyChanged
            ? "StatusSessionReconnectHostKeyChanged"
            : recorder.HostKeyUnknown
                ? "StatusSessionReconnectHostKeyNeedsConfirmation"
                : recorder.SignInNeeded
                    ? "StatusSessionReconnectNeedsSignIn"
                    : recorder.AgentConfirmNeeded
                        ? "StatusSessionReconnectNeedsAgentConfirm"
                        : recorder.RemoteForwardNeeded
                            ? RemoteForwardNeedKey
                            : recorder.PostConnectConsentNeeded
                                ? PostConnectNeedKey
                                : null;
        return key is null ? null : localizer.Format(key, displayName);
    }

    /// <summary>
    /// The profile name as a status sentence shows it: the display name, or the host when the
    /// profile has none (as the connected status does).
    /// </summary>
    internal static string NameFor(ServerProfileDto profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return ExecutionTrustDescriber.Visible(
            string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.RemoteServer : profile.DisplayName);
    }

    /// <summary>The diagnostic a failed tab carries when an attempt stopped on a question.</summary>
    internal static SessionDiagnostic Diagnose(BackgroundPromptRecorder recorder, string message)
    {
        ArgumentNullException.ThrowIfNull(recorder);
        SessionFailureStage stage = recorder.HostKeyChanged || recorder.HostKeyUnknown
            ? SessionFailureStage.SshHostKey
            : recorder.RemoteForwardNeeded && !recorder.SignInNeeded && !recorder.AgentConfirmNeeded
                ? SessionFailureStage.SshRemoteForward
                : recorder.PostConnectConsentNeeded
                    && !recorder.SignInNeeded
                    && !recorder.AgentConfirmNeeded
                    && !recorder.RemoteForwardNeeded
                    ? SessionFailureStage.SshPostConnect
                    : SessionFailureStage.SshAuth;
        return new SessionDiagnostic(stage, "ErrorConnectionFailed", Detail: message);
    }

    private sealed class RefusingHostKeyVerifier(BackgroundPromptRecorder recorder) : IHostKeyVerifier
    {
        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default)
        {
            // A stored key that differs is a changed key; no stored key is a first use.
            if (string.IsNullOrEmpty(storedFingerprint))
            {
                recorder.HostKeyUnknown = true;
            }
            else
            {
                recorder.HostKeyChanged = true;
            }

            return Task.FromResult(HostKeyDecision.Reject);
        }
    }
}
