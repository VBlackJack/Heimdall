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

using Heimdall.Core.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.TestSupport;
using Renci.SshNet;

namespace Heimdall.Ssh.Tests;

/// <summary>The token of a connect is visible inside it, where SSH.NET asks the agent to sign.</summary>
public sealed class SshAgentSignCancellationWiringTests
{
    private const string Loopback = "127.0.0.1";

    [Fact]
    public async Task TheConnectHandsItsTokenToWhatRunsInsideIt()
    {
        TestHostAuthority authority = new();
        using FakeSshCertificateServer server = new(key => authority.Certify(key, Loopback));
        using SshClient client = new(Loopback, server.Port, "audit", "not-used");
        using CancellationTokenSource cancellation = new();
        CancellationToken seen = default;
        client.HostKeyReceived += (_, args) =>
        {
            seen = SshAgentSignCancellation.Current;
            args.CanTrust = false;
        };

        await Record.ExceptionAsync(
            () => SshConnectionFactory.ConnectWithCancellationAsync(client, cancellation.Token));

        Assert.Equal(cancellation.Token, seen);
        Assert.Equal(CancellationToken.None, SshAgentSignCancellation.Current);
    }

    [Fact]
    public async Task TheGatewayRouteTestHandsItsTokenToWhatRunsInsideItsConnect()
    {
        TestHostAuthority authority = new();
        using FakeSshCertificateServer server = new(key => authority.Certify(key, Loopback));
        TokenRecordingRules rules = new();
        using SshGatewayDiagnosticSession session = new(rules);
        using CancellationTokenSource cancellation = new();
        SshConnectionParams hop = new()
        {
            Host = Loopback,
            Port = server.Port,
            Username = "audit",
            Password = "not-used",
        };

        await Record.ExceptionAsync(() => session.ConnectCertifiedHopAsync(hop, cancellation.Token));

        Assert.Equal(cancellation.Token, rules.Seen);
    }

    /// <summary>Records the token visible while the handshake runs, then refuses the key.</summary>
    private sealed class TokenRecordingRules : IHostCertificateRules
    {
        public CancellationToken Seen { get; private set; }

        public HostCertificateDecision Evaluate(byte[] certificate, byte[] hostKey, string host, int port)
        {
            Seen = SshAgentSignCancellation.Current;
            return HostCertificateDecision.Invalid;
        }
    }
}
