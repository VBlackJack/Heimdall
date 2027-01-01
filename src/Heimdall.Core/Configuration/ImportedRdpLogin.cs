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
/// Puts the login another connection manager stored into the RDP fields of a profile.
/// </summary>
internal static class ImportedRdpLogin
{
    private static readonly char[] QualifiedLoginMarks = ['\\', '@'];

    /// <summary>
    /// The user name and the domain go to their own fields. A login that already names its domain
    /// is kept as written and the domain left empty; a domain without a user name is ignored.
    /// </summary>
    internal static void Apply(ServerProfileDto profile, string username, string? domain)
    {
        profile.RdpUsername = username;
        if (!string.IsNullOrWhiteSpace(domain) && username.IndexOfAny(QualifiedLoginMarks) < 0)
        {
            profile.RdpDomain = domain;
        }
    }
}
