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
/// What the session tree knows about a folder that names it on the tab strip.
/// </summary>
/// <param name="CustomName">The name given to the folder for the tabs, cleaned for display, or null when it has none.</param>
/// <param name="Segments">The names of the folders from the top of the tree down to this one, as the tree's nodes carry them.</param>
/// <param name="DisplayPath">The path as shown to someone who cannot see the strip: the folder's own path, or the shared source's name and path with the shared mark.</param>
public sealed record SessionTabGroupNameInfo(string? CustomName, IReadOnlyList<string> Segments, string DisplayPath);
