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

/// <summary>No exported line may make ssh refuse the whole file or change what another line means.</summary>
public sealed class SshConfigExporterReadableTests
{
    [Fact]
    public void ExportSingleHost_ApostrophesAreQuoted()
    {
        string block = SshConfigExporter.ExportSingleHost(new SshConfigHostEntry(
            "web", "10.0.0.1", User: "o'brien", IdentityFile: @"C:\Users\O'Brien\.ssh\id"));

        Assert.Contains("User \"o'brien\"", block, StringComparison.Ordinal);
        Assert.Contains(@"IdentityFile ""C:\Users\O'Brien\.ssh\id""", block, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"cut -d'\' -f2 /etc/list", false)]
    [InlineData("echo \"open", false)]
    [InlineData("echo 'a b' # it's fine", true)]
    [InlineData(@"echo \' done", true)]
    public void ExportInventory_ACommandSshCannotRead_IsLeftOutWithAWarning(string command, bool written)
    {
        var server = new ServerProfileDto
        {
            DisplayName = "web",
            ConnectionType = "SSH",
            RemoteServer = "10.0.0.1",
            SshStartupCommand = command
        };

        string exported = SshConfigExporter.ExportInventory([server], []);

        Assert.Equal(written, exported.Contains("RemoteCommand ", StringComparison.Ordinal));
        Assert.Equal(written, exported.Contains("RequestTTY yes", StringComparison.Ordinal));
        Assert.Equal(!written, exported.Contains("# WARNING: web", StringComparison.Ordinal));
    }

    [Fact]
    public void ExportInventory_NamesThatChangeTheMeaningOfProxyJump_AreRewrittenEverywhereAlike()
    {
        var gateway = new SshGatewayDto { Id = "g", Name = "ops@jump:22,[a]/b;c%d", Host = "10.0.0.9" };
        var server = new ServerProfileDto
        {
            DisplayName = "web",
            ConnectionType = "SSH",
            RemoteServer = "10.0.0.1",
            SshGatewayId = "g"
        };

        string exported = SshConfigExporter.ExportInventory([server], [gateway]);

        Assert.Contains("Host ops-jump-22-a-b-c-d", exported, StringComparison.Ordinal);
        Assert.Contains("ProxyJump ops-jump-22-a-b-c-d", exported, StringComparison.Ordinal);
    }
}
