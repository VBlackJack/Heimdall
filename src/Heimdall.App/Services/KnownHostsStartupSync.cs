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
using System.Text;
using Heimdall.Core.Configuration;
using Heimdall.Core.Logging;
using Heimdall.Core.Ssh;
using Heimdall.Ssh;
using SshKnownHostsImporter = Heimdall.Ssh.KnownHostsImporter;

namespace Heimdall.App.Services;

/// <summary>
/// Runs the optional known_hosts startup import without blocking WPF startup.
/// </summary>
public sealed class KnownHostsStartupSync
{
    private readonly Func<string?, KnownHostsImportReport> _importFile;
    private readonly Action<Action> _schedule;

    public KnownHostsStartupSync(IHostKeyTrustService trustService)
        : this(path => new SshKnownHostsImporter(trustService).ImportFile(path), action => _ = Task.Run(action))
    {
    }

    public KnownHostsStartupSync(
        Func<string?, KnownHostsImportReport> importFile,
        Action<Action> schedule)
    {
        _importFile = importFile;
        _schedule = schedule;
    }

    /// <summary>
    /// Loads the <c>@revoked</c> rules of the user's known_hosts into the trust service at every
    /// startup, whatever <see cref="AppSettings.KnownHostsPoliciesManagedByHeimdall"/> says: a
    /// revocation only narrows trust, so applying it is fail-safe (OpenSSH honours it too). The rules
    /// are held in memory and persisted with the next policy change. <c>@cert-authority</c> rules are
    /// never loaded here: a CA is trusted only after an explicit decision.
    /// </summary>
    /// <param name="trustService">Receives the revocation rules.</param>
    /// <param name="knownHostsPath">The file to read; the default known_hosts when null.</param>
    /// <returns>The number of <c>@cert-authority</c> rules that were ignored.</returns>
    public static int LoadRevokedRulesAtStartup(IHostKeyTrustService trustService, string? knownHostsPath = null)
    {
        ArgumentNullException.ThrowIfNull(trustService);

        try
        {
            var path = knownHostsPath ?? SshKnownHostsImporter.GetDefaultKnownHostsPath();
            if (!File.Exists(path) || new FileInfo(path).Length > KnownHostsParser.MaxFileSizeBytes)
            {
                return 0;
            }

            string content;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                content = reader.ReadToEnd();
            }

            var ignored = trustService.LoadRevokedFromKnownHosts(content, raiseEvent: false);
            if (ignored > 0)
            {
                FileLogger.Info(
                    $"Startup known_hosts policy load: {ignored} @cert-authority rule(s) ignored, they need explicit consent.");
            }

            return ignored;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            FileLogger.Warn($"Startup known_hosts policy load skipped: {ex.GetType().Name} 0x{ex.HResult:X8}");
            return 0;
        }
    }

    public bool StartIfEnabled(AppSettings settings, string? knownHostsPath = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.SyncKnownHostsAtStartup)
        {
            return false;
        }

        _schedule(() => RunImport(knownHostsPath));
        return true;
    }

    private void RunImport(string? knownHostsPath)
    {
        try
        {
            var report = _importFile(knownHostsPath);
            FileLogger.Info(
                $"known_hosts startup sync completed: imported={report.Imported}, matched={report.Matched}, conflicts={report.Conflicts.Count}, ignoredCertAuthorities={report.IgnoredCertAuthorities}, unattachedHashedPins={report.UnattachedHashedPins}, refusedKeyTypeLabelMismatches={report.RefusedKeyTypeLabelMismatches}, refusedRevoked={report.RefusedRevoked}");
        }
        catch (Exception ex)
        {
            FileLogger.Warn($"known_hosts startup sync failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
        }
    }
}
