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

using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Heimdall.Core.Configuration;
using Heimdall.Core.Utilities;

namespace Heimdall.Core.Tests;

/// <summary>
/// The store writes the reason of an entry by name, so the name of a reason is part of the file
/// format: renaming a value would leave every entry already on disk unreadable.
/// </summary>
[SupportedOSPlatform("windows")]
[Collection("FileLogger")]
public sealed class RecoveredEditReasonPersistedNameTests : IDisposable
{
    private const int HeaderLength = 9;
    private const int MetaLengthOffset = 5;

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-recovered-reason-tests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup of a temporary folder.
        }
    }

    [Fact]
    public void AnExternalSaveNotSentEntry_RoundTrips_AndItsMetadataNamesTheReasonExactly()
    {
        RecoveredEditStore store = new(_root);
        RecoveredEditRequest request = new(
            "text",
            DateTimeOffset.UtcNow,
            Guid.NewGuid(),
            RecoveredEditReason.ExternalSaveNotSent,
            "profile",
            "title",
            "host",
            "/srv/file.txt",
            "file.txt",
            RecoveredEditEncodingKind.Utf8,
            ReadOnlyMemory<byte>.Empty,
            DecodedWithFallback: false);

        Assert.True(store.TryWrite(request, out string id));

        RecoveredEditEntry entry = Assert.Single(store.List(DateTimeOffset.UtcNow));
        Assert.Equal(id, entry.Id);
        Assert.Equal(RecoveredEditReason.ExternalSaveNotSent, entry.Reason);
        string path = Assert.Single(Directory.GetFiles(ApplicationDataPathResolver.GetRecoveredEditsDirectory(_root)));
        byte[] file = File.ReadAllBytes(path);
        int metaLength = BitConverter.ToInt32(file, MetaLengthOffset);
        byte[] meta = file[HeaderLength..(HeaderLength + metaLength)];
        byte[] entropy = Encoding.UTF8.GetBytes(RecoveredEditStore.EntropyPurpose);
        string json = Encoding.UTF8.GetString(ProtectedData.Unprotect(meta, entropy, DataProtectionScope.CurrentUser));
        Assert.Contains("\"ExternalSaveNotSent\"", json, StringComparison.Ordinal);
    }
}
