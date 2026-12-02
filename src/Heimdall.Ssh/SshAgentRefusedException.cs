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

namespace Heimdall.Ssh;

/// <summary>
/// Raised when an SSH agent answers a signing request with its own refusal
/// (<c>SSH_AGENT_FAILURE</c>).
/// </summary>
/// <remarks>
/// Unlike <see cref="SshAgentSigningDeclinedException"/> this is not the user's decision, so it
/// never counts as a decline. It moves authentication on to the next key and the profile's other
/// sign-in methods; it reaches the caller only when nothing else could sign in. It stays an
/// <see cref="InvalidOperationException"/>, as the unexpected-reply failure it replaces, so a
/// caller that classified that failure keeps classifying it the same way.
/// </remarks>
public sealed class SshAgentRefusedException : InvalidOperationException
{
    public SshAgentRefusedException()
        : base("The SSH agent refused to sign the request (SSH_AGENT_FAILURE).")
    {
    }
}
