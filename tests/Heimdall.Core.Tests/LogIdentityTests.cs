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

using Heimdall.Core.Configuration;
using Heimdall.Core.Logging;

namespace Heimdall.Core.Tests;

/// <summary>
/// The one way a log line names a connection: the short id of its profile and gateway, never a
/// display name or a host (P2-2 SSH, RDP-2).
/// </summary>
public sealed class LogIdentityTests
{
    [Fact]
    public void AGuidProfileId_IsWrittenAsItsFirstEightHexDigits()
    {
        Assert.Equal("profile=3f9a1b2c", LogIdentity.Profile("3F9A1B2C-1111-4222-8333-444455556666"));
        Assert.Equal("profile=3f9a1b2c", LogIdentity.Profile("3f9a1b2c111142228333444455556666"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("adhoc-rdp-prod.example")]
    public void NoProfileOrAQuickConnectId_IsWrittenAsQuickConnect(string? profileId)
    {
        // A quick-connect id is built from the typed host, so even its hash is not written.
        Assert.Equal(LogIdentity.QuickConnect, LogIdentity.Profile(profileId));
    }

    [Fact]
    public void ANonGuidId_IsHashed_SoItsTextNeverReachesTheLog()
    {
        const string importedId = "customer-acme-prod-db01";

        string tag = LogIdentity.Profile(importedId);

        Assert.DoesNotContain("acme", tag, StringComparison.OrdinalIgnoreCase);
        Assert.Matches("^profile=#[0-9a-f]{8}$", tag);
        Assert.Equal(tag, LogIdentity.Profile(importedId));
        Assert.NotEqual(tag, LogIdentity.Profile(importedId + "2"));
    }

    [Fact]
    public void ASessionKey_IsWrittenAsItsProfileAndItsDiscriminator()
    {
        const string guid = "3F9A1B2C-1111-4222-8333-444455556666";

        string tag = LogIdentity.Session(guid + "_0a1b2c3d");

        Assert.Equal(LogIdentity.Profile(guid) + " session=0a1b2c3d", tag);
        Assert.Equal(LogIdentity.Profile(guid), LogIdentity.Session(guid));
    }

    [Fact]
    public void AnImportedIdThatLooksLikeAMintedKey_IsNeverDecoded()
    {
        // "prod_20260131" is an id an import kept: eight hex digits after an underscore, as a minted
        // key has, and no profile named "prod" behind it.
        string tag = LogIdentity.Session("prod_20260131");

        Assert.DoesNotContain("prod", tag, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("20260131", tag, StringComparison.Ordinal);
        Assert.Matches("^session=#[0-9a-f]{8}$", tag);
        Assert.Equal(LogIdentity.Profile("prod_20260131"), LogIdentity.Profile("prod_20260131"));
        Assert.DoesNotContain("20260131", LogIdentity.Profile("prod_20260131"), StringComparison.Ordinal);
    }

    [Fact]
    public void ACompanionSftpKey_ReadsAsItsSshTabFollowedByItsOwnToken()
    {
        const string sshKey = "3F9A1B2C-1111-4222-8333-444455556666_0a1b2c3d";
        const string token = "00112233445566778899aabbccddeeff";

        string sftp = LogIdentity.Session($"sftp-{sshKey}-{token}");

        Assert.Equal(LogIdentity.Session(sshKey) + " sftp=00112233", sftp);
        Assert.StartsWith("profile=3f9a1b2c session=0a1b2c3d", sftp, StringComparison.Ordinal);
    }

    [Fact]
    public void ACompanionSftpKeyOfAnImportedId_NeverCarriesTheId()
    {
        string sftp = LogIdentity.Session("sftp-prod_20260131_0a1b2c3d-00112233445566778899aabbccddeeff");

        Assert.DoesNotContain("prod", sftp, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(" sftp=00112233", sftp, StringComparison.Ordinal);
    }

    [Fact]
    public void AScopeAndAnIdentifier_AreWrittenByAShortFormOrAsNone()
    {
        Assert.Equal("scope=3f9a1b2c", LogIdentity.Scope("3f9a1b2c-1111-4222-8333-444455556666"));
        Assert.Equal(LogIdentity.NoScope, LogIdentity.Scope(" "));
        Assert.DoesNotContain("acme", LogIdentity.Identifier("acme-prod"), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(LogIdentity.NoId, LogIdentity.Identifier(null));
    }

    [Fact]
    public void TheReminTextsNeverCarryTheImportedId()
    {
        const string imported = "adhoc-rdp-customer.example";

        Assert.DoesNotContain("customer", AdHocProfileIds.DescribeRemint(imported), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("customer", SharedSessionIds.DescribeRemint("shared:customer"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(LogIdentity.NoId, AdHocProfileIds.DescribeRemint(null), StringComparison.Ordinal);
    }

    [Fact]
    public void AToolTab_IsNeitherAProfileNorAQuickConnect()
    {
        Assert.Equal(LogIdentity.ToolTab, LogIdentity.Session("tool-ping-0123456789abcdef0123456789abcdef"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ABlankSessionKey_IsNotAQuickConnect(string? key)
    {
        Assert.Equal(LogIdentity.NoSession, LogIdentity.Session(key));
        Assert.NotEqual(LogIdentity.QuickConnect, LogIdentity.Session(key));
    }

    [Fact]
    public void AQuickConnectSessionKey_NeverCarriesItsHost()
    {
        string tag = LogIdentity.Session("adhoc-rdp-prod.example_0a1b2c3d");

        Assert.DoesNotContain("example", tag, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(LogIdentity.QuickConnect, tag, StringComparison.Ordinal);
    }

    [Fact]
    public void AScheduledTask_IsWrittenByItsShortId_AndNamesAProfileOnlyWhenItHasOne()
    {
        const string taskId = "9b8c7d6e5f4a43b2a1908f7e6d5c4b3a";

        Assert.Equal("task=9b8c7d6e", LogIdentity.ScheduledTask(taskId));
        Assert.Equal("task=9b8c7d6e", LogIdentity.ScheduledTask(taskId, ""));
        Assert.Equal(
            "task=9b8c7d6e profile=3f9a1b2c",
            LogIdentity.ScheduledTask(taskId, "3f9a1b2c-1111-4222-8333-444455556666"));
        Assert.Equal(LogIdentity.NoTask, LogIdentity.ScheduledTask(null));
    }

    [Fact]
    public void ASourceAndAMacro_AreWrittenByAShortFormThatNeverThrows()
    {
        Assert.Equal(LogIdentity.Source("acmeprod"), LogIdentity.Source("acmeprod"));
        Assert.DoesNotContain("acme", LogIdentity.Source("acmeprod"), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(LogIdentity.NoSource, LogIdentity.Source(null));
        Assert.Equal("macro=3f9a1b2c", LogIdentity.Macro("3f9a1b2c-1111-4222-8333-444455556666"));
        Assert.Equal(LogIdentity.NoMacro, LogIdentity.Macro(" "));
    }

    [Fact]
    public void AGateway_IsWrittenByItsShortId_OrAsNoGateway()
    {
        Assert.Equal("gateway=0a1b2c3d", LogIdentity.Gateway("0a1b2c3d-0000-4000-8000-000000000000"));
        Assert.Equal(LogIdentity.NoGateway, LogIdentity.Gateway(null));
        Assert.Equal(LogIdentity.NoGateway, LogIdentity.Gateway(" "));
    }
}
