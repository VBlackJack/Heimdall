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

namespace Heimdall.Rdp;

/// <summary>
/// What the Windows RDP client would find stored for a host before it connects.
/// </summary>
public enum RdpClientStoredEntry
{
    /// <summary>No entry under any name the client looks up.</summary>
    None,

    /// <summary>The entry the client would take was staged by Heimdall for a launch.</summary>
    StagedByHeimdall,

    /// <summary>The entry the client would take was saved outside Heimdall.</summary>
    SavedOutsideHeimdall
}
