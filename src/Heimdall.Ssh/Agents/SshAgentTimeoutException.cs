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

namespace Heimdall.Ssh.Agents;

/// <summary>The SSH agent did not answer a signing request within the wait it was given.</summary>
public sealed class SshAgentTimeoutException : TimeoutException
{
    /// <summary>Wraps the timeout of the agent transport.</summary>
    public SshAgentTimeoutException(TimeoutException inner)
        : base("The SSH agent did not answer the signing request in time.", inner)
    {
    }
}
