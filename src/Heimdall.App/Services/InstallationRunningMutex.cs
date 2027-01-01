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

using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using Heimdall.Core.Logging;

namespace Heimdall.App.Services;

/// <summary>
/// Tells Setup and the uninstaller that an installed copy is running, in whatever Windows
/// session, so they ask to close it before they touch a file.
/// </summary>
/// <remarks>
/// Only a copy the installer registered holds it: a portable archive, an MSI deployment or a
/// build output runs from other files, which an update does not replace. The handle is held
/// and the mutex is never owned; its existence is the whole signal.
/// </remarks>
internal sealed class InstallationRunningMutex : IDisposable
{
    private readonly Mutex _mutex;

    private InstallationRunningMutex(Mutex mutex) => _mutex = mutex;

    /// <summary>
    /// Holds the named mutex for the lifetime of the returned object, or returns null when this
    /// copy was not installed in place or the object cannot be created or opened.
    /// </summary>
    internal static InstallationRunningMutex? TryHold(string name, bool installedInPlace)
    {
        if (!installedInPlace)
        {
            return null;
        }

        // Setup may run as another account, which only needs to see that the object exists.
        var security = new MutexSecurity();
        security.AddAccessRule(new MutexAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, domainSid: null),
            MutexRights.Synchronize,
            AccessControlType.Allow));

        try
        {
            return new InstallationRunningMutex(
                MutexAcl.Create(initiallyOwned: false, name, out _, security));
        }
        catch (UnauthorizedAccessException)
        {
            // Another copy created it: Create asks for full control, which that rule refuses.
            // A handle of our own keeps the object alive after that copy exits.
        }
        catch (Exception ex) when (ex is IOException or WaitHandleCannotBeOpenedException)
        {
            FileLogger.Warn("[Updates] the running-installation mutex is unavailable", ex);
            return null;
        }

        try
        {
            if (MutexAcl.TryOpenExisting(name, MutexRights.Synchronize, out Mutex? existing))
            {
                return new InstallationRunningMutex(existing);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            FileLogger.Warn("[Updates] the running-installation mutex cannot be opened", ex);
        }

        return null;
    }

    public void Dispose() => _mutex.Dispose();
}
