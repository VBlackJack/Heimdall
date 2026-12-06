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

using Heimdall.Terminal;

namespace Heimdall.App.Services.Handlers;

/// <summary>
/// The single gate through which the SSH password file is deleted, and the decision of when that is
/// allowed to happen early.
/// </summary>
/// <remarks>
/// <para>The file exists only so the launcher can read the password out of it, and it used to live
/// until the session ended. For a launcher whose <c>-pwfile</c> behaviour has been measured, the
/// first byte it writes proves the password has already been read and the handle closed, so the file
/// goes then. See <see cref="PlinkCompatibilityAttestation"/> for what "measured" means and why the
/// executable's bytes are what decides it.</para>
/// <para>For any other executable the first byte proves nothing - a different build may well write
/// something before it reads the file - so the early deletion is withheld and the file is released
/// at process exit, exactly as before. That is a deliberate fail-closed default: withholding the
/// early deletion costs exposure time, while deleting too early would break the authentication.</para>
/// <para>The first byte is observed through <see cref="IFirstOutputSignal"/> and not through the
/// data event, because subscribing to the data event consumes the session's bootstrap replay and
/// the terminal view that subscribes afterwards would lose the banner and the first prompt.</para>
/// <para>The first byte is a proof and not a delay. A timer would only show that time passed, and
/// process start would not even show that the child finished parsing its arguments. A
/// delete-and-retry loop was rejected as well: it would succeed just as readily before the launcher
/// ever opened the file, and nothing on this side separates that from success.</para>
/// <para>What is still not covered, and the reason SSH-013 stays open, is narrower than it was
/// once written here. A session that connects and then produces no output of its own is covered:
/// measured against a live OpenSSH 9.6p1 target whose forced command is <c>sleep 600</c>, the
/// launcher writes <c>Using username "..."</c> to stderr as soon as it has a login name, that
/// reaches this gate through the merged output stream, and the password file is deleted while the
/// process is still running and process exit has not fired.</para>
/// <para>The residual is a profile with <b>no configured username</b>. The launcher then waits for
/// a login name and writes nothing at all - measured: zero bytes on either stream after three
/// seconds, process still alive - so no first byte ever arrives and the password file lives until
/// the process exits, exactly as before. Closing that would mean either refusing to write the
/// secret before a username is known, or obtaining one first; both change what the product does
/// and neither is decided here.</para>
/// <para>For the attested bundled launcher in a terminal session none of this applies: the password
/// does not go through a file but through a named pipe (<see cref="Heimdall.Ssh.Plink.PlinkPasswordPipe"/>),
/// so there is nothing to release here. This gate remains for every other launcher and for tunnels.</para>
/// </remarks>
internal static class PlinkPasswordFileRelease
{
    /// <summary>
    /// Arms the deletion of <paramref name="passwordFilePath"/> and returns the handle every caller
    /// must go through. Call before starting the session so no output can be missed.
    /// </summary>
    /// <param name="session">The session that will run the launcher.</param>
    /// <param name="passwordFilePath">The file to delete once it is safe to do so.</param>
    /// <param name="delete">Performs the deletion. Invoked at most once, from any path.</param>
    /// <param name="firstByteProvesConsumption">
    /// Whether the launcher's first byte of output proves it already read the password file. When
    /// <see langword="false"/>, output is not listened to at all and only process exit or an
    /// explicit <see cref="PlinkPasswordFileReleaseHandle.Release"/> frees the file. When
    /// <see langword="true"/>, <paramref name="session"/> must implement
    /// <see cref="IFirstOutputSignal"/>, otherwise an <see cref="ArgumentException"/> is thrown.
    /// </param>
    internal static PlinkPasswordFileReleaseHandle Arm(
        ITerminalSession session,
        string passwordFilePath,
        Action<string?> delete,
        bool firstByteProvesConsumption)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(delete);

        return new PlinkPasswordFileReleaseHandle(
            session,
            passwordFilePath,
            delete,
            firstByteProvesConsumption);
    }
}

/// <summary>
/// Owns one password file and deletes it once, whichever path gets there first.
/// </summary>
/// <remarks>
/// The launch failure and cancellation paths dispose the session, which can itself raise
/// <see cref="ITerminalSession.ProcessExited"/>, and then release explicitly. Both arrive here, so
/// the deletion still runs a single time.
/// </remarks>
internal sealed class PlinkPasswordFileReleaseHandle
{
    private readonly ITerminalSession _session;
    private readonly string _passwordFilePath;
    private readonly Action<string?> _delete;
    private readonly IFirstOutputSignal? _firstOutput;
    private readonly Action? _onFirstOutput;
    private readonly Action<int> _onExit;

    private int _released;

    internal PlinkPasswordFileReleaseHandle(
        ITerminalSession session,
        string passwordFilePath,
        Action<string?> delete,
        bool firstByteProvesConsumption)
    {
        _session = session;
        _passwordFilePath = passwordFilePath;
        _delete = delete;

        if (firstByteProvesConsumption)
        {
            // Checked before anything is subscribed, so a refusal leaves no handler behind. The
            // message carries no path: the caller logs it and shows it.
            _firstOutput = session as IFirstOutputSignal
                ?? throw new ArgumentException(
                    "An attested launcher requires a session that signals its first output.",
                    nameof(session));
        }

        _onExit = _ => Release();
        _session.ProcessExited += _onExit;

        if (_firstOutput is null)
        {
            // Not subscribing at all, rather than subscribing and ignoring: an unattested launcher
            // must have no path from its output to the deletion, not merely a disabled one.
            return;
        }

        // The first-output signal and not DataReceived: the first subscriber of the data event
        // disarms the session's bootstrap replay, and the terminal view that subscribes later
        // must still receive the banner and the first prompt.
        _onFirstOutput = Release;
        _firstOutput.FirstOutputReceived += _onFirstOutput;
    }

    /// <summary>
    /// Deletes the password file if it has not been deleted yet, and stops listening.
    /// </summary>
    /// <remarks>
    /// Sequentially, what keeps this single is the unsubscription: once the handlers are detached,
    /// no later byte or exit reaches this method. The exchange covers what the unsubscription cannot,
    /// which is two signals arriving concurrently on different threads. That window is a couple of
    /// instructions wide, so the suite cannot falsify it - a non-atomic guard survives the race
    /// oracle - and it is kept because it is free, not because a test proves it.
    /// </remarks>
    internal void Release()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0)
        {
            return;
        }

        if (_firstOutput is not null && _onFirstOutput is not null)
        {
            _firstOutput.FirstOutputReceived -= _onFirstOutput;
        }

        _session.ProcessExited -= _onExit;

        _delete(_passwordFilePath);
    }
}
