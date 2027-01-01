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

namespace Heimdall.Rdp.Display;

/// <summary>
/// Decides whether the embedded RDP surface may receive keyboard focus without
/// stealing focus from hidden tabs, reconnect overlays, inactive windows,
/// credential autofill, or another place the user is typing in.
/// </summary>
public static class RdpSurfaceFocusPolicy
{
    public static bool ShouldFocusSurface(
        bool viewVisible,
        bool reconnectOverlayVisible,
        bool windowIsForeground,
        bool autofillInFlight,
        bool keyboardElsewhere = false)
        => viewVisible && !reconnectOverlayVisible && windowIsForeground && !autofillInFlight
            && !keyboardElsewhere;
}
