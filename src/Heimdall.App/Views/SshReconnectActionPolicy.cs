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

namespace Heimdall.App.Views;

/// <summary>When the SSH session header offers its own Reconnect action.</summary>
internal static class SshReconnectActionPolicy
{
    /// <summary>
    /// Whether the header Reconnect button is shown: the session ended and the reconnect
    /// overlay is not already carrying the same action.
    /// </summary>
    /// <remarks>
    /// Both buttons carry the access key R. Shown together they split the accelerator, so the
    /// key moved focus between them instead of reconnecting. The countdown and connecting
    /// overlays offer no Reconnect button and do not count.
    /// </remarks>
    internal static bool IsHeaderReconnectVisible(bool isDisconnected, bool overlayShown)
        => isDisconnected && !overlayShown;
}
