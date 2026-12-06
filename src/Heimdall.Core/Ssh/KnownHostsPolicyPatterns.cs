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

namespace Heimdall.Core.Ssh;

/// <summary>
/// Classifies the host pattern list of a known_hosts <c>@cert-authority</c> rule.
/// </summary>
public static class KnownHostsPolicyPatterns
{
    private const char PatternSeparator = ',';
    private const char NegationPrefix = '!';

    /// <summary>
    /// Returns true when a pattern list matches without naming any host: a positive pattern made of
    /// wildcards and dots only (<c>*</c>, <c>*.*</c>, <c>?</c>). A CA with such a pattern vouches for
    /// every host the client ever connects to.
    /// </summary>
    public static bool IsBroad(string? hostPatterns)
    {
        if (string.IsNullOrWhiteSpace(hostPatterns))
        {
            return true;
        }

        foreach (var token in hostPatterns.Split(PatternSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token[0] == NegationPrefix)
            {
                continue;
            }

            if (token.Trim('*', '?', '.').Length == 0)
            {
                return true;
            }
        }

        return false;
    }
}
