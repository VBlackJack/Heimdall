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

using FluentAssertions;
using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.Ssh.Plink;
using Microsoft.Win32;

namespace Heimdall.App.Tests;

/// <summary>
/// The interactive Plink loads a clean session: PuTTY's "Default Settings" never reaches it, the
/// safe values and the size are written, and the profile flags still win on the command line.
/// </summary>
public sealed class PlinkSizeSessionCleanTests
{
    [Fact]
    public void TryCreate_HostileDefaultSettings_NeverReachTheSession()
    {
        InMemoryPuttySessionRegistry registry = new();
        registry.Seed(
            PlinkSizeSessionNaming.DefaultSettingsSessionName,
            new PuttyRegistryValue("LocalPortAcceptAll", 1, RegistryValueKind.DWord),
            new PuttyRegistryValue("RemotePortAcceptAll", 1, RegistryValueKind.DWord),
            new PuttyRegistryValue("AgentFwd", 1, RegistryValueKind.DWord),
            new PuttyRegistryValue("X11Forward", 1, RegistryValueKind.DWord),
            new PuttyRegistryValue("PortForwardings", "L8080=db.example.test:5432", RegistryValueKind.String),
            new PuttyRegistryValue("ProxyMethod", 3, RegistryValueKind.DWord),
            new PuttyRegistryValue("RemoteCommand", "id", RegistryValueKind.String),
            new PuttyRegistryValue("Compression", 1, RegistryValueKind.DWord),
            new PuttyRegistryValue("ProxyHost", "proxy.example.test", RegistryValueKind.String),
            new PuttyRegistryValue("HostName", "default.example.test", RegistryValueKind.String));

        string? name = PlinkSizeSession.TryCreate(registry, 120, 30, _ => { });

        IReadOnlyList<PuttyRegistryValue> written = registry.ReadSession(name!)!;
        written.Single(v => v.Name == "LocalPortAcceptAll").Value.Should().Be(0);
        written.Single(v => v.Name == "RemotePortAcceptAll").Value.Should().Be(0);
        written.Single(v => v.Name == "AgentFwd").Value.Should().Be(0);
        written.Single(v => v.Name == "X11Forward").Value.Should().Be(0);
        written.Single(v => v.Name == "PortForwardings").Value.Should().Be(string.Empty);
        written.Single(v => v.Name == "ProxyMethod").Value.Should().Be(0);
        written.Single(v => v.Name == "RemoteCommand").Value.Should().Be(string.Empty);
        written.Select(v => v.Name).Should().NotContain(["Compression", "ProxyHost", "HostName"]);
    }

    [Fact]
    public void TryCreate_WritesTheRequestedSize_AsDwords()
    {
        InMemoryPuttySessionRegistry registry = new();

        string? name = PlinkSizeSession.TryCreate(registry, 120, 30, _ => { });

        IReadOnlyList<PuttyRegistryValue> written = registry.ReadSession(name!)!;
        written.Single(v => v.Name == "TermWidth").Should().Be(new PuttyRegistryValue("TermWidth", 120, RegistryValueKind.DWord));
        written.Single(v => v.Name == "TermHeight").Should().Be(new PuttyRegistryValue("TermHeight", 30, RegistryValueKind.DWord));
    }

    [Fact]
    public void BuildPipeModeArguments_WithTheLoadedSession_KeepsTheProfileFlagsAuthoritative()
    {
        string args = SshHandler.BuildPipeModeArguments(
            null, true, true, true, 22, "server01", null, sizeSessionName: "session");

        args.Should().Be("-load session -ssh -t -no-antispoof -C -A -X -P 22 server01");
    }

    [Fact]
    public void TryCreate_RegistryWriteFailure_WarnsOnceAndLaunchesWithoutASession()
    {
        InMemoryPuttySessionRegistry registry = new() { WriteFailure = new UnauthorizedAccessException("denied") };
        List<string> warnings = [];

        string? name = PlinkSizeSession.TryCreate(registry, 120, 30, warnings.Add);

        name.Should().BeNull();
        warnings.Should().ContainSingle().Which.Should().Contain("denied");
        registry.GetSessionNames().Should().NotContain(n => PlinkSizeSessionNaming.IsHeimdallSession(n));
    }
}
