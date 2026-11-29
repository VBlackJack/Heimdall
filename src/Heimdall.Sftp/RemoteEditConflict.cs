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

/// <summary>What the user decided when a saved file had changed on the server since it was opened.</summary>
public enum RemoteEditConflictChoice
{
    /// <summary>Replace the server version with the local one.</summary>
    Overwrite,

    /// <summary>Drop the local edit and open the server version again.</summary>
    Reload,

    /// <summary>Send nothing. The local edit stays where it is.</summary>
    Cancel,
}

/// <summary>A saved file that differs from the one the session opened.</summary>
/// <param name="RemotePath">The remote path of the file.</param>
/// <param name="IsSudo">Whether the session saves the file as root.</param>
public readonly record struct RemoteEditConflict(string RemotePath, bool IsSudo);

/// <summary>What the application answered when the editor asked whether a save may run as root.</summary>
public enum RemoteEditSudoAuthorization
{
    /// <summary>The save may run as root.</summary>
    Allowed,

    /// <summary>The sudo setting is Never: root is not used and nobody was asked.</summary>
    RefusedBySetting,

    /// <summary>The user was asked, now or earlier, and said no, or root cannot be used here.</summary>
    Declined,
}

/// <summary>
/// An auto-save that must run as root was not authorized by the application, at the moment of the
/// save: the setting may have changed since the file was opened, or the user declined.
/// </summary>
/// <remarks>
/// A refusal that another attempt of the same content cannot change, so it is reported once and not
/// retried on a timer. The message carries no path.
/// </remarks>
public sealed class RemoteEditSudoNotAuthorizedException : Exception
{
    private const string SafeMessage = "The save as root was not authorized.";

    /// <summary>Creates the exception for a refusal.</summary>
    public RemoteEditSudoNotAuthorizedException(RemoteEditSudoAuthorization authorization)
        : base(SafeMessage)
    {
        Authorization = authorization;
    }

    /// <summary>Why the save was not run as root.</summary>
    public RemoteEditSudoAuthorization Authorization { get; }
}

/// <summary>
/// The remote file changed after the session read its stamp, found by the check that runs on the
/// same connection as the privileged write. Nothing was written.
/// </summary>
public sealed class RemoteFileChangedException : Exception
{
    private const string SafeMessage = "The remote file changed since it was opened.";

    /// <summary>Creates the exception.</summary>
    public RemoteFileChangedException()
        : base(SafeMessage)
    {
    }
}
