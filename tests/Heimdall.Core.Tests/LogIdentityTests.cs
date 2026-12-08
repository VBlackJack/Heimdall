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
    public void AGateway_IsWrittenByItsShortId_OrAsNoGateway()
    {
        Assert.Equal("gateway=0a1b2c3d", LogIdentity.Gateway("0a1b2c3d-0000-4000-8000-000000000000"));
        Assert.Equal(LogIdentity.NoGateway, LogIdentity.Gateway(null));
        Assert.Equal(LogIdentity.NoGateway, LogIdentity.Gateway(" "));
    }
}
