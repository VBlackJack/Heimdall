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

namespace Heimdall.App.Services;

/// <summary>
/// Whether the command library could be opened at startup. Recorded here because the startup
/// step that finds out runs before the main view model exists.
/// </summary>
internal sealed class CommandLibraryState
{
    /// <summary>The sentence every surface of the library shows while it is unavailable.</summary>
    public const string UnavailableMessageKey = "ToolCmdLibUnavailable";

    /// <summary>
    /// True when the database could not be opened, upgraded or read at startup: the library
    /// refuses to read or write it until the next start.
    /// </summary>
    public bool IsUnavailable { get; private set; }

    /// <summary>Records that the database could not be opened, upgraded or read.</summary>
    public void MarkUnavailable() => IsUnavailable = true;
}
