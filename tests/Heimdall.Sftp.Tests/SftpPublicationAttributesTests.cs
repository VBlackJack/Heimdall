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

using Heimdall.Sftp;

namespace Heimdall.Sftp.Tests;

public sealed class SftpPublicationAttributesTests
{
    private const string Target = "/srv/app/config.txt";

    // The staging mode is owner read/write, so a 0600 destination matches it exactly. That is the
    // case the previous shape got wrong: no write was emitted at all.
    private const uint StagingAndTargetMode = 0x180;

    [Fact]
    public void Replacement_SkipsTheWrite_WhenTheModeAlreadyMatches()
    {
        List<uint> writes = [];

        SftpBrowser.ApplyPublicationAttributesBeforeCommit(
            Target,
            new SftpModePreservation.SftpPublicationAttributes(StagingAndTargetMode),
            tempPermissions: StagingAndTargetMode,
            applyMode: writes.Add);

        // Nothing but the mode is ever published, so an equal mode needs no write at all. The
        // previous shape wrote unconditionally because the old timestamps had to ride along; with
        // no timestamp to carry there is no reason to touch the staged file, and the server's own
        // write time stands.
        Assert.Empty(writes);
    }

    [Fact]
    public void Replacement_WritesTheModeExactlyOnce_WhenTheModeDiffers()
    {
        List<uint> writes = [];

        SftpBrowser.ApplyPublicationAttributesBeforeCommit(
            Target,
            new SftpModePreservation.SftpPublicationAttributes(0x1ED),
            tempPermissions: StagingAndTargetMode,
            applyMode: writes.Add);

        Assert.Equal(0x1EDu, Assert.Single(writes));
    }

    [Fact]
    public void Replacement_AFailedModeWrite_RefusesTheCommit()
    {
        // A wider destination mode than the private staging mode: failing to apply it must refuse
        // the commit rather than publish the file under the wrong permissions.
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            SftpBrowser.ApplyPublicationAttributesBeforeCommit(
                Target,
                new SftpModePreservation.SftpPublicationAttributes(0x1ED),
                tempPermissions: StagingAndTargetMode,
                applyMode: _ => throw new IOException("chmod refused")));

        Assert.Contains("commit refused", exception.Message, StringComparison.Ordinal);
        Assert.IsType<IOException>(exception.InnerException);
    }

    [Fact]
    public void Creation_KeepsTheExistingModePolicy()
    {
        List<uint> writes = [];

        SftpBrowser.ApplyPublicationAttributesBeforeCommit(
            Target,
            new SftpModePreservation.SftpPublicationAttributes(0x1A4),
            tempPermissions: StagingAndTargetMode,
            applyMode: writes.Add);

        Assert.Equal(0x1A4u, Assert.Single(writes));
    }

    [Fact]
    public void Creation_SkipsTheWriteWhenTheModeAlreadyMatches()
    {
        List<uint> writes = [];

        SftpBrowser.ApplyPublicationAttributesBeforeCommit(
            Target,
            new SftpModePreservation.SftpPublicationAttributes(StagingAndTargetMode),
            tempPermissions: StagingAndTargetMode,
            applyMode: writes.Add);

        Assert.Empty(writes);
    }
}
