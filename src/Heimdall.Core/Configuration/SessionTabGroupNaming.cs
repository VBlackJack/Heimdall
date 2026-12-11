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

namespace Heimdall.Core.Configuration;

/// <summary>
/// What a folder shows on the session tab strip when the tabs are arranged by folder and the
/// folder has no name of its own for the tabs.
/// </summary>
public enum SessionTabGroupNaming
{
    /// <summary>The name of the last folder of the path. The default: two folders can look alike.</summary>
    FolderName,

    /// <summary>
    /// The name of the last folder, with as many parent folders in front as it takes to tell the
    /// folders on the strip apart.
    /// </summary>
    ParentsWhenAmbiguous,

    /// <summary>The whole path of the folder, parents first.</summary>
    FullPath,
}
