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

using static Heimdall.Sftp.Tests.SftpDeleteScopeStaleKindTests;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// An upload scope reads a folder once for the checks made before the uploads of a batch. Each
/// upload here stops at the staging file, which the scripted session does not open, so only those
/// early checks list the folder.
/// </summary>
public sealed class SftpUploadScopeTests
{
    private const uint FileMode = 0x81A4; // 100644

    [Fact]
    public async Task ReplacingSeveralFilesOfOneFolder_ChecksThemFromOneListing()
    {
        using var server = new ScriptedSftp(("a", FileMode), ("b", FileMode), ("c", FileMode));
        using SftpBrowser browser = Connected(server, new RecordingRunner());
        IRemoteUploadScope scope = browser.OpenUploadScope();
        string local = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        await File.WriteAllTextAsync(local, "payload");

        try
        {
            foreach (string name in new[] { "a", "b", "c" })
            {
                await Assert.ThrowsAnyAsync<Exception>(
                    () => scope.UploadFileAsync(local, $"/srv/{name}", overwrite: true));
            }

            Assert.Equal(1, server.ListingCount);

            // An upload made outside the batch answers from the folder, not from the batch.
            await Assert.ThrowsAnyAsync<Exception>(
                () => browser.UploadFileAsync(local, "/srv/a", overwrite: true));
            Assert.Equal(2, server.ListingCount);
        }
        finally
        {
            File.Delete(local);
        }
    }
}
