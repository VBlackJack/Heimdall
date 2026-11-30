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

namespace Heimdall.App.ViewModels;

/// <summary>
/// A privileged atomic write could not carry the replaced file's owner, group, mode or attributes
/// over to the new content, so the script refused and left the target as it was.
/// </summary>
/// <remarks>
/// Raised for the exit status the script uses for that refusal. The script's own stderr is not
/// kept: the message the user sees is localized, never the raw remote text.
/// </remarks>
internal sealed class SudoMetadataNotPreservedException : Exception
{
    public SudoMetadataNotPreservedException()
        : base("The privileged write could not keep the owner and attributes of the file; it was left unchanged.")
    {
    }
}
