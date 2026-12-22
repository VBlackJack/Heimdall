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

/// <summary>Why a remote operation was refused on account of the names it would act on.</summary>
public enum RemoteNameRefusalReason
{
    /// <summary>The client library would change the name, or refuses to send it.</summary>
    NameNotSendable,

    /// <summary>The listing shows one name more than once, so a path does not tell which entry it means.</summary>
    RepeatedName,

    /// <summary>A rename whose destination is the source itself or lies inside it.</summary>
    DestinationInsideSource,

    /// <summary>An entry the listing showed as a file turned out to be a folder.</summary>
    EntryChanged,
}

/// <summary>An operation refused before acting on an entry other than the one that was meant.</summary>
public sealed class RemoteNameRefusedException : IOException
{
    /// <summary>Creates the refusal of an operation on the named entry.</summary>
    public RemoteNameRefusedException(RemoteNameRefusalReason reason, string entryName)
        : base($"Refused a remote operation on '{entryName}': {reason}.")
    {
        Reason = reason;
        EntryName = entryName;
    }

    /// <summary>Why the operation was refused.</summary>
    public RemoteNameRefusalReason Reason { get; }

    /// <summary>The name, or for a rename the entry, that caused the refusal.</summary>
    public string EntryName { get; }
}
