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

namespace Heimdall.Sftp;

/// <summary>
/// Runs <see cref="LoginShellQuotingProbe"/> once per connection and refuses, with
/// <see cref="RemoteLoginShellUnsupportedException"/>, every command line sent to a fish login shell.
/// </summary>
/// <remarks>
/// Only a definite answer is remembered. A probe that gave none (<see cref="LoginShellKind.Unknown"/>)
/// lets the command through and is asked again next time, so a doubt never becomes a refusal. A
/// transport failure of the probe propagates unchanged: the command that follows would have failed
/// the same way, with the mapping it already has.
/// </remarks>
public sealed class LoginShellCheck
{
    private const int StateUnknown = 0;

    private const int StatePosix = 1;

    private const int StateFish = 2;

    private int _state;

    /// <summary>Forgets the answer, as for a new connection.</summary>
    public void Reset() => Volatile.Write(ref _state, StateUnknown);

    /// <summary>Returns when the login shell is not fish; throws when it is.</summary>
    /// <param name="run">Runs a command line through the login shell and returns its exit status, or null when none.</param>
    /// <param name="ct">Cancellation of the probe.</param>
    /// <exception cref="RemoteLoginShellUnsupportedException">The login shell is fish.</exception>
    public async Task EnsureSupportedAsync(Func<string, CancellationToken, Task<int?>> run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);

        switch (Volatile.Read(ref _state))
        {
            case StatePosix:
                return;
            case StateFish:
                throw new RemoteLoginShellUnsupportedException();
        }

        int? status = await run(LoginShellQuotingProbe.Command, ct).ConfigureAwait(false);
        switch (LoginShellQuotingProbe.Classify(status))
        {
            case LoginShellKind.Posix:
                Volatile.Write(ref _state, StatePosix);
                return;
            case LoginShellKind.Fish:
                Volatile.Write(ref _state, StateFish);
                throw new RemoteLoginShellUnsupportedException();
        }
    }
}
