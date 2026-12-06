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
/// Wraps an exec runner so that no command reaches a fish login shell: the first command of a
/// connection is preceded by the shell probe, on the same runner.
/// </summary>
internal sealed class LoginShellGuardedExecRunner : ISftpExecCommandRunner
{
    private readonly ISftpExecCommandRunner _inner;
    private readonly LoginShellCheck _check;

    public LoginShellGuardedExecRunner(ISftpExecCommandRunner inner, LoginShellCheck check)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _check = check ?? throw new ArgumentNullException(nameof(check));
    }

    public async Task<SftpExecResult> ExecuteAsync(string command, CancellationToken ct)
    {
        await _check.EnsureSupportedAsync(
                async (probe, token) =>
                {
                    SftpExecResult result = await _inner.ExecuteAsync(probe, token).ConfigureAwait(false);
                    return result.ExitStatus;
                },
                ct)
            .ConfigureAwait(false);

        return await _inner.ExecuteAsync(command, ct).ConfigureAwait(false);
    }
}
