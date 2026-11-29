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
using Heimdall.App.Services.Import;
using Heimdall.Core.Configuration;
using Heimdall.Core.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// A gateway sits at one place in a chain: it is reused only when the parent it hangs below is the
/// parent the candidate's chain expects.
/// </summary>
public sealed class OpenSshConfigImporterGatewayParentTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(
        Path.GetTempPath(),
        "heimdall-l6-gateway-parent-tests",
        Guid.NewGuid().ToString("N"));

    private ConfigManager? _configManager;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_rootPath, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    [Fact]
    public async Task ImportSelectedAsync_SameHostBelowADifferentParent_InOneBatch_IsAnotherGateway()
    {
        var (configManager, importer) = await CreateAsync();

        await importer.ImportSelectedAsync(
        [
            Candidate("y", Hop("b.example.com")),
            Candidate("x", Hop("a.example.com"), Hop("b.example.com"))
        ]);

        var gateways = (await configManager.LoadSettingsAsync()).SshGateways;
        var servers = await configManager.LoadServersAsync();
        var gatewayA = Assert.Single(gateways, g => g.Host == "a.example.com");
        var yGateway = Assert.Single(gateways, g => g.Id == servers.Single(s => s.DisplayName == "y").SshGatewayId);
        var xGateway = Assert.Single(gateways, g => g.Id == servers.Single(s => s.DisplayName == "x").SshGatewayId);
        Assert.Equal(3, gateways.Count);
        Assert.NotEqual(yGateway.Id, xGateway.Id);
        Assert.Null(yGateway.ParentGatewayId);
        Assert.Equal(gatewayA.Id, xGateway.ParentGatewayId);
    }

    [Fact]
    public async Task ImportSelectedAsync_SameChainTwice_InOneBatch_StillSharesItsGateways()
    {
        var (configManager, importer) = await CreateAsync();

        await importer.ImportSelectedAsync(
        [
            Candidate("x1", Hop("a.example.com"), Hop("b.example.com")),
            Candidate("x2", Hop("a.example.com"), Hop("b.example.com"))
        ]);

        Assert.Equal(2, (await configManager.LoadSettingsAsync()).SshGateways.Count);
    }

    [Fact]
    public async Task ComputeStatuses_ExistingGatewayBelowAnotherParent_IsNotReusedAndIsLeftUntouched()
    {
        var (configManager, importer) = await CreateAsync();
        await SeedGatewaysAsync(
            configManager,
            Gateway("gw-p", "p.example.com"),
            Gateway("gw-b", "b.example.com", parentId: "gw-p"));

        var assessments = await importer.ComputeStatusesAsync([Candidate("y", Hop("b.example.com"))]);
        var step = Assert.Single(Assert.Single(assessments).GatewayPreviewSteps);
        await importer.ImportSelectedAsync([assessments[0].Candidate]);

        var gateways = (await configManager.LoadSettingsAsync()).SshGateways;
        var server = Assert.Single(await configManager.LoadServersAsync());
        Assert.Null(step.ReusedGatewayName);
        Assert.Equal(3, gateways.Count);
        Assert.NotEqual("gw-b", server.SshGatewayId);
        Assert.Equal("gw-p", gateways.Single(g => g.Id == "gw-b").ParentGatewayId);
        Assert.Null(gateways.Single(g => g.Id == server.SshGatewayId).ParentGatewayId);
    }

    [Fact]
    public async Task ImportSelectedAsync_ExistingChain_IsReusedEntirelyAndCreatesNothing()
    {
        var (configManager, importer) = await CreateAsync();
        await SeedGatewaysAsync(
            configManager,
            Gateway("gw-a", "a.example.com"),
            Gateway("gw-b", "b.example.com", parentId: "gw-a"));

        var assessments = await importer.ComputeStatusesAsync(
            [Candidate("x", Hop("a.example.com"), Hop("b.example.com"))]);
        await importer.ImportSelectedAsync([assessments[0].Candidate]);

        var steps = Assert.Single(assessments).GatewayPreviewSteps;
        Assert.Equal(["gw-a name", "gw-b name"], steps.Select(s => s.ReusedGatewayName ?? "(none)").ToArray());
        Assert.Equal(2, (await configManager.LoadSettingsAsync()).SshGateways.Count);
        Assert.Equal("gw-b", Assert.Single(await configManager.LoadServersAsync()).SshGatewayId);
    }

    [Fact]
    public async Task ImportSelectedAsync_ParentIdsAreComparedWithoutRegardToCase()
    {
        var (configManager, importer) = await CreateAsync();
        await SeedGatewaysAsync(
            configManager,
            Gateway("gw-a", "a.example.com"),
            Gateway("gw-b", "b.example.com", parentId: "GW-A"));

        var assessments = await importer.ComputeStatusesAsync(
            [Candidate("x", Hop("a.example.com"), Hop("b.example.com"))]);
        await importer.ImportSelectedAsync([assessments[0].Candidate]);

        Assert.Equal(["gw-a name", "gw-b name"], Assert.Single(assessments).GatewayPreviewSteps.Select(s => s.ReusedGatewayName ?? "(none)").ToArray());
        Assert.Equal(2, (await configManager.LoadSettingsAsync()).SshGateways.Count);
    }

    private async Task<(ConfigManager ConfigManager, OpenSshConfigImporter Importer)> CreateAsync()
    {
        _configManager = new ConfigManager(_rootPath);
        await _configManager.InitializeAsync();
        return (_configManager, new OpenSshConfigImporter(_configManager));
    }

    private static async Task SeedGatewaysAsync(ConfigManager configManager, params SshGatewayDto[] gateways)
    {
        var settings = await configManager.LoadSettingsAsync();
        settings.SshGateways.AddRange(gateways);
        await configManager.SaveSettingsAsync(settings);
    }

    private static SshGatewayDto Gateway(string id, string host, string? parentId = null)
    {
        return new SshGatewayDto
        {
            Id = id,
            Name = $"{id} name",
            Host = host,
            Port = 22,
            User = "ops",
            ParentGatewayId = parentId
        };
    }

    private static OpenSshImportCandidate Candidate(string alias, params OpenSshProxyJumpHop[] chain)
    {
        return new OpenSshImportCandidate
        {
            Alias = alias,
            HostName = $"{alias}.example.com",
            SourceLineNumber = 1,
            ProxyJumpChain = chain
        };
    }

    private static OpenSshProxyJumpHop Hop(string hostName)
    {
        return new OpenSshProxyJumpHop
        {
            Host = hostName,
            HostName = hostName,
            Port = 22,
            User = "ops",
            SourceLineNumber = 1
        };
    }
}
