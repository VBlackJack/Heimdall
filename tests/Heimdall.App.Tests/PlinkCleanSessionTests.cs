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
using FluentAssertions;
using Heimdall.App.Localization;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Ssh;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;
using Heimdall.Ssh.Plink;
using Microsoft.Win32;

namespace Heimdall.App.Tests;

/// <summary>
/// The clean PuTTY session a Plink tunnel loads: it copies nothing from "Default Settings", writes
/// the safe values, and a tunnel that cannot get one is refused before plink starts.
/// </summary>
public sealed class PlinkCleanSessionTests
{
    [Fact]
    public void TryCreate_NeverCopiesAnythingFromDefaultSettings()
    {
        InMemoryPuttySessionRegistry registry = new();
        registry.Seed(
            PlinkSizeSessionNaming.DefaultSettingsSessionName,
            new PuttyRegistryValue("ProxyHost", "proxy.example.test", RegistryValueKind.String),
            new PuttyRegistryValue("PortNumber", 2222, RegistryValueKind.DWord),
            new PuttyRegistryValue("HostName", "default.example.test", RegistryValueKind.String),
            new PuttyRegistryValue("LocalPortAcceptAll", 1, RegistryValueKind.DWord),
            new PuttyRegistryValue("AgentFwd", 1, RegistryValueKind.DWord));

        string? name = PlinkCleanSession.TryCreate(registry, _ => { });

        name.Should().NotBeNull();
        IReadOnlyList<PuttyRegistryValue> written = registry.ReadSession(name!)!;
        written.Select(v => v.Name).Should().NotContain(["ProxyHost", "PortNumber", "HostName"]);
        written.Single(v => v.Name == "LocalPortAcceptAll").Value.Should().Be(0);
        written.Single(v => v.Name == "AgentFwd").Value.Should().Be(0);
    }

    [Fact]
    public void TryCreate_WritesEveryDeclaredSafeValue_WithItsKind()
    {
        InMemoryPuttySessionRegistry registry = new();

        string? name = PlinkCleanSession.TryCreate(registry, _ => { });

        IReadOnlyList<PuttyRegistryValue> written = registry.ReadSession(name!)!;
        (string Name, object Value, RegistryValueKind Kind)[] expected =
        [
            ("LocalPortAcceptAll", 0, RegistryValueKind.DWord),
            ("RemotePortAcceptAll", 0, RegistryValueKind.DWord),
            ("AgentFwd", 0, RegistryValueKind.DWord),
            ("X11Forward", 0, RegistryValueKind.DWord),
            ("PortForwardings", string.Empty, RegistryValueKind.String),
            ("ProxyMethod", 0, RegistryValueKind.DWord),
            ("RemoteCommand", string.Empty, RegistryValueKind.String),
            ("LogType", 0, RegistryValueKind.DWord),
            ("ConnectionSharing", 0, RegistryValueKind.DWord),
            ("GssapiFwd", 0, RegistryValueKind.DWord),
            ("SshManualHostKeys", string.Empty, RegistryValueKind.String),
            ("AuthGSSAPIKEX", 0, RegistryValueKind.DWord)
        ];

        written.Should().HaveCount(expected.Length);
        foreach ((string valueName, object value, RegistryValueKind kind) in expected)
        {
            written.Should().ContainSingle(v => v.Name == valueName && v.Kind == kind && v.Value.Equals(value));
        }
    }

    [Fact]
    public void TryCreate_TurnsGssapiKeyExchangeOff_SoTheHostKeyPinIsNeverSkipped()
    {
        InMemoryPuttySessionRegistry registry = new();

        string? name = PlinkCleanSession.TryCreate(registry, _ => { });

        IReadOnlyList<PuttyRegistryValue> written = registry.ReadSession(name!)!;
        written.Should().ContainSingle(v => v.Name == "AuthGSSAPIKEX" && v.Kind == RegistryValueKind.DWord && v.Value.Equals(0));
        written.Should().NotContain(v => v.Name == "AuthGSSAPI");
    }

    [Fact]
    public void TryCreate_NameIsAHeimdallSession_SoTheJanitorAndImportSkipIt()
    {
        InMemoryPuttySessionRegistry registry = new();

        string? name = PlinkCleanSession.TryCreate(registry, _ => { });

        PlinkSizeSessionNaming.IsHeimdallSession(name!).Should().BeTrue();
    }

    [Fact]
    public void TryCreate_RegistryRefusesTheWrite_ReturnsNullAndRemovesTheHalfWrittenKey()
    {
        InMemoryPuttySessionRegistry registry = new() { WriteFailure = new UnauthorizedAccessException("denied") };
        List<string> warnings = [];

        string? name = PlinkCleanSession.TryCreate(registry, warnings.Add);

        name.Should().BeNull();
        warnings.Should().ContainSingle();
        registry.Deleted.Should().ContainSingle();
        registry.GetSessionNames().Should().BeEmpty();
    }

    [Fact]
    public async Task TunnelService_CleanSessionUnavailable_RefusesBeforePlinkStarts()
    {
        InMemoryPuttySessionRegistry registry = new() { WriteFailure = new UnauthorizedAccessException("denied") };
        LocalizationManager localizer = await CreateLocalizerAsync();
        using TunnelManager tunnelManager = new();
        TunnelService service = CreateService(tunnelManager, localizer, registry);
        string plinkPath = CreateBogusPlink();

        try
        {
            TunnelResult result = await EstablishAsync(service, plinkPath);

            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().Contain(localizer[SshLocalizationKeys.ErrorPlinkCleanSessionUnavailable]);
            registry.Written.Should().BeEmpty();
            tunnelManager.GetActiveTunnels().Should().BeEmpty();
        }
        finally
        {
            File.Delete(plinkPath);
        }
    }

    [Fact]
    public async Task TunnelService_InvalidInput_NeverTouchesTheRegistry()
    {
        InMemoryPuttySessionRegistry registry = new();
        LocalizationManager localizer = await CreateLocalizerAsync();
        using TunnelManager tunnelManager = new();
        TunnelService service = CreateService(tunnelManager, localizer, registry);
        string plinkPath = CreateBogusPlink();

        try
        {
            TunnelResult result = await EstablishAsync(service, plinkPath, "bad user\"name");

            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().Contain(localizer[TunnelMessageKeys.MessageKeyPlinkInvalidUsername]);
            registry.Written.Should().BeEmpty();
            registry.Deleted.Should().BeEmpty();
            registry.GetSessionNames().Should().BeEmpty();
        }
        finally
        {
            File.Delete(plinkPath);
        }
    }

    [Fact]
    public async Task TunnelService_PassphraseKey_NeverTouchesTheRegistry()
    {
        InMemoryPuttySessionRegistry registry = new();
        LocalizationManager localizer = await CreateLocalizerAsync();
        using TunnelManager tunnelManager = new();
        TunnelService service = CreateService(tunnelManager, localizer, registry);
        string plinkPath = CreateBogusPlink();
        string keyPath = Path.Combine(Path.GetTempPath(), $"heimdall-key-{Guid.NewGuid():N}.ppk");
        File.WriteAllText(keyPath, "not a key");

        try
        {
            TunnelResult result = await EstablishAsync(service, plinkPath, "user", keyPath, "passphrase");

            result.Success.Should().BeFalse();
            result.FailureCode.Should().Be(SshFailureCode.PassphraseRequired);
            registry.Written.Should().BeEmpty();
            registry.Deleted.Should().BeEmpty();
            registry.GetSessionNames().Should().BeEmpty();
        }
        finally
        {
            File.Delete(plinkPath);
            File.Delete(keyPath);
        }
    }

    [Fact]
    public void Delete_RegistryRefuses_WarnsWithTheCleanSessionWording()
    {
        InMemoryPuttySessionRegistry registry = new() { DeleteFailure = new UnauthorizedAccessException("denied") };
        List<string> warnings = [];

        PlinkCleanSession.Delete(registry, PlinkSizeSessionNaming.CreateName(), warnings.Add);

        warnings.Should().ContainSingle().Which.Should().Contain("clean session").And.NotContain("size session");
    }

    [Fact]
    public async Task TunnelService_StartFails_DeletesTheCleanSessionExactlyOnce()
    {
        InMemoryPuttySessionRegistry registry = new();
        LocalizationManager localizer = await CreateLocalizerAsync();
        using TunnelManager tunnelManager = new();
        TunnelService service = CreateService(tunnelManager, localizer, registry);
        string plinkPath = CreateBogusPlink();

        try
        {
            TunnelResult result = await EstablishAsync(service, plinkPath);

            // The stand-in is not an executable: the start fails, which is the point. The session
            // was written for it and removed once, whatever the outcome of the start.
            result.Success.Should().BeFalse();
            registry.Written.Should().ContainSingle();
            registry.Deleted.Should().Equal(registry.Written);
            registry.GetSessionNames().Should().BeEmpty();
        }
        finally
        {
            File.Delete(plinkPath);
        }
    }

    private static string CreateBogusPlink()
    {
        string path = Path.Combine(Path.GetTempPath(), $"heimdall-not-plink-{Guid.NewGuid():N}.exe");
        File.WriteAllText(path, "not an executable");
        return path;
    }

    private static TunnelService CreateService(
        TunnelManager tunnelManager,
        LocalizationManager localizer,
        IPuttySessionRegistry registry) =>
        new(
            tunnelManager,
            new HostKeyStore(),
            new HostKeyTrustService(new HostKeyStore()),
            new ConnectionStateMachine(),
            localizer,
            new AcceptingVerifier(),
            new PresentingProbe(),
            puttySessionRegistry: registry);

    private static Task<TunnelResult> EstablishAsync(
        TunnelService service,
        string plinkPath,
        string username = "user",
        string? keyPath = null,
        string? keyPassphrase = null) =>
        service.EstablishPlinkTunnelAsync(
            "server-1",
            new SshConnectionParams
            {
                Host = "gateway.local",
                Port = 22,
                Username = username,
                KeyPath = keyPath,
                KeyPassphrase = keyPassphrase
            },
            "10.0.0.5",
            3389,
            50123,
            new AppSettings { PlinkPath = plinkPath, HostKeyProbeTimeoutMs = 1000 },
            "gw-key",
            CancellationToken.None,
            gatewayRoute: "Paris datacentre");

    private static async Task<LocalizationManager> CreateLocalizerAsync()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(FindLocalesPath(), "en").ConfigureAwait(false);
        return localizer;
    }

    private static string FindLocalesPath()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "locales");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("Cannot find locales directory.");
    }

    private sealed class PresentingProbe : IPlinkHostKeyProbe
    {
        public Task<PlinkHostKeyPresentation?> ProbeAsync(
            string plinkPath,
            string host,
            int port,
            string? username,
            int timeoutMs,
            CancellationToken ct) =>
            Task.FromResult<PlinkHostKeyPresentation?>(new PlinkHostKeyPresentation("ssh-ed25519", "SHA256:presented"));
    }

    private sealed class AcceptingVerifier : IHostKeyVerifier
    {
        public Task<HostKeyDecision> VerifyAsync(
            string host,
            int port,
            string algorithm,
            string presentedFingerprint,
            string? storedFingerprint,
            CancellationToken ct = default) =>
            Task.FromResult(HostKeyDecision.Accept);
    }
}
