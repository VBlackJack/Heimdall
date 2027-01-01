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

using Renci.SshNet.Common;

namespace Heimdall.Ssh.Tests;

public sealed class GatewayRouteDiagnosticTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);
    private static readonly SshConnectionParams[] Chain =
    [
        new() { Host = "root.invalid", Username = "audit" },
        new() { Host = "child.invalid", Username = "audit" },
        new() { Host = "third.invalid", Username = "audit" }
    ];

    [Fact]
    public async Task Success_UsesOrderedHopsThenDestinationAndDisposes()
    {
        FakeSession session = new();
        IReadOnlyList<GatewayDiagnosticStep> result = await Run(session, target: "destination.invalid");
        Assert.Equal(new[] { "root.invalid", "child.invalid", "third.invalid", "destination.invalid" }, session.Visited);
        Assert.Equal(4, result.Count);
        Assert.All(result, step => Assert.True(step.Success));
        Assert.True(result[^1].IsTarget);
        Assert.True(session.Disposed);
    }

    [Fact]
    public async Task MissingPin_StopsBeforeConnectingAffectedHop()
    {
        FakeSession session = new();
        IReadOnlyList<GatewayDiagnosticStep> result = await GatewayRouteDiagnostic.RunAsync(
            Chain, hop => hop.Host == "child.invalid" ? null : "pin", TestTimeout, null, 0, null, default, () => session);
        Assert.Equal(new[] { "root.invalid" }, session.Visited);
        Assert.Equal(SshFailureCode.HostKeyUnavailable, result[^1].Failure);
        Assert.Equal(2, result[^1].Hop);
        Assert.True(session.Disposed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Failure_StopsBeforeLaterHopsAndDoesNotExposeException(bool authentication)
    {
        FakeSession session = new()
        {
            FailAt = 2,
            Failure = authentication
            ? new SshAuthenticationException("password=secret-do-not-report")
            : new HostKeyRejectedException("child.invalid", 22, "ssh-ed25519", "new", "old")
        };
        IReadOnlyList<GatewayDiagnosticStep> result = await Run(session, "destination.invalid");
        Assert.Equal(2, result.Count);
        Assert.Equal(authentication ? SshFailureCode.AuthRejected : SshFailureCode.HostKeyMismatch, result[^1].Failure);
        Assert.DoesNotContain("secret-do-not-report", result[^1].ToString());
        Assert.True(session.Disposed);
    }

    [Fact]
    public async Task CancelledBeforeStart_DoesNotDial()
    {
        FakeSession session = new();
        using CancellationTokenSource ct = new();
        ct.Cancel();
        IReadOnlyList<GatewayDiagnosticStep> result = await GatewayRouteDiagnostic.RunAsync(
            Chain, _ => "pin", TestTimeout, null, 0, null, ct.Token, () => session);
        Assert.Empty(session.Visited);
        Assert.Equal(SshFailureCode.Cancelled, Assert.Single(result).Failure);
        Assert.True(session.Disposed);
    }

    [Fact]
    public async Task StepDeadline_StopsBlockedTransport()
    {
        FakeSession session = new() { Block = true };
        IReadOnlyList<GatewayDiagnosticStep> result = await GatewayRouteDiagnostic.RunAsync(
            Chain, _ => "pin", TimeSpan.FromMilliseconds(30), null, 0, null, default, () => session);
        Assert.Equal(SshFailureCode.NetworkTimedOut, Assert.Single(result).Failure);
        Assert.True(session.Disposed);
    }

    [Fact]
    public async Task TargetRefusal_IsNotReportedAsSuccessfulTunnel()
    {
        FakeSession session = new() { FailTarget = true };
        IReadOnlyList<GatewayDiagnosticStep> result = await Run(session, "destination.invalid");
        Assert.Equal(4, result.Count);
        Assert.All(result.Take(3), step => Assert.True(step.Success));
        Assert.Equal(SshFailureCode.ForwardingFailed, result[^1].Failure);
        Assert.True(result[^1].IsTarget);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task SocksReply_RequiresRemoteChannelConfirmation(byte status, bool success)
    {
        using ScriptStream stream = new([5, 0, 5, status, 0, 1, 0, 0, 0, 0, 0, 0]);
        Task probe = SshGatewayDiagnosticSession.ConfirmSocksTargetAsync(stream, "internal.invalid", 443, default);
        if (success) await probe;
        else await Assert.ThrowsAsync<ProxyException>(() => probe);
        byte[] written = stream.Written.ToArray();
        Assert.Equal(new byte[] { 5, 1, 0 }, written.Take(3));
        Assert.Equal((byte)3, written[6]); // DNS remains remote: SOCKS domain address.
    }

    [Fact]
    public async Task TruncatedSocksReply_DoesNotPass()
    {
        using ScriptStream stream = new([5, 0, 5, 0, 0, 1]);
        await Assert.ThrowsAsync<ProxyException>(() =>
            SshGatewayDiagnosticSession.ConfirmSocksTargetAsync(stream, "internal.invalid", 443, default));
    }

    [Fact]
    public async Task DestinationBannerBeforeProxyReply_ProvesRemoteTcpAccess()
    {
        // SSH.NET 2026.0.0 can forward server-first protocol data before its own SOCKS reply:
        // ChannelDirectTcpip.OnData writes to the socket from the message loop as soon as the
        // channel is open, while HandleSocks5 sends the reply only after Open returns.
        byte[] banner = System.Text.Encoding.ASCII.GetBytes("SSH-2.0-OpenSSH_9.6");
        using ScriptStream stream = new([5, 0, .. banner, 13, 10, .. SocksReply(0)]);
        await SshGatewayDiagnosticSession.ConfirmSocksTargetAsync(stream, "internal.invalid", 22, default);
    }

    /// <summary>
    /// Audit 2026-09-30 S-09: bytes that are not the proxy's reply never count as success.
    /// </summary>
    /// <remarks>
    /// The parser returned success for any four-byte prefix it did not recognise, on the theory
    /// that it was destination data. The proxy always sends its reply after that data, so a
    /// stream that ends without one is a proxy the parser does not understand, not a success.
    /// </remarks>
    [Fact]
    public async Task UnrecognisedBytesWithoutAProxyReply_AreNotASuccess()
    {
        using ScriptStream stream = new([5, 0, (byte)'S', (byte)'S', (byte)'H', (byte)'-']);
        await Assert.ThrowsAsync<ProxyException>(() =>
            SshGatewayDiagnosticSession.ConfirmSocksTargetAsync(stream, "internal.invalid", 22, default));
    }

    /// <summary>
    /// Any SOCKS failure code is a failure, not only the one the proxy uses today.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task ASocksFailureCode_IsAFailure(byte status)
    {
        using ScriptStream stream = new([5, 0, .. SocksReply(status)]);
        await Assert.ThrowsAsync<ProxyException>(() =>
            SshGatewayDiagnosticSession.ConfirmSocksTargetAsync(stream, "internal.invalid", 443, default));
    }

    /// <summary>SSH.NET 2026.0.0 ForwardedPortDynamic.CreateSocks5Reply: ten bytes.</summary>
    private static byte[] SocksReply(byte status) => [5, status, 0, 1, 0, 0, 0, 0, 0, 0];

    private static Task<IReadOnlyList<GatewayDiagnosticStep>> Run(FakeSession session, string? target = null) =>
        GatewayRouteDiagnostic.RunAsync(Chain, _ => "pin", TestTimeout, target, 443, null, default, () => session);

    // Signing in can wait on a person: a hop has its own, longer deadline.
    [Fact]
    public async Task AHopSlowerThanTheStepButWithinTheHopDeadline_Succeeds()
    {
        FakeSession session = new() { HopDelay = TimeSpan.FromMilliseconds(500) };

        IReadOnlyList<GatewayDiagnosticStep> result = await GatewayRouteDiagnostic.RunAsync(
            Chain,
            _ => "pin",
            TimeSpan.FromMilliseconds(100),
            null,
            0,
            null,
            default,
            () => session,
            hopTimeout: TestTimeout);

        Assert.Equal(Chain.Length, result.Count);
        Assert.All(result, step => Assert.True(step.Success));
    }

    [Fact]
    public async Task RevokedPin_StopsBeforeConnectingAffectedHopWithHostKeyRevoked()
    {
        FakeSession session = new();
        IReadOnlyList<GatewayDiagnosticStep> result = await GatewayRouteDiagnostic.RunAsync(
            Chain,
            _ => "SHA256:revoked",
            TestTimeout,
            null,
            0,
            null,
            default,
            () => session,
            isRevoked: (hop, _) => hop.Host == "child.invalid");

        Assert.Equal(new[] { "root.invalid" }, session.Visited);
        Assert.Equal(SshFailureCode.HostKeyRevoked, result[^1].Failure);
        Assert.Equal(2, result[^1].Hop);
        Assert.True(session.Disposed);
    }

    [Fact]
    public void SshGatewayDiagnosticSession_BuildLoopbackHopParams_PreservesAllSecurityFields()
    {
        Action<Heimdall.Core.Ssh.ISshAgentKey> beforeSign = _ => { };
        Func<Heimdall.Core.Ssh.ISshAgentKey, bool> confirmSign = _ => true;
        var source = new SshConnectionParams
        {
            Host = "hop2.internal",
            Port = 2222,
            Username = "ops",
            CertificatePath = @"C:\certs\hop2-cert.pub",
            CryptoPolicy = Heimdall.Core.Ssh.SshCryptoPolicy.StrictModern,
            AgentKeyFingerprint = "SHA256:keyfp",
            DisableAgentAuthentication = true,
            OnBeforeAgentSign = beforeSign,
            ConfirmAgentSign = confirmSign,
            Compression = true,
            AuthenticationTimeout = TimeSpan.FromSeconds(45)
        };

        SshConnectionParams dial = SshGatewayDiagnosticSession.BuildLoopbackHopParams(source, 45678);

        Assert.Equal(LoopbackBinding.DefaultHost, dial.Host);
        Assert.Equal(45678, dial.Port);
        Assert.Equal("hop2.internal", dial.LogicalHost);
        Assert.Equal(2222, dial.LogicalPort);
        Assert.Equal(@"C:\certs\hop2-cert.pub", dial.CertificatePath);
        Assert.Equal(Heimdall.Core.Ssh.SshCryptoPolicy.StrictModern, dial.CryptoPolicy);
        Assert.Equal("SHA256:keyfp", dial.AgentKeyFingerprint);
        Assert.True(dial.DisableAgentAuthentication);
        Assert.Same(beforeSign, dial.OnBeforeAgentSign);
        Assert.Same(confirmSign, dial.ConfirmAgentSign);
        Assert.True(dial.Compression);
        Assert.Equal(TimeSpan.FromSeconds(45), dial.AuthenticationTimeout);
    }

    private sealed class FakeSession : IGatewayDiagnosticSession
    {
        public List<string> Visited { get; } = [];
        public bool Disposed { get; private set; }
        public int FailAt { get; init; }
        public Exception? Failure { get; init; }
        public bool Block { get; init; }
        public TimeSpan HopDelay { get; init; }
        public bool FailTarget { get; init; }
        public async Task ConnectHopAsync(SshConnectionParams hop, string fingerprint, CancellationToken ct)
        {
            Visited.Add(hop.Host);
            if (Block) await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            if (HopDelay > TimeSpan.Zero) await Task.Delay(HopDelay, ct);
            if (Visited.Count == FailAt) throw Failure!;
        }
        public Task ProbeTargetAsync(string host, int port, CancellationToken ct)
        {
            Visited.Add(host);
            return FailTarget ? Task.FromException(new ProxyException("synthetic refusal")) : Task.CompletedTask;
        }
        public void Dispose() => Disposed = true;
    }

    private sealed class ScriptStream(byte[] response) : MemoryStream(response)
    {
        public MemoryStream Written { get; } = new();
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
            => Written.WriteAsync(buffer, ct);
        protected override void Dispose(bool disposing)
        {
            if (disposing) Written.Dispose();
            base.Dispose(disposing);
        }
    }
}
