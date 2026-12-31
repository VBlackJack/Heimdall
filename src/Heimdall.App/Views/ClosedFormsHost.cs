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

using System.Windows.Forms.Integration;
using System.Windows.Interop;

namespace Heimdall.App.Views;

/// <summary>
/// Lets go of the <see cref="WindowsFormsHost"/> of a closed session view.
/// </summary>
/// <remarks>
/// Emptying the host is not enough. Undisposed, it stays reachable and keeps the view, its visual
/// tree and its tab for the life of the application. Disposed while still on screen, which is the
/// order a session closes in, it stays on the keyboard site list of the window it was shown in:
/// WPF takes it off that list when the host leaves the window, and a disposed host no longer
/// listens for that.
/// </remarks>
internal static class ClosedFormsHost
{
    /// <summary>
    /// Takes the host off its window's keyboard sites and disposes it. Does nothing while the host
    /// still has a child: disposing the host disposes the child, and an RDP control goes back to
    /// its provider for another session.
    /// </summary>
    public static void Release(WindowsFormsHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.Child is not null)
        {
            return;
        }

        IKeyboardInputSink sink = host;
        IKeyboardInputSite? site = sink.KeyboardInputSite;
        if (site is not null)
        {
            sink.KeyboardInputSite = null;
            site.Unregister();
        }

        host.Dispose();
    }
}
