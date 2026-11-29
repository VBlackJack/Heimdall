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

/// <summary>What a probe of the account's login shell found.</summary>
public enum LoginShellKind
{
    /// <summary>The probe gave no clear answer. Nothing is refused and nothing is remembered.</summary>
    Unknown,

    /// <summary>A POSIX shell, or a csh family shell: the quoting Heimdall writes is read as written.</summary>
    Posix,

    /// <summary>fish, which reads a backslash inside single quotes as an escape.</summary>
    Fish,
}

/// <summary>
/// A constant command line that tells fish from the POSIX and csh shells by the way each reads one
/// quoted argument.
/// </summary>
/// <remarks>
/// <para>
/// The argument is <c>'q\\'\''q'</c>. A POSIX or csh shell reads <c>q\\</c>, then a quote, then
/// <c>q</c>: five characters. fish reads a backslash inside single quotes as an escape, so it sees
/// <c>q\</c>, a quote and <c>q</c>: four characters. The command ends with the length of the
/// argument plus 40, so the exit status is 45 for the first family and 44 for fish.
/// </para>
/// <para>
/// No variable, no <c>!</c> and no fish syntax is written, so no login shell fails to parse it. Any
/// other status (a login shell that is not a shell, a refused exec channel) is
/// <see cref="LoginShellKind.Unknown"/>: the probe never refuses on a doubt.
/// </para>
/// </remarks>
public static class LoginShellQuotingProbe
{
    /// <summary>The exit status of the probe under a POSIX or csh family login shell.</summary>
    public const int PosixExitStatus = 45;

    /// <summary>The exit status of the probe under fish.</summary>
    public const int FishExitStatus = 44;

    /// <summary>The command line sent to the login shell.</summary>
    public const string Command = @"sh -c 'exit $((${#1} + 40))' sh 'q\\'\''q'";

    /// <summary>Reads the exit status of <see cref="Command"/>; <see langword="null"/> when none was reported.</summary>
    public static LoginShellKind Classify(int? exitStatus) => exitStatus switch
    {
        PosixExitStatus => LoginShellKind.Posix,
        FishExitStatus => LoginShellKind.Fish,
        _ => LoginShellKind.Unknown,
    };
}
