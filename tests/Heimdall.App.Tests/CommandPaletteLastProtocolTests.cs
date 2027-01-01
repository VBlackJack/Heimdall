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

using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.CommandPalette;

namespace Heimdall.App.Tests;

/// <summary>The protocol last used for a typed host is proposed first.</summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    private const string RememberedHost = "10.0.0.9";

    [Fact]
    public async Task Palette_AfterATypedRdpConnection_ProposesRdpFirst()
    {
        using TestHarness harness = TestHarness.Create();
        CommandPaletteViewModel palette = harness.Main.CommandPalette;

        await ConnectTypedAsync(harness, "RDP");
        palette.SearchText = RememberedHost;

        Assert.Equal("RDP", palette.Results[0].ConnectionType);
    }

    [Fact]
    public async Task Palette_AfterDuplicatingAQuickConnectTab_ProposesItsProtocolFirst()
    {
        using TestHarness harness = TestHarness.Create();
        CommandPaletteViewModel palette = harness.Main.CommandPalette;

        await ConnectTypedAsync(harness, "SSH");
        SessionTabViewModel sshTab = Assert.Single(harness.Main.Connection.AllOpenSessions);
        await ConnectTypedAsync(harness, "RDP");
        int openTabs = harness.Main.Connection.AllOpenSessions.Count();

        harness.Main.Session.DuplicateSession(sshTab);
        await WaitUntilAsync(() => harness.Main.Connection.AllOpenSessions.Count() > openTabs);
        palette.SearchText = string.Empty;
        palette.SearchText = RememberedHost;

        Assert.Equal("SSH", palette.Results[0].ConnectionType);
    }

    // A launched external client is a successful connection that needs no host control.
    private static async Task ConnectTypedAsync(TestHarness harness, string protocol)
    {
        harness.GetHandler(protocol).Result.TrySetResult(new ConnectionResult(true, null, null));
        ServerItemViewModel typed = new()
        {
            Id = $"adhoc-{protocol.ToLowerInvariant()}-{RememberedHost}",
            DisplayName = RememberedHost,
            RemoteServer = RememberedHost,
            ConnectionType = protocol,
            IsTypedDestination = true
        };
        await harness.Main.CommandPalette.ConnectFromPaletteCommand.ExecuteAsync(typed);
    }
}
