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
using Heimdall.Ssh.Plink;

namespace Heimdall.App.Services;

internal sealed class PlinkPasswordFileJanitor
{
    /// <summary>
    /// Age after which an own password file is treated as an orphan. A live file normally lasts
    /// seconds (deleted at plink's first output byte, or once a tunnel port is bound), so ten
    /// minutes is generous. It must not go lower: the single-instance guard is per data root,
    /// so a second instance shares the same temp folder and must not sweep the first one's live
    /// files, and agent public-key files share the swept prefix (see SshAgentKeyPreflight).
    /// </summary>
    internal const int DefaultMaxAgeMinutes = 10;

    private readonly Func<string> _tempDirectory;
    private readonly Func<string, IEnumerable<string>> _enumerateFiles;
    private readonly Func<string, DateTime> _getLastWriteTimeUtc;
    private readonly Func<string, bool> _isOwnedByCurrentUser;
    private readonly Action<string> _delete;
    private readonly Func<DateTime> _utcNow;
    private readonly TimeSpan _maxAge;

    public PlinkPasswordFileJanitor(
        Func<string>? tempDirectory = null,
        Func<string, IEnumerable<string>>? enumerateFiles = null,
        Func<string, DateTime>? getLastWriteTimeUtc = null,
        Func<string, bool>? isOwnedByCurrentUser = null,
        Action<string>? delete = null,
        Func<DateTime>? utcNow = null,
        TimeSpan? maxAge = null)
    {
        _tempDirectory = tempDirectory ?? Path.GetTempPath;
        _enumerateFiles = enumerateFiles ?? DefaultEnumerate;
        _getLastWriteTimeUtc = getLastWriteTimeUtc ?? File.GetLastWriteTimeUtc;
        _isOwnedByCurrentUser = isOwnedByCurrentUser ?? DefaultIsOwnedByCurrentUser;
        _delete = delete ?? File.Delete;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _maxAge = maxAge ?? TimeSpan.FromMinutes(DefaultMaxAgeMinutes);
    }

    public SensitiveFileJanitorSweepResult SweepStale()
    {
        DateTime threshold = _utcNow() - _maxAge;
        string directory = _tempDirectory();

        IEnumerable<string> candidates;
        try
        {
            candidates = _enumerateFiles(directory);
        }
        catch (IOException ex)
        {
            FileLogger.Warn($"[PlinkPasswordFileJanitor] Enumerate failed: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
            return new SensitiveFileJanitorSweepResult(0, null);
        }
        catch (UnauthorizedAccessException ex)
        {
            FileLogger.Warn($"[PlinkPasswordFileJanitor] Enumerate unauthorized: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
            return new SensitiveFileJanitorSweepResult(0, null);
        }

        int removed = 0;
        DateTime? nextEligibleUtc = null;
        try
        {
            foreach (string path in candidates)
            {
                try
                {
                    DateTime lastWriteTimeUtc = _getLastWriteTimeUtc(path);
                    if (!IsOwnedByCurrentUser(path))
                    {
                        continue;
                    }

                    if (lastWriteTimeUtc > threshold)
                    {
                        DateTime eligibleUtc = lastWriteTimeUtc + _maxAge;
                        if (nextEligibleUtc is null || eligibleUtc < nextEligibleUtc)
                        {
                            nextEligibleUtc = eligibleUtc;
                        }

                        continue;
                    }

                    _delete(path);
                    removed++;
                }
                catch (IOException ex)
                {
                    FileLogger.Warn($"[PlinkPasswordFileJanitor] Delete failed: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
                }
                catch (UnauthorizedAccessException ex)
                {
                    FileLogger.Warn($"[PlinkPasswordFileJanitor] Delete unauthorized: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
                }
            }
        }
        catch (IOException ex)
        {
            FileLogger.Warn($"[PlinkPasswordFileJanitor] Enumerate failed: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
        }
        catch (UnauthorizedAccessException ex)
        {
            FileLogger.Warn($"[PlinkPasswordFileJanitor] Enumerate unauthorized: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
        }

        if (removed > 0)
        {
            FileLogger.Info($"[PlinkPasswordFileJanitor] Swept {removed} stale plink password file(s).");
        }

        return new SensitiveFileJanitorSweepResult(removed, nextEligibleUtc);
    }

    private static IEnumerable<string> DefaultEnumerate(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return Array.Empty<string>();
        }

        return Directory.EnumerateFiles(directory, PlinkPasswordFileNaming.SearchPattern)
            .Concat(Directory.EnumerateFiles(directory, PlinkPasswordFileNaming.LegacyTunnelSearchPattern));
    }

    private bool IsOwnedByCurrentUser(string path)
    {
        try
        {
            if (_isOwnedByCurrentUser(path))
            {
                return true;
            }

            FileLogger.Warn(
                $"[PlinkPasswordFileJanitor] Skipped password file not owned by the current user: {Path.GetFileName(path)}");
        }
        catch (Exception ex)
        {
            FileLogger.Warn(
                $"[PlinkPasswordFileJanitor] Could not validate password-file ownership: {ex.GetType().Name} HResult 0x{ex.HResult:X8}");
        }

        return false;
    }

    private static bool DefaultIsOwnedByCurrentUser(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier? currentUser = identity.User;
        if (currentUser is null)
        {
            return false;
        }

        FileSecurity security = new FileInfo(path).GetAccessControl(AccessControlSections.Owner);
        IdentityReference? owner = security.GetOwner(typeof(SecurityIdentifier));
        return currentUser.Equals(owner);
    }
}
