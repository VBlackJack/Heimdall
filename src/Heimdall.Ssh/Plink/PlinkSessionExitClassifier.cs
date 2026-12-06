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

namespace Heimdall.Ssh.Plink;

/// <summary>
/// Names the authentication failure behind a plink session that ended, from the last lines it wrote
/// to standard error, or says nothing when the end was not one.
/// </summary>
/// <remarks>
/// A plink that gave up on the sign-in exits with code 1 after a closing sentence of its own, and
/// that sentence is the last line it prints. Only that closing line opens the gate: a line about the
/// authentication in the middle of the output (a server banner, text relayed from the remote end)
/// proves nothing, because the session may have run for hours after it. Once the gate is open, the
/// newest line that names a specific cause decides the code, so a refused key followed by a refused
/// password is reported as the password.
/// </remarks>
public static class PlinkSessionExitClassifier
{
    private static readonly (string Fragment, SshFailureCode Code)[] ClosingLines =
    [
        ("No supported authentication methods available", SshFailureCode.NoSupportedAuth),
        ("Cannot answer interactive prompts in batch mode", SshFailureCode.KeyboardInteractiveNoPassword),

        // Plink 0.83 prints the server's disconnect on three lines, the last one being the quoted
        // description the server sent.
        ("Too many authentication failures", SshFailureCode.TooManyAuthFailures),
    ];

    // Closing lines that already name the cause: the stored password was sent and refused, so the
    // "Access denied" line printed just before it (plink prints both) must not turn the result into
    // the broader AuthRejected.
    private static readonly (string Fragment, SshFailureCode Code)[] DecisiveClosingLines =
    [
        ("Configured password was not accepted", SshFailureCode.PasswordRejected),
    ];

    private static readonly (string Fragment, SshFailureCode Code)[] SpecificLines =
    [
        ("Server refused public-key signature despite accepting key", SshFailureCode.KeyRejected),
    ];

    /// <summary>
    /// Returns the authentication failure the tail ends with, or <see langword="null"/> when its last
    /// non-empty line is not one of plink's closing authentication sentences.
    /// </summary>
    public static SshFailureCode? ClassifyAuthenticationFailure(IReadOnlyList<string> standardErrorTail)
    {
        ArgumentNullException.ThrowIfNull(standardErrorTail);

        List<string> lines = standardErrorTail.Where(static line => !string.IsNullOrWhiteSpace(line)).ToList();
        if (lines.Count == 0)
        {
            return null;
        }

        string closing = lines[^1];
        foreach ((string fragment, SshFailureCode code) in DecisiveClosingLines)
        {
            if (closing.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return code;
            }
        }

        SshFailureCode? closingCode = null;
        foreach ((string fragment, SshFailureCode code) in ClosingLines)
        {
            if (closing.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                closingCode = code;
                break;
            }
        }

        if (closingCode is null)
        {
            return null;
        }

        for (int index = lines.Count - 2; index >= 0; index--)
        {
            SshFailureCode? specific = ClassifySpecificLine(lines[index]);
            if (specific is not null)
            {
                return specific;
            }
        }

        return closingCode;
    }

    /// <summary>
    /// Whether the code is one of the sign-in failures this classifier can return, which a retry with
    /// the same credentials cannot clear.
    /// </summary>
    public static bool IsAuthenticationFailureCode(SshFailureCode code)
        => code is SshFailureCode.AuthRejected
            or SshFailureCode.KeyRejected
            or SshFailureCode.PasswordRejected
            or SshFailureCode.NoSupportedAuth
            or SshFailureCode.PassphraseRejected
            or SshFailureCode.KeyFileInvalid
            or SshFailureCode.TooManyAuthFailures
            or SshFailureCode.KeyboardInteractiveNoPassword;

    private static SshFailureCode? ClassifySpecificLine(string line)
    {
        foreach ((string fragment, SshFailureCode code) in SpecificLines)
        {
            if (line.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return code;
            }
        }

        SshFailureCode classified = PlinkStderrClassifier.Classify([line]);
        return classified is SshFailureCode.AuthRejected
            or SshFailureCode.KeyRejected
            or SshFailureCode.PasswordRejected
            or SshFailureCode.PassphraseRejected
            or SshFailureCode.KeyFileInvalid
            ? classified
            : null;
    }
}
