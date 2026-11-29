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
using Heimdall.Core.Configuration;
using Microsoft.Extensions.Time.Testing;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins that removing a trusted host key also clears the gateway fingerprint that would seed
/// it back at the next load, and that a gateway edit never writes a stale fingerprint back.
/// </summary>
public sealed class GatewayHostKeyFingerprintClearTests
{
    private const string Fp = "SHA256:gatewayKey";

    private static SshGatewayDto Gateway(string id, string host, int port, string? fingerprint)
        => new() { Id = id, Name = id, Host = host, Port = port, HostKeyFingerprint = fingerprint };

    private static async Task<InMemoryConfigManager> ConfigWithAsync(params SshGatewayDto[] gateways)
    {
        InMemoryConfigManager config = new();
        await config.MergeSettingAsync(settings => settings.SshGateways = [.. gateways]);
        return config;
    }

    // The in-memory manager's loaded copy leaves the gateways out, so read them through a merge.
    private static async Task<List<SshGatewayDto>> GatewaysAsync(InMemoryConfigManager config)
    {
        List<SshGatewayDto> gateways = [];
        await config.MergeSettingAsync(settings => gateways = [.. settings.SshGateways]);
        return gateways;
    }

    [Fact]
    public async Task ClearGatewayFingerprints_ClearsEveryGatewayOfThatHostAndPortOnly()
    {
        InMemoryConfigManager config = await ConfigWithAsync(
            Gateway("a", "jump.example.com", 22, Fp),
            Gateway("b", "JUMP.example.com", 22, "SHA256:differentKey"),
            Gateway("c", "jump.example.com", 2222, Fp),
            Gateway("d", "other.example.com", 22, Fp));
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, TimeSpan.FromMilliseconds(250));

        coalescer.ClearGatewayFingerprints("jump.example.com:22");
        await coalescer.FlushAsync();

        List<SshGatewayDto> gateways = await GatewaysAsync(config);
        Assert.Null(gateways.Single(g => g.Id == "a").HostKeyFingerprint);
        Assert.Null(gateways.Single(g => g.Id == "b").HostKeyFingerprint);
        Assert.Equal(Fp, gateways.Single(g => g.Id == "c").HostKeyFingerprint);
        Assert.Equal(Fp, gateways.Single(g => g.Id == "d").HostKeyFingerprint);
    }

    [Fact]
    public async Task ClearGatewayFingerprints_AGatewayWithoutAHost_DoesNotStopTheOthersFromBeingCleared()
    {
        InMemoryConfigManager config = await ConfigWithAsync(
            Gateway("broken", null!, 22, Fp),
            Gateway("a", "jump.example.com", 22, Fp));
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, TimeSpan.FromMilliseconds(250));

        coalescer.ClearGatewayFingerprints("jump.example.com:22");
        await coalescer.FlushAsync();

        List<SshGatewayDto> gateways = await GatewaysAsync(config);
        Assert.Null(gateways.Single(g => g.Id == "a").HostKeyFingerprint);
        Assert.Equal(Fp, gateways.Single(g => g.Id == "broken").HostKeyFingerprint);
    }

    [Fact]
    public async Task ClearGatewayFingerprints_IsWrittenWithTheQuietWindowBatch()
    {
        InMemoryConfigManager config = await ConfigWithAsync(Gateway("a", "jump.example.com", 22, Fp));
        FakeTimeProvider clock = new();
        using HostKeyPersistenceCoalescer coalescer = new(config, clock, TimeSpan.FromMilliseconds(250));

        coalescer.ClearGatewayFingerprints("jump.example.com:22");
        Assert.Equal(Fp, (await GatewaysAsync(config))[0].HostKeyFingerprint);

        clock.Advance(TimeSpan.FromMilliseconds(250));
        await coalescer.LastFlush;

        Assert.Null((await GatewaysAsync(config))[0].HostKeyFingerprint);
    }

    [Fact]
    public void ReconcileGateways_AnEditedGateway_KeepsThePersistedFingerprint()
    {
        SshGatewayDto stored = Gateway("a", "jump.example.com", 22, null);
        SshGatewayDto edited = Gateway("a", "jump.example.com", 22, Fp);

        List<SshGatewayDto> reconciled = SettingsViewModel.ReconcileGateways(
            [stored],
            [edited],
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a" },
            new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        Assert.Null(Assert.Single(reconciled).HostKeyFingerprint);
    }

    [Fact]
    public void GatewayEditCommit_Apply_KeepsThePersistedFingerprint()
    {
        AppSettings settings = new() { SshGateways = [Gateway("a", "jump.example.com", 22, null)] };

        bool applied = GatewayEditCommit.Apply(settings, "a", Gateway("a", "jump.example.com", 22, Fp));

        Assert.True(applied);
        Assert.Null(Assert.Single(settings.SshGateways).HostKeyFingerprint);
    }
}
