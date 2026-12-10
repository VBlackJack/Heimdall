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

using Heimdall.Core.Network;

namespace Heimdall.App.Services;

/// <summary>
/// Thrown when an SNMP agent stops answering during a walk. It is a failure of its own, distinct from
/// the user cancelling, and it carries what was collected before the silence.
/// </summary>
public sealed class SnmpWalkTimeoutException : Exception
{
    public SnmpWalkTimeoutException(IReadOnlyList<SnmpEntry> entries)
        : base("The SNMP agent stopped answering.")
    {
        Entries = [.. entries];
    }

    /// <summary>The entries collected before the agent went quiet.</summary>
    public IReadOnlyList<SnmpEntry> Entries { get; }
}
