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
using System.Text.Json;
using System.Text.Json.Serialization;
using Heimdall.Core.Configuration;
using Heimdall.Core.Logging;

namespace Heimdall.App.Services.SessionSnapshot;

/// <summary>
/// File-based session snapshot persistence used by the restore-on-launch flow.
/// </summary>
public sealed class SessionSnapshotService(IConfigManager configManager) : ISessionSnapshotService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly IConfigManager _configManager = configManager;

    public string SnapshotPath => Path.Combine(_configManager.ConfigPath, "session-snapshot.json");

    public async Task SaveAsync(IReadOnlyList<SessionSnapshotEntry> sessions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sessions);

        var snapshot = new SessionSnapshotFile
        {
            SchemaVersion = SessionSnapshotFile.CurrentSchemaVersion,
            SavedAtUtc = DateTime.UtcNow,
            Sessions = sessions
                .OrderBy(session => session.Order)
                .Select(CloneEntry)
                .ToList(),
        };

        var json = JsonSerializer.Serialize(snapshot, WriteOptions);
        var snapshotDirectory = Path.GetDirectoryName(SnapshotPath);
        if (!string.IsNullOrEmpty(snapshotDirectory))
        {
            Directory.CreateDirectory(snapshotDirectory);
        }

        var tempPath = $"{SnapshotPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            await File.WriteAllTextAsync(tempPath, json, Utf8NoBom, cancellationToken).ConfigureAwait(false);

            if (File.Exists(SnapshotPath))
            {
                File.Replace(tempPath, SnapshotPath, null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, SnapshotPath);
            }

            FileLogger.Info($"Session snapshot saved: {snapshot.Sessions.Count} session(s)");
        }
        finally
        {
            TryDeleteTempFile(tempPath);
        }
    }

    public async Task<SessionSnapshotFile?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(SnapshotPath))
        {
            return null;
        }

        try
        {
            var json = await File.ReadAllTextAsync(SnapshotPath, cancellationToken).ConfigureAwait(false);
            var snapshot = JsonSerializer.Deserialize<SessionSnapshotFile>(json, ReadOptions);
            if (snapshot is null)
            {
                return null;
            }

            var sessions = snapshot.Sessions ?? [];
            var originalCount = sessions.Count;
            HashSet<string>? localProfileIds = null;
            if (sessions.Any(NeedsLocalProfileLookup))
            {
                localProfileIds = await LoadLocalProfileIdsAsync().ConfigureAwait(false);
            }

            snapshot.Sessions = sessions
                .Where(entry => IsValidEntry(entry, localProfileIds))
                .OrderBy(session => session.Order)
                .ToList();

            var skippedCount = originalCount - snapshot.Sessions.Count;
            if (skippedCount > 0)
            {
                FileLogger.Warn($"Session snapshot skipped {skippedCount} invalid entrie(s).");
            }

            return snapshot;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            FileLogger.Warn("Session snapshot load failed", ex);
            return null;
        }
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            if (File.Exists(SnapshotPath))
            {
                File.Delete(SnapshotPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FileLogger.Warn("Session snapshot delete failed", ex);
        }

        return Task.CompletedTask;
    }

    private static SessionSnapshotEntry CloneEntry(SessionSnapshotEntry entry)
    {
        return new SessionSnapshotEntry
        {
            ServerId = entry.ServerId,
            ConnectionType = entry.ConnectionType,
            Order = entry.Order,
            ExtraProperties = entry.ExtraProperties is null
                ? null
                : new Dictionary<string, JsonElement>(entry.ExtraProperties),
        };
    }

    private async Task<HashSet<string>?> LoadLocalProfileIdsAsync()
    {
        try
        {
            List<ServerProfileDto> profiles = await _configManager.LoadServersAsync().ConfigureAwait(false);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ServerProfileDto profile in profiles)
            {
                if (!string.IsNullOrWhiteSpace(profile.Id))
                {
                    ids.Add(profile.Id);
                }
            }

            return ids;
        }
        catch (Exception ex)
        {
            FileLogger.Warn("Session snapshot could not load local profiles for identifier validation", ex);
            return null;
        }
    }

    private static bool NeedsLocalProfileLookup(SessionSnapshotEntry? entry)
    {
        return entry is not null
            && !string.IsNullOrWhiteSpace(entry.ServerId)
            && !IsStandardIdentifier(entry.ServerId)
            && !string.IsNullOrWhiteSpace(entry.ConnectionType)
            && !ConnectionTypeCatalog.IsToolConnectionType(entry.ConnectionType);
    }

    private static bool IsStandardIdentifier(string? serverId) =>
        Guid.TryParse(serverId, out _)
        || SharedSessionIds.SourceIdOf(serverId) is not null;

    private static bool IsValidEntry(SessionSnapshotEntry entry, HashSet<string>? localProfileIds)
    {
        if (entry is null)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(entry.ConnectionType))
        {
            return false;
        }

        if (ConnectionTypeCatalog.IsToolConnectionType(entry.ConnectionType))
        {
            return false;
        }

        // A local profile is usually identified by a GUID and a shared profile by a well-formed
        // identifier of the shared namespace. Non-GUID local profiles (for example imports) are
        // accepted only when their identifier matches a saved local profile.
        if (IsStandardIdentifier(entry.ServerId))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(entry.ServerId)
            && localProfileIds is not null
            && localProfileIds.Contains(entry.ServerId);
    }

    private static void TryDeleteTempFile(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }
}
