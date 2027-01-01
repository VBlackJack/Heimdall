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

using System.Globalization;
using System.IO;
using Heimdall.Core.Configuration;
using Heimdall.Core.Import;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Ssh;

namespace Heimdall.App.Services.Import;

/// <summary>
/// The automatic-rename rule both import services apply to a display-name conflict.
/// </summary>
/// <remarks>
/// The .rdp import and the profile import reach the same conflict from two entry points and have
/// to resolve it to the same name, so the rule is held here once. Two verbatim copies of it used
/// to sit in the two services, where either could be edited alone and the surfaces would disagree
/// with nothing failing.
/// </remarks>
internal static class ImportAutoRename
{
    /// <summary>Locale key holding the "{0} (Imported {1})" rename template.</summary>
    internal const string RenameSuffixKey = "DialogImportRdpRenameSuffix";

    /// <summary>
    /// Word-free rename template used when the active locale carries no rename key, or a template
    /// that drops the numeric placeholder. The search in <see cref="Build"/> can only converge on
    /// a template that varies with the suffix.
    /// </summary>
    internal const string NeutralRenameTemplate = "{0} ({1})";

    /// <summary>The name already in the inventory is the implicit first, so the search starts here.</summary>
    internal const int FirstAutoRenameSuffix = 2;

    /// <summary>
    /// Returns the first name derived from <paramref name="baseName"/> that no profile in
    /// <paramref name="inventory"/> already carries.
    /// </summary>
    internal static string Build(
        string baseName,
        IReadOnlyList<ServerProfileDto> inventory,
        LocalizationManager localizer)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(localizer);

        // The suffix ends up in the persisted DisplayName the user reads, so it follows the active
        // locale like the generated fallback name does.
        var template = localizer[RenameSuffixKey];
        if (string.Equals(template, RenameSuffixKey, StringComparison.Ordinal)
            || !template.Contains("{1}", StringComparison.Ordinal))
        {
            template = NeutralRenameTemplate;
        }

        var suffix = FirstAutoRenameSuffix;
        var candidate = string.Format(CultureInfo.CurrentCulture, template, baseName, suffix);
        while (inventory.Any(server => string.Equals(server.DisplayName, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            suffix++;
            candidate = string.Format(CultureInfo.CurrentCulture, template, baseName, suffix);
        }

        return candidate;
    }
}

public interface IRdpImportService
{
    Task<RdpImportPreview> PreviewAsync(string[] filePaths, CancellationToken ct);

    Task<RdpImportResult> ApplyAsync(RdpImportPreview preview, RdpImportSelection selection, CancellationToken ct);
}

public sealed class RdpImportService(IConfigManager configManager, LocalizationManager localizer) : IRdpImportService
{
    private static readonly HashSet<string> GenericImportedNames = new(
    [
        "default",
        "connection",
        "remote desktop connection"
    ], StringComparer.OrdinalIgnoreCase);

    /// <summary>Value of <c>drivestoredirect</c> that already means every local drive.</summary>
    private const string AllDrivesToken = "*";

    private const int MinPortNumber = 1;

    private const int MaxPortNumber = 65535;

    private readonly IConfigManager _configManager = configManager;
    private readonly LocalizationManager _localizer = localizer;

    public async Task<RdpImportPreview> PreviewAsync(string[] filePaths, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        var normalizedPaths = filePaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => string.Equals(Path.GetExtension(path), ".rdp", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var currentServers = await _configManager.LoadServersAsync();
        var existingNameMap = currentServers
            .Where(server => !string.IsNullOrWhiteSpace(server.DisplayName))
            .GroupBy(server => server.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().DisplayName, StringComparer.OrdinalIgnoreCase);

        var entries = new List<RdpImportPreviewEntry>();
        var filesNotFound = new List<string>();
        var filesUnreadable = new List<string>();

        foreach (var path in normalizedPaths)
        {
            ct.ThrowIfCancellationRequested();

            if (!File.Exists(path))
            {
                filesNotFound.Add(path);
                continue;
            }

            string content;
            try
            {
                // A .rdp file is untrusted text the user was invited to drag in. The JSON import
                // path caps its input the same way; without the cap one oversized file aborts the
                // whole batch instead of degrading like an unreadable one.
                FileInfo fileInfo = new(path);
                if (fileInfo.Length > AppConstants.MaxImportFileSizeBytes)
                {
                    filesUnreadable.Add(path);
                    Core.Logging.FileLogger.Warn(
                        $"[RdpImport] {Path.GetFileName(path)} rejected: {fileInfo.Length} bytes exceed the " +
                        $"{AppConstants.MaxImportFileSizeBytes}-byte import limit.");
                    continue;
                }

                content = await File.ReadAllTextAsync(path, ct);
            }
            catch (UnauthorizedAccessException)
            {
                filesUnreadable.Add(path);
                continue;
            }
            catch (IOException)
            {
                filesUnreadable.Add(path);
                continue;
            }

            var schema = RdpFileParser.Parse(content);
            var proposedName = DeriveProposedName(path, schema);
            var candidate = CreateCandidate(proposedName);
            var skippedMappings = new List<string>();

            var parseErrorMessage = TryMapSchema(schema, candidate, skippedMappings);
            var hasParseError = parseErrorMessage is not null;

            // The import boundary every other import crosses: a file written elsewhere may not
            // turn on drive or USB redirection for a host of its choosing.
            ImportedProfileSanitizationReport sanitization = ImportedProfileSanitizer.Sanitize([candidate]);
            IReadOnlyList<ImportedTrustFlag> resetTrustFlags = sanitization.Items.Count == 0
                ? []
                : sanitization.Items[0].ResetFlags;

            entries.Add(new RdpImportPreviewEntry
            {
                SourceFilePath = path,
                ProposedName = proposedName,
                Candidate = candidate,
                HasPasswordBlob = schema.HasPasswordBlob,
                HasParseError = hasParseError,
                ParseErrorMessage = parseErrorMessage,
                UnknownKeyCount = schema.UnknownKeys.Count,
                SkippedMappings = skippedMappings,
                ResetTrustFlags = resetTrustFlags,
                Schema = schema
            });
        }

        var proposedNameCounts = entries
            .Where(entry => !entry.HasParseError)
            .GroupBy(entry => entry.ProposedName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);

        var finalEntries = entries
            .Select(entry =>
            {
                var hasExistingConflict = existingNameMap.TryGetValue(entry.ProposedName, out var conflictingName);
                var hasBatchConflict = proposedNameCounts.TryGetValue(entry.ProposedName, out var count) && count > 1;
                return new RdpImportPreviewEntry
                {
                    SourceFilePath = entry.SourceFilePath,
                    ProposedName = entry.ProposedName,
                    Candidate = entry.Candidate,
                    HasPasswordBlob = entry.HasPasswordBlob,
                    HasParseError = entry.HasParseError,
                    ParseErrorMessage = entry.ParseErrorMessage,
                    HasNameConflict = !entry.HasParseError && (hasExistingConflict || hasBatchConflict),
                    ConflictingExistingName = hasExistingConflict ? conflictingName : hasBatchConflict ? entry.ProposedName : null,
                    UnknownKeyCount = entry.UnknownKeyCount,
                    SkippedMappings = entry.SkippedMappings,
                    ResetTrustFlags = entry.ResetTrustFlags,
                    Schema = entry.Schema
                };
            })
            .ToList();

        return new RdpImportPreview
        {
            Entries = finalEntries,
            FilesNotFound = filesNotFound,
            FilesUnreadable = filesUnreadable
        };
    }

    public async Task<RdpImportResult> ApplyAsync(RdpImportPreview preview, RdpImportSelection selection, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(selection);

        var previewMap = preview.Entries.ToDictionary(entry => entry.SourceFilePath, StringComparer.OrdinalIgnoreCase);
        return await _configManager.MutateServersAsync(inventory =>
        {
            var warnings = new List<string>();
            var importedCount = 0;
            var replacedCount = 0;
            var renamedCount = 0;
            var skippedCount = 0;
            var passwordsIgnoredCount = 0;
            var passwordsClearedCount = 0;
            var sanitized = new List<ImportedItemSanitization>();

            // The profiles this batch wrote: a later file may not overwrite one of them.
            HashSet<ServerProfileDto> writtenProfiles = new(ReferenceEqualityComparer.Instance);

            foreach (RdpImportSelectionEntry selectionEntry in selection.Entries)
            {
                ct.ThrowIfCancellationRequested();

                if (!selectionEntry.IsSelected ||
                    !previewMap.TryGetValue(selectionEntry.SourceFilePath, out RdpImportPreviewEntry? previewEntry))
                {
                    continue;
                }

                if (previewEntry.HasParseError)
                {
                    skippedCount++;
                    warnings.Add(previewEntry.ParseErrorMessage ?? previewEntry.SourceFilePath);
                    continue;
                }

                if (previewEntry.HasPasswordBlob)
                {
                    passwordsIgnoredCount++;
                }

                var currentName = previewEntry.Candidate.DisplayName;
                var existingIndex = inventory.FindIndex(server =>
                    string.Equals(server.DisplayName, currentName, StringComparison.OrdinalIgnoreCase));

                if (existingIndex >= 0)
                {
                    // Conflicts are computed once, before the batch runs. A row the preview showed
                    // as conflict-free carries the Skip default that was never displayed for it, so
                    // a name claimed by an earlier entry of the same batch must not drop the file.
                    RdpConflictResolution resolution = previewEntry.HasNameConflict
                        ? selectionEntry.ConflictResolution
                        : RdpConflictResolution.AutoRename;

                    if (resolution == RdpConflictResolution.Replace && writtenProfiles.Contains(inventory[existingIndex]))
                    {
                        resolution = RdpConflictResolution.AutoRename;
                    }

                    switch (resolution)
                    {
                        case RdpConflictResolution.Skip:
                            skippedCount++;
                            continue;

                        case RdpConflictResolution.Replace:
                            {
                                ServerProfileDto existing = inventory[existingIndex];
                                ServerProfileDto replaced = ReplaceExisting(existing, previewEntry);
                                if (DestinationDiffers(existing, replaced))
                                {
                                    passwordsClearedCount += ClearSavedPasswords(replaced);
                                }

                                // The file is mapped onto the existing profile again here, so the
                                // switches it would turn on are turned off again; a switch the user
                                // had already turned on stays theirs.
                                IReadOnlyList<ImportedTrustFlag> turnedOn = ImportedTrustFlags.ResetTurnedOn(existing, replaced);
                                AddSanitized(sanitized, replaced.DisplayName, turnedOn);
                                inventory[existingIndex] = replaced;
                                writtenProfiles.Add(replaced);
                            }

                            replacedCount++;
                            LogImport(previewEntry, "replaced");
                            continue;

                        case RdpConflictResolution.AutoRename:
                            {
                                var renamed = CloneCandidate(previewEntry.Candidate);
                                renamed.DisplayName = ImportAutoRename.Build(renamed.DisplayName, inventory, _localizer);
                                inventory.Add(renamed);
                                writtenProfiles.Add(renamed);
                                AddSanitized(sanitized, renamed.DisplayName, previewEntry.ResetTrustFlags);
                                importedCount++;
                                renamedCount++;
                                LogImport(previewEntry, $"renamed to '{renamed.DisplayName}'");
                                continue;
                            }
                    }
                }

                var candidate = CloneCandidate(previewEntry.Candidate);
                inventory.Add(candidate);
                writtenProfiles.Add(candidate);
                AddSanitized(sanitized, candidate.DisplayName, previewEntry.ResetTrustFlags);
                importedCount++;
                LogImport(previewEntry, "imported");
            }

            if (passwordsClearedCount > 0)
            {
                warnings.Add(_localizer.FormatCount(
                    passwordsClearedCount,
                    "ImportWarningPasswordsClearedOne",
                    "ImportWarningPasswordsCleared",
                    passwordsClearedCount));
            }

            return new RdpImportResult
            {
                ImportedCount = importedCount,
                ReplacedCount = replacedCount,
                RenamedCount = renamedCount,
                SkippedCount = skippedCount,
                PasswordsIgnoredCount = passwordsIgnoredCount,
                PasswordsClearedCount = passwordsClearedCount,
                Warnings = warnings,
                Sanitization = sanitized.Count == 0
                    ? ImportedProfileSanitizationReport.Empty
                    : new ImportedProfileSanitizationReport(sanitized)
            };
        });
    }

    private static void AddSanitized(
        List<ImportedItemSanitization> sanitized,
        string name,
        IReadOnlyList<ImportedTrustFlag> resetFlags)
    {
        if (resetFlags.Count > 0)
        {
            sanitized.Add(new ImportedItemSanitization(name, [], resetFlags));
        }
    }

    private static ServerProfileDto CreateCandidate(string proposedName) =>
        new()
        {
            Id = Guid.NewGuid().ToString(),
            DisplayName = proposedName,
            Origin = ProfileOrigin.ImportRdp,
            ConnectionType = "RDP",
            RemotePort = Heimdall.Core.Models.DefaultPorts.Rdp
        };

    private string? TryMapSchema(
        RdpFileSchema schema,
        ServerProfileDto candidate,
        ICollection<string> skippedMappings)
    {
        var address = !string.IsNullOrWhiteSpace(schema.FullAddress)
            ? schema.FullAddress
            : schema.AlternateFullAddress;

        if (!TrySplitHostAndPort(address, out var host, out var port, out var portOutOfRange))
        {
            return _localizer["WarningImportRdpInvalidAddress"];
        }

        candidate.RemoteServer = host;
        candidate.RemotePort = port;

        if (portOutOfRange)
        {
            skippedMappings.Add("full address port");
            Core.Logging.FileLogger.Info(
                "[RdpImport] Port in 'full address' is outside 1-65535; the default RDP port is used.");
        }

        if (!string.IsNullOrWhiteSpace(schema.Username))
        {
            candidate.RdpUsername = schema.Username;
        }

        // Credential identity and the console switch are read from the profile on every path,
        // whether or not it follows the application defaults, so neither raises the flag below.
        if (!string.IsNullOrWhiteSpace(schema.Domain))
        {
            candidate.RdpDomain = schema.Domain;
        }

        if (schema.AdministrativeSession.HasValue)
        {
            candidate.RdpAdminMode = schema.AdministrativeSession.Value;
        }

        // Every assignment below writes a per-profile RDP setting, which the connect-time resolver
        // only reads once the profile stops following the application defaults.
        var carriesPerProfileSettings = false;

        if (schema.AudioMode.HasValue)
        {
            candidate.RdpAudioMode = MapAudioMode(schema.AudioMode.Value);
            carriesPerProfileSettings = true;
        }

        if (schema.AudioCaptureMode.HasValue)
        {
            candidate.RdpAudioCapture = schema.AudioCaptureMode.Value;
            carriesPerProfileSettings = true;
        }

        if (schema.RedirectClipboard.HasValue)
        {
            candidate.RdpRedirectClipboard = schema.RedirectClipboard.Value;
            carriesPerProfileSettings = true;
        }

        if (schema.RedirectPrinters.HasValue)
        {
            candidate.RdpRedirectPrinters = schema.RedirectPrinters.Value;
            carriesPerProfileSettings = true;
        }

        if (schema.RedirectSmartCards.HasValue)
        {
            candidate.RdpRedirectSmartCards = schema.RedirectSmartCards.Value;
            carriesPerProfileSettings = true;
        }

        if (schema.RedirectComPorts.HasValue)
        {
            candidate.RdpRedirectComPorts = schema.RedirectComPorts.Value;
            carriesPerProfileSettings = true;
        }

        bool? redirectDrives = ResolveDriveRedirection(schema.RedirectDrives, schema.DrivesToRedirect);
        if (redirectDrives.HasValue)
        {
            candidate.RdpRedirectDrives = redirectDrives.Value;
            carriesPerProfileSettings = true;

            // The profile carries a single all-drives flag, so a scoped list such as "C:;" is
            // committed as "redirect every local drive". Disclose the widening instead of hiding it.
            if (candidate.RdpRedirectDrives
                && !string.IsNullOrWhiteSpace(schema.DrivesToRedirect)
                && !string.Equals(schema.DrivesToRedirect.Trim(), AllDrivesToken, StringComparison.Ordinal))
            {
                skippedMappings.Add("drivestoredirect");
                Core.Logging.FileLogger.Info(
                    "[RdpImport] 'drivestoredirect' names specific drives; the profile can only store " +
                    "an all-drives flag.");
            }
        }

        if (schema.UsbDevicesToRedirect is not null)
        {
            candidate.RdpRedirectUsb = !string.IsNullOrWhiteSpace(schema.UsbDevicesToRedirect);
            carriesPerProfileSettings = true;
        }

        if (schema.CamerasToRedirect is not null)
        {
            candidate.RdpRedirectWebcam = !string.IsNullOrWhiteSpace(schema.CamerasToRedirect);
            carriesPerProfileSettings = true;
        }

        if (schema.Compression.HasValue)
        {
            candidate.RdpCompression = schema.Compression.Value;
            carriesPerProfileSettings = true;
        }

        if (schema.BitmapCachePersistEnable.HasValue)
        {
            candidate.RdpBitmapCaching = schema.BitmapCachePersistEnable.Value;
            carriesPerProfileSettings = true;
        }

        if (schema.AutoReconnectionEnabled.HasValue)
        {
            candidate.RdpAutoReconnect = schema.AutoReconnectionEnabled.Value;
            carriesPerProfileSettings = true;
        }

        if (schema.DynamicResolution.HasValue)
        {
            candidate.RdpDynamicResolution = schema.DynamicResolution.Value;
            carriesPerProfileSettings = true;
        }

        if (schema.UseMultiMon.HasValue)
        {
            candidate.RdpMultiMonitor = schema.UseMultiMon.Value;
            carriesPerProfileSettings = true;
        }

        if (schema.SessionBpp.HasValue)
        {
            // A file can say 8 or 15; the profile carries 16, 24 or 32, and the floor is what
            // the connect-time resolver made of the lower values anyway.
            candidate.RdpColorDepth = Heimdall.Core.Rdp.RdpDisplayLimits.NormalizeColorDepth(schema.SessionBpp.Value);
            carriesPerProfileSettings = true;
        }

        // NLA state lives in enablecredsspsupport and nowhere else. authentication level describes
        // server authentication only, so deriving NLA from it silently disabled NLA on any profile
        // exported with NLA enabled and server authentication not required, which writes level 0.
        // Values outside each field's documented range leave the candidate default untouched rather
        // than weakening it implicitly.
        if (schema.EnableCredSspSupport is int credSspSupport && credSspSupport is 0 or 1)
        {
            candidate.RdpNla = credSspSupport == 1;
            carriesPerProfileSettings = true;
        }

        if (schema.AuthenticationLevel is int authenticationLevel && authenticationLevel is 0 or 1 or 2)
        {
            candidate.RdpStrictServerAuthentication = authenticationLevel == 1;
            carriesPerProfileSettings = true;
        }

        // An absent gatewayusagemethod is not a request to route the session: mstsc treats it as
        // no gateway, and fabricating one here would let a crafted file put a third party in the
        // path of the session and of its credential exchange.
        if (!string.IsNullOrWhiteSpace(schema.GatewayHostname)
            && schema.GatewayUsageMethod is int gatewayUsageMethod
            && gatewayUsageMethod != 0)
        {
            candidate.RdpGateway = schema.GatewayHostname;
        }

        if (schema.ScreenModeId.HasValue)
        {
            skippedMappings.Add("screen mode id");
            Core.Logging.FileLogger.Info("[RdpImport] Skipped mapping for key 'screen mode id' (no target field).");
        }

        if (schema.DesktopWidth.HasValue || schema.DesktopHeight.HasValue)
        {
            skippedMappings.Add("desktop size");
            Core.Logging.FileLogger.Info("[RdpImport] Skipped mapping for desktopwidth/desktopheight (no target fields).");
        }

        if (carriesPerProfileSettings)
        {
            // Without this the resolver answers from the application defaults and every value
            // mapped above is inert. A file carrying only an address keeps following the defaults.
            candidate.RdpUseGlobalDefaults = false;
        }

        return null;
    }

    /// <summary>
    /// The drive redirection a file asks for, from the two keys that can carry it.
    /// </summary>
    /// <remarks>
    /// <para><c>redirectdrives:i:</c> is the key the Remote Desktop client reads and the one it
    /// writes back when it saves a file; <c>drivestoredirect:s:</c> is the newer key, which the
    /// client also reads and which wins when both are present (measured on mstsc 10.0.26100,
    /// 2026-09-05: <c>drivestoredirect:s:*</c> beside <c>redirectdrives:i:0</c> redirects). The
    /// import used to read the newer key alone, so every file the client itself had saved lost
    /// its drives on the way in.</para>
    /// <para>An empty <c>drivestoredirect</c> beside a <c>redirectdrives</c> switch defers to the
    /// switch: the empty value was not measured against it, and the switch is the client's own
    /// record of the answer.</para>
    /// </remarks>
    /// <returns>True or false when the file says, null when it carries neither key.</returns>
    internal static bool? ResolveDriveRedirection(bool? redirectDrives, string? drivesToRedirect)
    {
        if (!string.IsNullOrWhiteSpace(drivesToRedirect))
        {
            return true;
        }

        if (redirectDrives.HasValue)
        {
            return redirectDrives.Value;
        }

        return drivesToRedirect is null ? null : false;
    }

    private static int MapAudioMode(int value) => value switch
    {
        0 => 1, // local playback in .rdp
        1 => 2, // remote playback in .rdp
        _ => 0  // disabled
    };

    private static bool TrySplitHostAndPort(
        string? fullAddress,
        out string host,
        out int port,
        out bool portOutOfRange)
    {
        host = string.Empty;
        port = Heimdall.Core.Models.DefaultPorts.Rdp;
        portOutOfRange = false;

        if (string.IsNullOrWhiteSpace(fullAddress))
        {
            return false;
        }

        var trimmed = fullAddress.Trim();
        if (trimmed.StartsWith('['))
        {
            var closingBracket = trimmed.IndexOf(']');
            if (closingBracket > 0)
            {
                host = trimmed[..(closingBracket + 1)];
                if (closingBracket + 2 < trimmed.Length &&
                    trimmed[closingBracket + 1] == ':' &&
                    int.TryParse(trimmed[(closingBracket + 2)..], out var parsedPort))
                {
                    // Same contract as the plain host:port branch below: a port outside the
                    // protocol range is reported and the default is kept, never written through.
                    if (IsValidPort(parsedPort))
                    {
                        port = parsedPort;
                    }
                    else
                    {
                        portOutOfRange = true;
                    }
                }

                return true;
            }
        }

        var colonCount = trimmed.Count(ch => ch == ':');
        if (colonCount == 1)
        {
            var separator = trimmed.LastIndexOf(':');
            var hostPart = trimmed[..separator].Trim();
            var portPart = trimmed[(separator + 1)..].Trim();

            if (!string.IsNullOrWhiteSpace(hostPart))
            {
                host = hostPart;
                if (int.TryParse(portPart, out var parsedPort))
                {
                    if (IsValidPort(parsedPort))
                    {
                        port = parsedPort;
                    }
                    else
                    {
                        portOutOfRange = true;
                    }
                }

                return true;
            }
        }

        host = trimmed;
        return true;
    }

    private static bool IsValidPort(int port) => port is >= MinPortNumber and <= MaxPortNumber;

    private string DeriveProposedName(string filePath, RdpFileSchema schema)
    {
        var fileName = Path.GetFileNameWithoutExtension(filePath)?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(fileName) &&
            !GenericImportedNames.Contains(fileName))
        {
            return fileName;
        }

        if (!string.IsNullOrWhiteSpace(schema.AlternateFullAddress))
        {
            return schema.AlternateFullAddress.Trim();
        }

        if (!string.IsNullOrWhiteSpace(schema.FullAddress))
        {
            return schema.FullAddress.Trim();
        }

        return _localizer["DialogImportRdpFallbackName"];
    }

    /// <summary>
    /// Writes what the file carries onto the existing profile, and nothing else.
    /// </summary>
    /// <remarks>
    /// <para>The replacement used to be rebuilt from the candidate field by field, which reset
    /// everything a .rdp file cannot express: the fixed resolution the import itself reports as
    /// a skipped mapping, the domain, the aspect ratio, anti-idle, the admin and full-screen
    /// switches, the post-connect steps and the saved password. Three fields had been rescued one
    /// at a time (the SSH gateway, the local port, the vault entry); the rest had the same
    /// shape.</para>
    /// <para>So the existing profile is cloned and the file's schema is mapped onto the clone by
    /// the same code the preview used. A field the file names is overwritten; a field it does
    /// not name keeps the value the user had. The identity, the name and the address are the
    /// three things a Replace always takes from the file.</para>
    /// <para>The saved password is the one value the caller may still remove: it was given for a
    /// destination, and is not carried to another one (<see cref="DestinationDiffers"/>). That
    /// removal is counted and reported, never silent.</para>
    /// </remarks>
    private ServerProfileDto ReplaceExisting(ServerProfileDto existing, RdpImportPreviewEntry previewEntry)
    {
        ServerProfileDto candidate = previewEntry.Candidate;
        ServerProfileDto replaced = existing.CloneFaithfully();
        replaced.DisplayName = candidate.DisplayName;
        replaced.Origin = ProfileOrigin.ImportRdp;
        replaced.ConnectionType = "RDP";
        replaced.RemoteServer = candidate.RemoteServer;
        replaced.RemotePort = candidate.RemotePort;

        // The stored linkage is kept but the name and the host now come from the file.
        replaced.CredentialLookupConfirmed = false;

        if (previewEntry.Schema is not null)
        {
            // The mapping already ran once on the candidate, so it cannot fail here; the skipped
            // mappings it reports were shown in the preview.
            _ = TryMapSchema(previewEntry.Schema, replaced, new List<string>());
        }

        return replaced;
    }

    /// <summary>
    /// Whether a saved password would now go somewhere it was not given for: another protocol,
    /// host, port, RD gateway or account. A different spelling of the same value is not a change.
    /// </summary>
    private static bool DestinationDiffers(ServerProfileDto stored, ServerProfileDto replaced) =>
        !string.Equals(stored.ConnectionType, replaced.ConnectionType, StringComparison.OrdinalIgnoreCase)
        || !SameHost(stored.RemoteServer, replaced.RemoteServer)
        || EffectivePort(stored.RemotePort) != EffectivePort(replaced.RemotePort)
        || !SameHost(stored.RdpGateway, replaced.RdpGateway)
        || !SameAccount(stored, replaced);

    internal static bool SameHost(string? left, string? right) =>
        string.Equals(NormalizeHost(left), NormalizeHost(right), StringComparison.OrdinalIgnoreCase);

    // One spelling per host: brackets and compression of an IPv6 literal are not a change.
    private static string NormalizeHost(string? host) => HostKeyHostName.Canonicalize(host ?? string.Empty);

    private static int EffectivePort(int port) => port > 0 ? port : Heimdall.Core.Models.DefaultPorts.Rdp;

    internal static bool SameAccount(ServerProfileDto left, ServerProfileDto right)
    {
        (string leftDomain, string leftUser) = SplitAccount(left);
        (string rightDomain, string rightUser) = SplitAccount(right);
        return string.Equals(leftDomain, rightDomain, StringComparison.OrdinalIgnoreCase)
            && string.Equals(leftUser, rightUser, StringComparison.OrdinalIgnoreCase);
    }

    private static (string Domain, string User) SplitAccount(ServerProfileDto profile)
    {
        string user = profile.RdpUsername?.Trim() ?? string.Empty;
        int separator = user.IndexOf('\\');
        return separator < 0
            ? (profile.RdpDomain?.Trim() ?? string.Empty, user)
            : (user[..separator], user[(separator + 1)..]);
    }

    /// <summary>
    /// Removes every password saved for the profile's host and returns how many there were. An RD
    /// gateway has no password of its own: it is signed in with the RDP one.
    /// </summary>
    private static int ClearSavedPasswords(ServerProfileDto profile)
    {
        string?[] saved =
        [
            profile.RdpPasswordEncrypted,
            profile.SshPasswordEncrypted,
            profile.TelnetPasswordEncrypted,
            profile.VncPassword,
            profile.WinRmPasswordEncrypted,
            profile.FtpPasswordEncrypted,
            profile.WebPasswordEncrypted
        ];

        profile.RdpPasswordEncrypted = null;
        profile.SshPasswordEncrypted = null;
        profile.TelnetPasswordEncrypted = null;
        profile.VncPassword = null;
        profile.WinRmPasswordEncrypted = null;
        profile.FtpPasswordEncrypted = null;
        profile.WebPasswordEncrypted = null;

        return saved.Count(password => !string.IsNullOrEmpty(password));
    }

    private static ServerProfileDto CloneCandidate(ServerProfileDto candidate)
    {
        return new ServerProfileDto
        {
            Id = candidate.Id,
            DisplayName = candidate.DisplayName,
            Origin = ProfileOrigin.ImportRdp,
            CredentialLookupConfirmed = candidate.CredentialLookupConfirmed,
            RemoteServer = candidate.RemoteServer,
            RemotePort = candidate.RemotePort,
            ConnectionType = candidate.ConnectionType,
            RdpUsername = candidate.RdpUsername,
            RdpDomain = candidate.RdpDomain,
            RdpAdminMode = candidate.RdpAdminMode,
            RdpMode = candidate.RdpMode,
            RdpUseGlobalDefaults = candidate.RdpUseGlobalDefaults,
            RdpRedirectClipboard = candidate.RdpRedirectClipboard,
            RdpRedirectDrives = candidate.RdpRedirectDrives,
            RdpRedirectPrinters = candidate.RdpRedirectPrinters,
            RdpRedirectComPorts = candidate.RdpRedirectComPorts,
            RdpRedirectSmartCards = candidate.RdpRedirectSmartCards,
            RdpRedirectWebcam = candidate.RdpRedirectWebcam,
            RdpRedirectUsb = candidate.RdpRedirectUsb,
            RdpAudioMode = candidate.RdpAudioMode,
            RdpAudioCapture = candidate.RdpAudioCapture,
            RdpMultiMonitor = candidate.RdpMultiMonitor,
            RdpSelectedMonitorIndices = [.. candidate.RdpSelectedMonitorIndices],
            RdpDynamicResolution = candidate.RdpDynamicResolution,
            RdpNla = candidate.RdpNla,
            RdpStrictServerAuthentication = candidate.RdpStrictServerAuthentication,
            RdpColorDepth = candidate.RdpColorDepth,
            RdpBitmapCaching = candidate.RdpBitmapCaching,
            RdpCompression = candidate.RdpCompression,
            RdpHardwareAcceleration = candidate.RdpHardwareAcceleration,
            RdpAutoReconnect = candidate.RdpAutoReconnect,
            RdpPerformanceFlags = candidate.RdpPerformanceFlags,
            RdpDisableUdp = candidate.RdpDisableUdp,
            RdpGateway = candidate.RdpGateway
        };
    }

    private static void LogImport(RdpImportPreviewEntry previewEntry, string action)
    {
        Core.Logging.FileLogger.Info(
            $"[RdpImport] {Path.GetFileName(previewEntry.SourceFilePath)} {action}: " +
            $"{previewEntry.UnknownKeyCount} unknown key(s), {previewEntry.SkippedMappings.Count} skipped mapping(s), " +
            $"passwordBlob={previewEntry.HasPasswordBlob}.");
    }
}
