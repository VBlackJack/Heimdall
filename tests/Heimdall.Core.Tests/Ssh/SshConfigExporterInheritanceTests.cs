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
using Heimdall.Core.Ssh;

namespace Heimdall.Core.Tests.Ssh;

/// <summary>The exported host connects the way Heimdall connects: folder defaults included.</summary>
public sealed class SshConfigExporterInheritanceTests
{
    private static readonly SshGatewayDto Bastion = new() { Id = "gw", Name = "bastion", Host = "bastion.test", User = "ops" };

    private static readonly IReadOnlyDictionary<string, GroupDefaultsDto> Folder =
        new Dictionary<string, GroupDefaultsDto>
        {
            ["prod"] = new()
            {
                SshGatewayId = "gw",
                SshUsername = "deploy",
                SshKeyPath = @"C:\keys\folder",
                SshPort = 2200
            }
        };

    [Fact]
    public void ExportInventory_AppliesEveryFieldTheFolderSupplies()
    {
        ServerProfileDto server = Server();

        string block = HostBlock(Export(server), "web");

        Assert.Contains("ProxyJump bastion", block, StringComparison.Ordinal);
        Assert.Contains("User deploy", block, StringComparison.Ordinal);
        Assert.Contains(@"IdentityFile C:\keys\folder", block, StringComparison.Ordinal);
        Assert.Contains("Port 2200", block, StringComparison.Ordinal);

        // The export works on a copy: nothing inherited is written back into the profile.
        Assert.Null(server.SshGatewayId);
        Assert.Null(server.SshUsername);
        Assert.Null(server.SshKeyPath);
        Assert.False(server.HasSshPortField);
    }

    [Fact]
    public void ExportInventory_TheProfilesOwnValuesWin()
    {
        ServerProfileDto server = Server();
        server.SshUsername = "own";
        server.SshKeyPath = @"C:\keys\own";
        server.SshPort = 2022;
        server.SshGatewayId = "other";

        string block = HostBlock(
            Export(server, Bastion, new SshGatewayDto { Id = "other", Name = "other", Host = "other.test" }),
            "web");

        Assert.Contains("ProxyJump other", block, StringComparison.Ordinal);
        Assert.Contains("User own", block, StringComparison.Ordinal);
        Assert.Contains(@"IdentityFile C:\keys\own", block, StringComparison.Ordinal);
        Assert.Contains("Port 2022", block, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportInventory_ADirectConnectionIgnoresTheFolderGateway()
    {
        ServerProfileDto server = Server();
        server.UseDirectConnection = true;

        string exported = Export(server);

        Assert.DoesNotContain("ProxyJump", HostBlock(exported, "web"), StringComparison.Ordinal);
        Assert.DoesNotContain("# WARNING", exported, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportInventory_AGatewayThatNoLongerExistsIsWarnedAboveTheHost()
    {
        ServerProfileDto server = Server();
        server.SshGatewayId = "deleted";

        string exported = Export(server);

        Assert.Contains($"# WARNING: web: ", exported, StringComparison.Ordinal);
        Assert.True(exported.IndexOf("# WARNING", StringComparison.Ordinal) < exported.IndexOf("Host web", StringComparison.Ordinal));
        Assert.DoesNotContain("ProxyJump", HostBlock(exported, "web"), StringComparison.Ordinal);
    }

    [Fact]
    public void ExportInventory_AnOutboundProxyIsWarned()
    {
        ServerProfileDto server = Server();
        server.Group = null!;
        server.SshProxyType = SshProxyType.Socks5;
        server.SshProxyHost = "proxy.test";
        var proxied = new SshGatewayDto { Id = "p", Name = "edge", Host = "edge.test", SshProxyType = SshProxyType.Http };

        string exported = Export(server, proxied);

        Assert.Contains("# WARNING: web: ", exported, StringComparison.Ordinal);
        Assert.Contains("# WARNING: edge: ", exported, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportInventory_AGatewayWhoseParentIsGoneIsWarned()
    {
        var orphan = new SshGatewayDto { Id = "o", Name = "orphan", Host = "orphan.test", ParentGatewayId = "deleted" };

        string exported = Export(Server(), Bastion, orphan);

        Assert.Contains("# WARNING: orphan: ", exported, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportInventory_ANameCannotAddALineToAWarning()
    {
        ServerProfileDto server = Server();
        server.DisplayName = "web\r\nProxyCommand calc";
        server.SshGatewayId = "deleted";

        string exported = SshConfigExporter.ExportInventory(
            [server],
            [],
            60,
            Folder,
            new SshConfigExportWarnings("{0}\r\nProxyCommand calc", "{0}"));

        Assert.DoesNotContain(
            exported.Split('\n'),
            line => line.TrimStart().StartsWith("ProxyCommand", StringComparison.Ordinal));
    }

    private static ServerProfileDto Server() => new()
    {
        Id = "s",
        DisplayName = "web",
        ConnectionType = "SSH",
        RemoteServer = "web.test",
        Group = "prod/linux"
    };

    private static string Export(ServerProfileDto server, params SshGatewayDto[] gateways)
        => SshConfigExporter.ExportInventory([server], gateways.Length == 0 ? [Bastion] : gateways, 60, Folder);

    private static string HostBlock(string exported, string alias)
    {
        int start = exported.IndexOf($"Host {alias}", StringComparison.Ordinal);
        Assert.True(start >= 0);
        return exported[start..];
    }

    [Theory]
    [InlineData("SECRET_A=two words\\")]
    [InlineData("SECRET_A=it's\\")]
    [InlineData("SECRET_A=say \"hi\"")]
    [InlineData("SECRET_A=line\nbreak")]
    public void ExportInventory_AVariableThatCannotBeWritten_IsSkippedAndNamedWithoutItsValue(string variable)
    {
        ServerProfileDto server = Server();
        server.SshEnvironmentVariables = [variable, "KEPT=1"];

        string exported = Export(server);

        Assert.Contains("SetEnv KEPT=1", exported, StringComparison.Ordinal);
        Assert.DoesNotContain("SetEnv \"SECRET_A", exported, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET_A=", exported, StringComparison.Ordinal);
        string warning = Assert.Single(
            exported.Split('\n'), line => line.StartsWith("# WARNING", StringComparison.Ordinal));
        Assert.Equal("# WARNING: web: SECRET_A", warning.TrimEnd());
    }

    [Fact]
    public void ExportInventory_AnUnquotedTrailingBackslash_IsKept()
    {
        ServerProfileDto server = Server();
        server.SshEnvironmentVariables = [@"A=C:\dir\"];

        Assert.Contains(@"SetEnv A=C:\dir\", Export(server), StringComparison.Ordinal);
    }
}
