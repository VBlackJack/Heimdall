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

using Heimdall.App.Views;

namespace Heimdall.App.Services;

/// <summary>
/// What a pane host learns about the teardown that is about to dispose it, and about the exit
/// sweep that may have asked its user on the way out.
/// </summary>
/// <remarks>
/// A small interface rather than a change to the session manager's disconnect signature or the
/// split service's constructor: the split service notes the request on the host, the exit path
/// confirms or revokes what the host recorded, and the host alone decides what that means for
/// its own unsaved work.
/// </remarks>
internal interface IInlineEditTeardownTarget
{
    /// <summary>
    /// Notes the close request whose teardown is about to dispose this host. Called right before
    /// the disconnect, on the UI thread.
    /// </summary>
    /// <param name="request">The request, interactive or silent, that is tearing the pane down.</param>
    void NoteTeardown(CloseRequest request);

    /// <summary>
    /// The exit sweep that carried this request id was answered yes by every host: a consent the
    /// host recorded under that id now stands for the exit.
    /// </summary>
    /// <param name="requestId">The identifier of the sweep's request.</param>
    void ConfirmExitConsent(Guid requestId);

    /// <summary>The exit did not go ahead: whatever consent the host recorded no longer stands.</summary>
    void RevokeExitConsent();

    /// <summary>
    /// The workspace lock is tearing this host down. Called once, on the UI thread, before the
    /// silent close that follows; a host that keeps nothing has nothing to do, so the default is empty.
    /// </summary>
    void NoteLockTeardown()
    {
    }

    /// <summary>
    /// Keeps whatever unsaved work the host holds, now, while the host stays open: the application is
    /// about to end the Windows session and a later teardown may never run. A host that keeps nothing
    /// has nothing to do, so the default is empty. Called on the UI thread.
    /// </summary>
    void KeepUnsavedEdit()
    {
    }
}

/// <summary>
/// The consent a user gave, by answering yes to the "unsaved changes" question, to discard the
/// text of one inline editor. It decides whether a teardown may drop that text without keeping it.
/// </summary>
/// <remarks>
/// <para>A consent is a token of the request that asked, the guard epoch and the content revision
/// the user was looking at. It is recorded only for a yes to the editor question: the guard prefers
/// the transfer question when both apply, and a yes to that one says nothing about the text.</para>
/// <para>It is honoured by exactly two kinds of teardown: an interactive one that carries the same
/// request id, and, at application exit, one that happens while the application is shutting down
/// after the exit sweep confirmed the token. Every other teardown (a reconnect, a lock, a sign-out,
/// a silent close) ignores it, because the user was not asked about that.</para>
/// <para>Has no WPF dependency, so the rules can be tested without a desktop. Used from the UI
/// thread only.</para>
/// </remarks>
internal sealed class InlineEditConsent
{
    private CloseRequest? _resolving;
    private CloseRequest? _noted;
    private ConsentToken? _token;
    private bool _exitConfirmed;
    private bool _lockNoted;

    /// <summary>
    /// Whether the workspace lock noted its teardown on this host. Separate from the noted request:
    /// the silent close that follows notes its own request over it, and the lock must outlive that.
    /// Never cleared, because a lock teardown disposes the host. A pane that survives a failed lock
    /// teardown therefore labels a later close as locked: the label only, never the keep decision.
    /// </summary>
    public bool LockNoted => _lockNoted;

    /// <summary>The reason of the request noted for the teardown, or null when none was noted.</summary>
    public DisconnectReason? NotedReason => _noted?.Reason;

    /// <summary>Notes the request whose guard resolution is about to ask the user something.</summary>
    /// <param name="request">The request the close guard is resolving.</param>
    public void BeginResolve(CloseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _resolving = request;
    }

    /// <summary>Records the user's answer to a question the guard asked.</summary>
    /// <param name="messageKey">The message key of the question, which says what was asked about.</param>
    /// <param name="answeredYes">Whether the user agreed to close.</param>
    /// <param name="guardEpoch">The guard epoch of the state the user was shown.</param>
    /// <param name="contentRevision">The content revision of the text the user was shown.</param>
    public void Answered(string messageKey, bool answeredYes, long guardEpoch, long contentRevision)
    {
        // A new answer replaces the old one whatever it is: a no after a yes is the user changing
        // their mind, and a yes to another question says nothing about the editor.
        _token = null;
        _exitConfirmed = false;

        if (!answeredYes
            || _resolving is null
            || !string.Equals(messageKey, SftpCloseGuardLocaleKeys.EditorDirtyMessage, StringComparison.Ordinal))
        {
            return;
        }

        _token = new ConsentToken(_resolving.RequestId, guardEpoch, contentRevision);
    }

    /// <summary>Notes the request whose teardown is about to dispose the host.</summary>
    /// <param name="request">The request tearing the pane down.</param>
    public void NoteTeardown(CloseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _noted = request;
    }

    /// <summary>Notes that the workspace lock is tearing the host down.</summary>
    public void NoteLockTeardown()
    {
        _lockNoted = true;
    }

    /// <summary>Confirms a recorded consent for the exit, when it was recorded under that request.</summary>
    /// <param name="requestId">The identifier of the exit sweep's request.</param>
    public void ConfirmExit(Guid requestId)
    {
        if (_token is { } token && token.RequestId == requestId)
        {
            _exitConfirmed = true;
        }
    }

    /// <summary>Drops the consent: the exit did not go ahead.</summary>
    public void Revoke()
    {
        _token = null;
        _exitConfirmed = false;
    }

    /// <summary>Whether the user consented to discard the text as it is now.</summary>
    /// <param name="guardEpoch">The guard epoch now.</param>
    /// <param name="contentRevision">The content revision now.</param>
    /// <param name="shuttingDown">Whether the application is shutting down.</param>
    public bool IsConsented(long guardEpoch, long contentRevision, bool shuttingDown)
    {
        if (_token is not { } token
            || token.GuardEpoch != guardEpoch
            || token.ContentRevision != contentRevision)
        {
            return false;
        }

        if (_noted is { IsInteractive: true } noted && noted.RequestId == token.RequestId)
        {
            return true;
        }

        return shuttingDown && _exitConfirmed;
    }

    private readonly record struct ConsentToken(Guid RequestId, long GuardEpoch, long ContentRevision);
}
