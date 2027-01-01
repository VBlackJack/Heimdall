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

using System.Diagnostics;
using Heimdall.Core.Ssh;
using Heimdall.TestSupport;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The sign-in time of a diagnostic hop ends with the sign-in: a channel the gateway never answers
/// is bounded by the connect timeout, or the route test stays busy after it has given its result.
/// </summary>
public sealed class GatewayDiagnosticPendingChannelTests
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ProbeDeadline = TimeSpan.FromSeconds(1);

    /// <summary>Above the connect timeout, below the time the test server stays open.</summary>
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task ADestinationTheGatewayNeverAnswers_DoesNotHoldTheRouteForTheSignInTime()
    {
        TestHostAuthority authority = new();
        using FakeSshCertificateServer server = new(
            key => authority.Certify(key, LoopbackBinding.DefaultHost),
            acceptSignIn: true);
        using SshGatewayDiagnosticSession session = new(new AcceptingRules());
        SshConnectionParams hop = new()
        {
            Host = LoopbackBinding.DefaultHost,
            Port = server.Port,
            Username = "audit",
            Password = "not-used",
            ConnectTimeout = ConnectTimeout,
            AuthenticationTimeout = SignInTimeout,
        };
        await session.ConnectCertifiedHopAsync(hop, CancellationToken.None);
        using CancellationTokenSource deadline = new(ProbeDeadline);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => session.ProbeTargetAsync("filtered.invalid", 443, deadline.Token));

        Stopwatch release = Stopwatch.StartNew();
        await Task.Run(session.Dispose);

        Assert.True(release.Elapsed < Backstop, $"The route was released after {release.Elapsed}.");
    }

    private sealed class AcceptingRules : IHostCertificateRules
    {
        public HostCertificateDecision Evaluate(byte[] certificate, byte[] hostKey, string host, int port) =>
            HostCertificateDecision.Trusted;
    }
}
