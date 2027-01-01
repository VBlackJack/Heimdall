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

using System.Runtime.ExceptionServices;
using Heimdall.Core.Ssh;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Heimdall.Ssh.Tests;

public class TunnelManagerTests : IDisposable
{
    /// <summary>
    /// Bound for a registry probe to complete while a teardown is in flight.
    /// Exceeding it means the registry lock is held across the teardown.
    /// </summary>
    private static readonly TimeSpan RegistryProbeTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Bound for a released teardown thread to finish.</summary>
    private static readonly TimeSpan TeardownJoinTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Failure bound for a batch of pool-queued registrations and a dispose to all
    /// complete. Failure bound, not a synchronisation point: the wait ends on the
    /// batch completing, and the value only has to outlast a saturated pool
    /// draining the work items.
    /// </summary>
    private static readonly TimeSpan ConcurrentCompletionBackstop = TimeSpan.FromSeconds(30);

    private readonly TunnelManager _manager = new();

    public void Dispose()
    {
        _manager.Dispose();
    }

    // ── Helpers ────────────────────────────────────────────────────────

    private static TunnelInfo MakeInfo(
        int localPort,
        string server = "gw.example.com",
        string localBindHost = LoopbackBinding.DefaultHost,
        string gatewayChainKey = "",
        string remoteHost = "target.internal",
        int remotePort = 3389,
        int socksProxyPort = 0,
        int remoteBindPort = 0,
        int effectiveRemoteLocalPort = 0)
    {
        return new TunnelInfo(
            ServerName: server,
            LocalPort: localPort,
            RemoteHost: remoteHost,
            RemotePort: remotePort,
            StartedAt: DateTime.UtcNow,
            IsAlive: true)
        {
            LocalBindHost = localBindHost,
            GatewayChainKey = gatewayChainKey,
            SocksProxyPort = socksProxyPort,
            RemoteBindPort = remoteBindPort,
            EffectiveRemoteLocalPort = effectiveRemoteLocalPort
        };
    }

    /// <summary>
    /// Runs work on a dedicated thread instead of the thread pool.
    /// <para>
    /// The lock-contention tests prove that one registry operation is not
    /// blocked by another that is mid-teardown. Queueing either side on the
    /// thread pool would make them additionally depend on how fast the pool
    /// schedules them: on a two-core runner the pool starts with two workers
    /// and injects more only slowly, so a queued probe can miss its deadline
    /// while holding no lock at all, which reads as a lock-contention failure
    /// that never happened. A dedicated thread starts regardless of pool
    /// saturation, so a missed deadline means what the assertion claims.
    /// </para>
    /// Exceptions are captured and rethrown on the test thread; an unhandled
    /// exception on a plain thread would tear down the whole test process.
    /// </summary>
    private sealed class OffPoolRun
    {
        private readonly Thread _thread;
        private ExceptionDispatchInfo? _failure;

        public OffPoolRun(Action work, string name)
        {
            _thread = new Thread(() =>
            {
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    _failure = ExceptionDispatchInfo.Capture(ex);
                }
            })
            {
                IsBackground = true,
                Name = name
            };
        }

        public void Start() => _thread.Start();

        public bool Join(TimeSpan timeout) => _thread.Join(timeout);

        public void ThrowIfFailed() => _failure?.Throw();
    }

    private sealed class FakeHandle : IDisposable
    {
        private int _disposeCount;

        public bool Disposed => DisposeCount > 0;

        public int DisposeCount => Volatile.Read(ref _disposeCount);

        public void Dispose()
        {
            Interlocked.Increment(ref _disposeCount);
        }
    }

    private sealed class BlockingHandle : IDisposable
    {
        private readonly ManualResetEventSlim _disposeStarted = new(false);
        private readonly ManualResetEventSlim _allowDispose = new(false);
        private int _disposeCount;

        public int DisposeCount => Volatile.Read(ref _disposeCount);

        public bool WaitForDisposeStarted(TimeSpan timeout)
            => _disposeStarted.Wait(timeout);

        public void AllowDispose()
            => _allowDispose.Set();

        public void Dispose()
        {
            Interlocked.Increment(ref _disposeCount);
            _disposeStarted.Set();
            if (!_allowDispose.Wait(TimeSpan.FromSeconds(5)))
            {
                throw new TimeoutException("Timed out waiting for test to release tunnel dispose.");
            }
        }
    }

    private class RecordingForwardedPortLocal : ForwardedPortLocal
    {
        public RecordingForwardedPortLocal()
            : base("127.0.0.1", 0u, "remote.invalid", 22u)
        {
        }

        public int DisposeCount { get; private set; }

        protected override void Dispose(bool disposing)
        {
            DisposeCount++;
            base.Dispose(disposing);
        }
    }

    private sealed class ThrowingStopForwardedPortLocal : RecordingForwardedPortLocal
    {
        public override bool IsStarted => true;

        public int StopCount { get; private set; }

        public override void Stop()
        {
            StopCount++;
            throw new InvalidOperationException("Synthetic forwarded port stop failure.");
        }
    }

    private class RecordingSshClient : SshClient
    {
        public RecordingSshClient()
            : base("127.0.0.1", "u", "p")
        {
        }

        public int DisposeCount { get; private set; }

        public bool Connected { get; set; }

        public Func<bool>? ConnectionProbe { get; set; }

        public override bool IsConnected => ConnectionProbe?.Invoke() ?? Connected;

        protected override void Dispose(bool disposing)
        {
            DisposeCount++;
        }
    }

    private sealed class ThrowingDisposeSshClient : RecordingSshClient
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            throw new InvalidOperationException("Synthetic SSH client dispose failure.");
        }
    }

    [Fact]
    public void AcquireReusableTunnel_PreferDistinctLoopback_SkipsADefaultLoopbackTunnel()
    {
        Assert.True(RegisterFake(MakeInfo(45160, gatewayChainKey: "chain", localBindHost: LoopbackBinding.DefaultHost)));

        TunnelInfo? reused = _manager.AcquireReusableTunnel(
            "chain", "target.internal", 3389, 0, 0, 0, preferDistinctLoopback: true);

        Assert.Null(reused);
        Assert.NotNull(_manager.AcquireReusableTunnel("chain", "target.internal", 3389, 0, 0, 0));
    }

    [Fact]
    public void AcquireReusableTunnel_PreferDistinctLoopback_AcceptsAnAliasedTunnel()
    {
        Assert.True(RegisterFake(MakeInfo(45161, gatewayChainKey: "chain", localBindHost: LoopbackBinding.FormatAlias(2))));

        TunnelInfo? reused = _manager.AcquireReusableTunnel(
            "chain", "target.internal", 3389, 0, 0, 0, preferDistinctLoopback: true);

        Assert.NotNull(reused);
        Assert.Equal(LoopbackBinding.FormatAlias(2), reused.LocalBindHost);
    }

    private bool RegisterFake(int localPort, IDisposable? handle = null, Func<bool>? isAlive = null)
    {
        return RegisterFake(MakeInfo(localPort), handle, isAlive);
    }

    private bool RegisterFake(TunnelInfo info, IDisposable? handle = null, Func<bool>? isAlive = null)
    {
        return _manager.TryRegisterExternalTunnel(
            info,
            handle ?? new FakeHandle(),
            isAlive ?? (() => true));
    }

    private static SshConnectionParams MakeSshParams(
        string host = "127.0.0.1",
        int port = 22,
        TimeSpan? connectTimeout = null) =>
        new()
        {
            Host = host,
            Port = port,
            Username = "testuser",
            Password = "secret",
            ConnectTimeout = connectTimeout ?? TimeSpan.FromMilliseconds(100)
        };

    private static HostKeyStore TestHostKeyStore() => new();

    private static IHostKeyVerifier TestHostKeyVerifier() => RejectingHostKeyVerifier.Instance;

    // ── Initial state ─────────────────────────────────────────────────

    [Fact]
    public void NewManager_HasNoActiveTunnels()
    {
        Assert.Empty(_manager.GetActiveTunnels());
    }

    [Fact]
    public void HasTunnel_ReturnsFalse_ForUntrackedPort()
    {
        Assert.False(_manager.HasTunnel(12345));
    }

    // ── Leases ──────────────────────────────────────────────────────

    // A session whose connect failed gave its tunnel back from the handler and again from its
    // pane close. By port, that was two references, and the tunnel another tab shared closed.
    // Proved against the mutant that ignores the lease and releases by port: this goes red.
    [Fact]
    public void ReleaseReference_TheSameLeaseTwice_GivesBackOneReference()
    {
        FakeHandle handle = new();
        Assert.True(_manager.TryRegisterExternalTunnel(
            MakeInfo(45170, gatewayChainKey: "chain"), handle, () => true, out long firstLease));
        TunnelInfo shared = Assert.IsType<TunnelInfo>(
            _manager.AcquireReusableTunnel("chain", "target.internal", 3389, 0, 0, 0));

        Assert.False(_manager.ReleaseReference(45170, shared.LeaseId));
        Assert.False(_manager.ReleaseReference(45170, shared.LeaseId));

        Assert.True(_manager.HasTunnel(45170));
        Assert.False(handle.Disposed);
        Assert.Equal(1, _manager.GetReferenceCount(45170));
        Assert.True(_manager.ReleaseReference(45170, firstLease));
        Assert.True(handle.Disposed);
    }

    // A tunnel closed from the Tunnels pane left its holders with a port a newer tunnel could
    // take; a holder's late release then took a reference from that newer tunnel.
    [Fact]
    public void ReleaseReference_ALeaseOnAClosedTunnel_LeavesTheTunnelNowOnItsPortAlone()
    {
        Assert.True(_manager.TryRegisterExternalTunnel(
            MakeInfo(45171), new FakeHandle(), () => true, out long staleLease));
        _manager.ForceCloseTunnel(45171);
        FakeHandle newer = new();
        Assert.True(_manager.TryRegisterExternalTunnel(
            MakeInfo(45171), newer, () => true, out long newerLease));

        Assert.False(_manager.ReleaseReference(45171, staleLease));

        Assert.NotEqual(staleLease, newerLease);
        Assert.True(_manager.HasTunnel(45171));
        Assert.False(newer.Disposed);
        Assert.Equal(1, _manager.GetReferenceCount(45171));
    }

    [Fact]
    public void AcquireReusableTunnel_HandsOutADistinctLeaseEachTime()
    {
        Assert.True(_manager.TryRegisterExternalTunnel(
            MakeInfo(45172, gatewayChainKey: "chain"), new FakeHandle(), () => true, out long registered));

        long first = _manager.AcquireReusableTunnel("chain", "target.internal", 3389, 0, 0, 0)!.LeaseId;
        long second = _manager.AcquireReusableTunnel("chain", "target.internal", 3389, 0, 0, 0)!.LeaseId;

        Assert.Equal(3, new HashSet<long> { registered, first, second }.Count);
        Assert.DoesNotContain(0L, new[] { registered, first, second });
        Assert.Equal(3, _manager.GetReferenceCount(45172));
    }

    // A release by port still gives back one lease on that port, so the two kinds of release
    // cannot together give back more references than were taken.
    [Fact]
    public void ReleaseReference_ByPortThenByLease_NeverGivesBackMoreThanWasTaken()
    {
        FakeHandle handle = new();
        Assert.True(_manager.TryRegisterExternalTunnel(
            MakeInfo(45173, gatewayChainKey: "chain"), handle, () => true, out long registered));
        long reused = _manager.AcquireReusableTunnel("chain", "target.internal", 3389, 0, 0, 0)!.LeaseId;
        Assert.True(_manager.TryRegisterExternalTunnel(
            MakeInfo(45174), new FakeHandle(), () => true, out _));

        Assert.False(_manager.ReleaseReference(45173));
        Assert.True(_manager.ReleaseReference(45173, registered) || _manager.ReleaseReference(45173, reused));

        Assert.True(handle.Disposed);
        Assert.True(_manager.HasTunnel(45174));
    }

    [Fact]
    public void GetReferenceCount_IsZeroForAPortWithNoTunnel()
    {
        Assert.Equal(0, _manager.GetReferenceCount(45175));
    }

    // ── TryRegisterExternalTunnel ─────────────────────────────────────

    [Fact]
    public void TryRegisterExternalTunnel_Succeeds_ForNewPort()
    {
        var result = RegisterFake(10001);

        Assert.True(result);
        Assert.True(_manager.HasTunnel(10001));
    }

    [Fact]
    public void TryRegisterExternalTunnel_ReturnsFalse_ForDuplicatePort()
    {
        RegisterFake(10001);

        var result = RegisterFake(10001);

        Assert.False(result);
    }

    [Fact]
    public void TryRegisterExternalTunnel_DisposesHandle_OnDuplicatePort()
    {
        RegisterFake(10001);
        var duplicateHandle = new FakeHandle();

        _manager.TryRegisterExternalTunnel(MakeInfo(10001), duplicateHandle, () => true);

        Assert.True(duplicateHandle.Disposed);
    }

    [Fact]
    public void TryRegisterExternalTunnel_ThrowsArgumentNull_ForNullInfo()
    {
        Assert.Throws<ArgumentNullException>(() =>
            _manager.TryRegisterExternalTunnel(null!, new FakeHandle(), () => true));
    }

    [Fact]
    public void TryRegisterExternalTunnel_ThrowsArgumentNull_ForNullHandle()
    {
        Assert.Throws<ArgumentNullException>(() =>
            _manager.TryRegisterExternalTunnel(MakeInfo(10001), null!, () => true));
    }

    [Fact]
    public void TryRegisterExternalTunnel_ThrowsArgumentNull_ForNullIsAlive()
    {
        Assert.Throws<ArgumentNullException>(() =>
            _manager.TryRegisterExternalTunnel(MakeInfo(10001), new FakeHandle(), null!));
    }

    [Fact]
    public void TryRegisterExternalTunnel_ThrowsObjectDisposed_AfterDispose()
    {
        _manager.Dispose();

        Assert.Throws<ObjectDisposedException>(() =>
            _manager.TryRegisterExternalTunnel(MakeInfo(10001), new FakeHandle(), () => true));
    }

    [Fact]
    public void TryRegisterExternalTunnelCore_AfterDispose_RejectsAndDisposesHandle()
    {
        string alias = _manager.AllocateLoopbackAlias();
        var handle = new FakeHandle();
        _manager.Dispose();

        bool registered = _manager.TryRegisterExternalTunnelCore(
            MakeInfo(10001, localBindHost: alias),
            handle,
            () => true);

        Assert.False(registered);
        Assert.Equal(1, handle.DisposeCount);
        Assert.Equal((0, 0, 0, 0), _manager.GetRegistryCounts());
    }

    // ── GetActiveTunnels ──────────────────────────────────────────────

    [Fact]
    public void GetActiveTunnels_ReturnsRegisteredExternalTunnels()
    {
        RegisterFake(10001, isAlive: () => true);
        RegisterFake(10002, isAlive: () => false);

        var tunnels = _manager.GetActiveTunnels();

        Assert.Equal(2, tunnels.Count);
    }

    [Fact]
    public void GetActiveTunnels_ReflectsIsAliveStatus()
    {
        var alive = true;
        RegisterFake(10001, isAlive: () => alive);

        var tunnels = _manager.GetActiveTunnels();
        Assert.True(tunnels[0].IsAlive);

        alive = false;
        tunnels = _manager.GetActiveTunnels();
        Assert.False(tunnels[0].IsAlive);
    }

    [Fact]
    public void GetActiveTunnels_ReturnsEmptyAfterCloseAll()
    {
        RegisterFake(10001);
        RegisterFake(10002);

        _manager.CloseAllTunnels();

        Assert.Empty(_manager.GetActiveTunnels());
    }

    /// <summary>
    /// The registry is snapshotted, then each session's client is read outside
    /// the lock. A concurrent release disposes the client between the two, and
    /// SSH.NET reports IsConnected on a disposed client by throwing. The
    /// snapshot is read by the tunnels view on the UI thread, where that throw
    /// is a crash; a tunnel whose client is gone is simply not alive.
    /// </summary>
    [Fact]
    public void GetActiveTunnels_ClientDisposedBetweenSnapshotAndRead_ReportsNotAlive()
    {
        TunnelInfo info = MakeInfo(10001);
        RecordingSshClient client = new RecordingSshClient
        {
            ConnectionProbe = static () => throw new ObjectDisposedException(nameof(SshClient))
        };
        TunnelResult registered = _manager.RegisterTunnelSession(
            new TunnelSession(client, new RecordingForwardedPortLocal(), info),
            info.LocalPort,
            info);
        Assert.True(registered.Success);

        IReadOnlyList<TunnelInfo> tunnels = _manager.GetActiveTunnels();

        TunnelInfo snapshot = Assert.Single(tunnels);
        Assert.Equal(10001, snapshot.LocalPort);
        Assert.False(snapshot.IsAlive);
    }

    [Fact]
    public void GetTunnel_ClientDisposedBetweenSnapshotAndRead_ReportsNotAlive()
    {
        TunnelInfo info = MakeInfo(10001);
        RecordingSshClient client = new RecordingSshClient
        {
            ConnectionProbe = static () => throw new ObjectDisposedException(nameof(SshClient))
        };
        TunnelResult registered = _manager.RegisterTunnelSession(
            new TunnelSession(client, new RecordingForwardedPortLocal(), info),
            info.LocalPort,
            info);
        Assert.True(registered.Success);

        TunnelInfo? snapshot = _manager.GetTunnel(10001);

        Assert.NotNull(snapshot);
        Assert.False(snapshot.IsAlive);
    }

    // ── GetTunnel ─────────────────────────────────────────────────────

    [Fact]
    public void GetTunnel_ReturnsNull_ForUntrackedPort()
    {
        Assert.Null(_manager.GetTunnel(99999));
    }

    [Fact]
    public void GetTunnel_ReturnsInfo_ForRegisteredExternalTunnel()
    {
        RegisterFake(10001);

        var info = _manager.GetTunnel(10001);

        Assert.NotNull(info);
        Assert.Equal(10001, info.LocalPort);
        Assert.Equal("target.internal", info.RemoteHost);
        Assert.Equal(LoopbackBinding.DefaultHost, info.LocalBindHost);
    }

    [Fact]
    public void TunnelInfo_LocalBindHost_DefaultsToDefaultLoopback()
    {
        var info = new TunnelInfo(
            "gw.example.com",
            10001,
            "target.internal",
            3389,
            DateTime.UtcNow,
            true);

        Assert.Equal(LoopbackBinding.DefaultHost, info.LocalBindHost);
    }

    // ── AddReference / ReleaseReference ───────────────────────────────

    [Fact]
    public void AddReference_IncrementsRefCount()
    {
        RegisterFake(10001);

        // Initial registration adds 1 ref. Adding another should keep the tunnel alive.
        _manager.AddReference(10001);

        // Release once: should return false (still 1 ref remaining)
        var shouldClose = _manager.ReleaseReference(10001);

        Assert.False(shouldClose);
        Assert.True(_manager.HasTunnel(10001));
    }

    [Fact]
    public void ReleaseReference_ReturnsTrueAndCloses_WhenLastRefReleased()
    {
        RegisterFake(10001);

        // Registration adds 1 ref. Release it.
        var shouldClose = _manager.ReleaseReference(10001);

        Assert.True(shouldClose);
        Assert.False(_manager.HasTunnel(10001));
    }

    [Fact]
    public void ReleaseReference_OnUntrackedPort_ReturnsTrue()
    {
        // Releasing a port that was never tracked should return true (count = 0)
        var result = _manager.ReleaseReference(55555);

        Assert.True(result);
    }

    [Fact]
    public void AddReference_MultipleIncrements_RequireMatchingReleases()
    {
        RegisterFake(10001);

        // Add 2 more refs (total 3 including initial)
        _manager.AddReference(10001);
        _manager.AddReference(10001);

        // Release 1: still 2 refs
        Assert.False(_manager.ReleaseReference(10001));
        Assert.True(_manager.HasTunnel(10001));

        // Release 2: still 1 ref
        Assert.False(_manager.ReleaseReference(10001));
        Assert.True(_manager.HasTunnel(10001));

        // Release 3: last ref, tunnel closed
        Assert.True(_manager.ReleaseReference(10001));
        Assert.False(_manager.HasTunnel(10001));
    }

    [Fact]
    public void AddReference_OnUntrackedPort_DoesNotCreatePhantomReference()
    {
        _manager.AddReference(10001);
        RegisterFake(10001);

        Assert.True(_manager.ReleaseReference(10001));
        Assert.False(_manager.HasTunnel(10001));
    }

    [Fact]
    public void ReleaseReference_CalledAfterLastReference_DisposesAndNotifiesOnce()
    {
        var handle = new FakeHandle();
        var closedCount = 0;
        _manager.TunnelClosed += (_, _) => closedCount++;
        RegisterFake(10001, handle: handle);

        Assert.True(_manager.ReleaseReference(10001));
        Assert.True(_manager.ReleaseReference(10001));

        Assert.Equal(1, handle.DisposeCount);
        Assert.Equal(1, closedCount);
        Assert.False(_manager.HasTunnel(10001));
    }

    [Fact]
    public void AcquireReusableTunnel_ExternalMatch_AcquiresExactlyOneReference()
    {
        TunnelInfo info = MakeInfo(10001, gatewayChainKey: "gw-A");
        Assert.True(RegisterFake(info));

        TunnelInfo? acquired = _manager.AcquireReusableTunnel(
            "gw-A",
            "target.internal",
            3389,
            socksProxyPort: 0,
            remoteBindPort: 0,
            remoteLocalPort: 0);

        Assert.NotNull(acquired);
        Assert.Equal(10001, acquired.LocalPort);
        Assert.False(_manager.ReleaseReference(10001));
        Assert.True(_manager.HasTunnel(10001));
        Assert.True(_manager.ReleaseReference(10001));
        Assert.False(_manager.HasTunnel(10001));
    }

    [Fact]
    public void AcquireReusableTunnel_InternalMatch_AcquiresExactlyOneReference()
    {
        TunnelInfo info = MakeInfo(10001, gatewayChainKey: "gw-A");
        var client = new RecordingSshClient { Connected = true };
        var port = new RecordingForwardedPortLocal();
        TunnelResult registered = _manager.RegisterTunnelSession(
            new TunnelSession(client, port, info),
            info.LocalPort,
            info);
        Assert.True(registered.Success);

        TunnelInfo? acquired = _manager.AcquireReusableTunnel(
            "gw-A",
            "target.internal",
            3389,
            socksProxyPort: 0,
            remoteBindPort: 0,
            remoteLocalPort: 0);

        Assert.NotNull(acquired);
        Assert.Equal(10001, acquired.LocalPort);
        Assert.False(_manager.ReleaseReference(10001));
        Assert.True(_manager.ReleaseReference(10001));
    }

    [Fact]
    public void AcquireReusableTunnel_NoMatchOrDead_DoesNotAcquireReference()
    {
        TunnelInfo different = MakeInfo(10001, gatewayChainKey: "gw-B");
        TunnelInfo dead = MakeInfo(10002, gatewayChainKey: "gw-A");
        Assert.True(RegisterFake(different));
        Assert.True(RegisterFake(dead, isAlive: () => false));

        TunnelInfo? acquired = _manager.AcquireReusableTunnel(
            "gw-A",
            "target.internal",
            3389,
            socksProxyPort: 0,
            remoteBindPort: 0,
            remoteLocalPort: 0);

        Assert.Null(acquired);
        Assert.True(_manager.ReleaseReference(10001));
        Assert.True(_manager.ReleaseReference(10002));
    }

    [Fact]
    public void AcquireReusableTunnel_LivenessException_ContinuesToNextCandidateWithoutReferenceLeak()
    {
        TunnelInfo throwing = MakeInfo(10001, gatewayChainKey: "gw-A");
        TunnelInfo alive = MakeInfo(10002, gatewayChainKey: "gw-A");
        var throwingClient = new RecordingSshClient
        {
            ConnectionProbe = () => throw new InvalidOperationException("probe failed")
        };
        TunnelResult registered = _manager.RegisterTunnelSession(
            new TunnelSession(throwingClient, new RecordingForwardedPortLocal(), throwing),
            throwing.LocalPort,
            throwing);
        Assert.True(registered.Success);
        Assert.True(RegisterFake(alive));

        TunnelInfo? acquired = _manager.AcquireReusableTunnel(
            "gw-A",
            "target.internal",
            3389,
            socksProxyPort: 0,
            remoteBindPort: 0,
            remoteLocalPort: 0);

        Assert.NotNull(acquired);
        Assert.Equal(10002, acquired.LocalPort);
        throwingClient.ConnectionProbe = null;
        Assert.True(_manager.ReleaseReference(10001));
        Assert.False(_manager.ReleaseReference(10002));
        Assert.True(_manager.ReleaseReference(10002));
    }

    [Fact]
    public void AcquireReusableTunnel_AbaReplacementNeverReturnsStaleCandidateOrRunsLivenessUnderLock()
    {
        using var livenessStarted = new ManualResetEventSlim(false);
        using var allowLiveness = new ManualResetEventSlim(false);
        var oldHandle = new FakeHandle();
        TunnelInfo oldInfo = MakeInfo(10001, gatewayChainKey: "gw-A");
        Assert.True(RegisterFake(
            oldInfo,
            oldHandle,
            () =>
            {
                livenessStarted.Set();
                return allowLiveness.Wait(TeardownJoinTimeout);
            }));

        TunnelInfo? acquired = null;
        var acquire = new OffPoolRun(
            () => acquired = _manager.AcquireReusableTunnel(
                "gw-A",
                "target.internal",
                3389,
                socksProxyPort: 0,
                remoteBindPort: 0,
                remoteLocalPort: 0),
            "tunnel-acquire-aba");
        acquire.Start();
        Assert.True(livenessStarted.Wait(RegistryProbeTimeout));

        bool replacementRegistered = false;
        var replace = new OffPoolRun(
            () =>
            {
                _manager.ForceCloseTunnel(10001);
                replacementRegistered = RegisterFake(
                    MakeInfo(10001, gatewayChainKey: "gw-A"));
            },
            "tunnel-replace-aba");
        replace.Start();

        try
        {
            Assert.True(
                replace.Join(RegistryProbeTimeout),
                "Replacement could not complete while liveness was blocked, so the callback ran under the registry lock.");
            replace.ThrowIfFailed();
        }
        finally
        {
            allowLiveness.Set();
            Assert.True(acquire.Join(TeardownJoinTimeout));
            acquire.ThrowIfFailed();
        }

        Assert.True(replacementRegistered);
        Assert.Equal(1, oldHandle.DisposeCount);
        Assert.Null(acquired);
        Assert.True(_manager.ReleaseReference(10001));
    }

    [Theory]
    [InlineData(0, 9000, 0)]
    [InlineData(2222, 0, 2222)]
    [InlineData(2222, 2200, 2200)]
    public void BuildTunnelInfo_NormalizesEffectiveRemoteLocalPort(
        int remoteBindPort,
        int remoteLocalPort,
        int expectedEffectiveRemoteLocalPort)
    {
        TunnelInfo info = TunnelManager.BuildTunnelInfo(
            "gateway",
            localPort: 10001,
            "target.internal",
            remotePort: 3389,
            socksProxyPort: 0,
            remoteBindPort,
            remoteLocalPort,
            gatewayRoute: null);

        Assert.Equal(expectedEffectiveRemoteLocalPort, info.EffectiveRemoteLocalPort);
    }

    // ── CloseTunnel (with ref count) ──────────────────────────────────

    [Fact]
    public void CloseTunnel_DoesNotClose_WhenRefsRemain()
    {
        RegisterFake(10001);

        // Add an extra ref (total 2)
        _manager.AddReference(10001);

        // CloseTunnel checks ref count; tunnel should survive
        _manager.CloseTunnel(10001);

        Assert.True(_manager.HasTunnel(10001));
    }

    // ── ForceCloseTunnel ──────────────────────────────────────────────

    [Fact]
    public void ForceCloseTunnel_ClosesRegardlessOfRefCount()
    {
        RegisterFake(10001);
        _manager.AddReference(10001);
        _manager.AddReference(10001);

        _manager.ForceCloseTunnel(10001);

        Assert.False(_manager.HasTunnel(10001));
    }

    [Fact]
    public void ForceCloseTunnel_DisposesHandle()
    {
        var handle = new FakeHandle();
        RegisterFake(10001, handle: handle);

        _manager.ForceCloseTunnel(10001);

        Assert.True(handle.Disposed);
    }

    [Fact]
    public void ForceCloseTunnel_NoOp_ForUntrackedPort()
    {
        // Should not throw
        _manager.ForceCloseTunnel(99999);
    }

    [Fact]
    public void ForceCloseTunnel_CalledTwice_DisposesAndNotifiesOnce()
    {
        var handle = new FakeHandle();
        var closedCount = 0;
        _manager.TunnelClosed += (_, _) => closedCount++;
        RegisterFake(10001, handle: handle);

        _manager.ForceCloseTunnel(10001);
        _manager.ForceCloseTunnel(10001);

        Assert.Equal(1, handle.DisposeCount);
        Assert.Equal(1, closedCount);
    }

    [Fact]
    public void ForceCloseTunnel_DoesNotHoldRegistryLockWhileDisposing()
    {
        var blockingHandle = new BlockingHandle();
        RegisterFake(10001, handle: blockingHandle);

        var close = new OffPoolRun(() => _manager.ForceCloseTunnel(10001), "tunnel-force-close");
        close.Start();
        Assert.True(blockingHandle.WaitForDisposeStarted(RegistryProbeTimeout));

        bool registered = false;
        var register = new OffPoolRun(
            () => registered = _manager.TryRegisterExternalTunnel(MakeInfo(10002), new FakeHandle(), () => true),
            "tunnel-register-probe");
        register.Start();

        try
        {
            Assert.True(
                register.Join(RegistryProbeTimeout),
                "Registration did not complete while a tunnel dispose was in flight, "
                + "so the registry lock is held across dispose.");
            register.ThrowIfFailed();
            Assert.True(registered);
            Assert.True(_manager.HasTunnel(10002));
        }
        finally
        {
            blockingHandle.AllowDispose();
            Assert.True(close.Join(TeardownJoinTimeout));
            close.ThrowIfFailed();
        }
    }

    [Fact]
    public void ForceCloseTunnel_DoesNotHoldRegistryLockWhileRaisingTunnelClosed()
    {
        using var eventStarted = new ManualResetEventSlim(false);
        using var allowEvent = new ManualResetEventSlim(false);
        void Handler(int port, string? error)
        {
            eventStarted.Set();
            Assert.True(allowEvent.Wait(TeardownJoinTimeout));
        }

        _manager.TunnelClosed += Handler;
        RegisterFake(10001);

        var close = new OffPoolRun(() => _manager.ForceCloseTunnel(10001), "tunnel-force-close");
        close.Start();
        Assert.True(eventStarted.Wait(RegistryProbeTimeout));

        bool registered = false;
        var register = new OffPoolRun(
            () => registered = _manager.TryRegisterExternalTunnel(MakeInfo(10002), new FakeHandle(), () => true),
            "tunnel-register-probe");
        register.Start();

        try
        {
            Assert.True(
                register.Join(RegistryProbeTimeout),
                "Registration did not complete while TunnelClosed was being raised, "
                + "so the registry lock is held across event dispatch.");
            register.ThrowIfFailed();
            Assert.True(registered);
            Assert.True(_manager.HasTunnel(10002));
        }
        finally
        {
            allowEvent.Set();
            Assert.True(close.Join(TeardownJoinTimeout));
            close.ThrowIfFailed();
            _manager.TunnelClosed -= Handler;
        }
    }

    // ── CloseAllTunnels ───────────────────────────────────────────────

    [Fact]
    public void CloseAllTunnels_ClosesAllRegisteredTunnels()
    {
        var handle1 = new FakeHandle();
        var handle2 = new FakeHandle();
        RegisterFake(10001, handle: handle1);
        RegisterFake(10002, handle: handle2);

        _manager.CloseAllTunnels();

        Assert.False(_manager.HasTunnel(10001));
        Assert.False(_manager.HasTunnel(10002));
        Assert.True(handle1.Disposed);
        Assert.True(handle2.Disposed);
    }

    [Fact]
    public void CloseAllTunnels_IgnoresRefCounts()
    {
        RegisterFake(10001);
        _manager.AddReference(10001);
        _manager.AddReference(10001);

        _manager.CloseAllTunnels();

        Assert.False(_manager.HasTunnel(10001));
    }

    [Fact]
    public void CloseAllTunnels_OnEmptyManager_DoesNotThrow()
    {
        _manager.CloseAllTunnels();

        Assert.Empty(_manager.GetActiveTunnels());
    }

    // ── Events ────────────────────────────────────────────────────────

    [Fact]
    public void TunnelOpened_FiresOnRegister()
    {
        TunnelInfo? receivedInfo = null;
        _manager.TunnelOpened += info => receivedInfo = info;

        RegisterFake(10001);

        Assert.NotNull(receivedInfo);
        Assert.Equal(10001, receivedInfo.LocalPort);
    }

    [Fact]
    public void TunnelClosed_FiresOnForceClose()
    {
        int? closedPort = null;
        string? closedError = null;
        _manager.TunnelClosed += (port, error) =>
        {
            closedPort = port;
            closedError = error;
        };

        RegisterFake(10001);
        _manager.ForceCloseTunnel(10001);

        Assert.Equal(10001, closedPort);
        Assert.Null(closedError);
    }

    [Fact]
    public void TunnelClosed_FiresOnReleaseReference_WhenLastRef()
    {
        int? closedPort = null;
        _manager.TunnelClosed += (port, _) => closedPort = port;

        RegisterFake(10001);
        _manager.ReleaseReference(10001);

        Assert.Equal(10001, closedPort);
    }

    [Fact]
    public void TunnelClosed_DoesNotFire_WhenRefsRemain()
    {
        bool fired = false;
        _manager.TunnelClosed += (_, _) => fired = true;

        RegisterFake(10001);
        _manager.AddReference(10001);

        _manager.ReleaseReference(10001);

        Assert.False(fired);
    }

    [Fact]
    public void TunnelClosed_FiresForEachTunnel_OnCloseAll()
    {
        var closedPorts = new List<int>();
        _manager.TunnelClosed += (port, _) => closedPorts.Add(port);

        RegisterFake(10001);
        RegisterFake(10002);

        _manager.CloseAllTunnels();

        Assert.Contains(10001, closedPorts);
        Assert.Contains(10002, closedPorts);
    }

    [Fact]
    public void TunnelOpened_SubscriberThrows_DoesNotEscapeAndKeepsTunnelRegistered()
    {
        _manager.TunnelOpened += _ => throw new InvalidOperationException("Test subscriber failure.");

        Exception? exception = Record.Exception(() => RegisterFake(10001));

        Assert.Null(exception);
        Assert.True(_manager.HasTunnel(10001));
    }

    [Fact]
    public void TunnelClosed_SubscriberThrows_DoesNotEscapeAndRemovesTunnel()
    {
        _manager.TunnelClosed += (_, _) => throw new InvalidOperationException("Test subscriber failure.");
        RegisterFake(10001);

        Exception? exception = Record.Exception(() => _manager.ForceCloseTunnel(10001));

        Assert.Null(exception);
        Assert.False(_manager.HasTunnel(10001));
    }

    [Fact]
    public void ForwardedPortFailed_SubscriberThrows_DoesNotEscape()
    {
        var calls = 0;
        _manager.ForwardedPortFailed += _ =>
        {
            calls++;
            throw new InvalidOperationException("Test subscriber failure.");
        };

        Exception? exception = Record.Exception(() => _manager.RaiseForwardedPortFailed(
            new TunnelForwardedPortFailure(
                LocalPort: 10001,
                RemoteHost: "target.internal",
                RemotePort: 3389,
                OccurredAtUtc: DateTimeOffset.UtcNow)));

        Assert.Null(exception);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void ClassifyAndBuildFailureResult_WrappedHostKeyRejected_ReturnsNonReconnectableHostKeyMismatch()
    {
        var hostKeyRejected = new HostKeyRejectedException(
            "gw.example.com",
            22,
            "ssh-ed25519",
            "SHA256:NEW",
            "SHA256:OLD");
        var ex = new SshConnectionException("Connection refused", hostKeyRejected);
        var cleanupCalled = false;

        TunnelResult result = TunnelManager.ClassifyAndBuildFailureResult(
            ex,
            () => cleanupCalled = true,
            isChained: false);

        Assert.True(cleanupCalled);
        Assert.False(result.Success);
        Assert.Equal(SshFailureCode.HostKeyMismatch, result.FailureCode);
        Assert.False(SshReconnectPolicy.AllowsAutoReconnect(result.FailureCode!.Value));
    }

    [Theory]
    [InlineData(false, "Connection refused by remote host", SshFailureCode.NetworkRefused)]
    [InlineData(true, "Connection refused by remote host", SshFailureCode.NetworkRefused)]
    [InlineData(false, "Connection reset by peer", SshFailureCode.NetworkReset)]
    [InlineData(true, "Connection reset by peer", SshFailureCode.NetworkReset)]
    [InlineData(false, "SSH protocol version mismatch", SshFailureCode.ProtocolError)]
    [InlineData(true, "SSH protocol version mismatch", SshFailureCode.ProtocolError)]
    public void ClassifyAndBuildFailureResult_ConnectionFailure_IsIndependentOfChainShape(
        bool isChained,
        string message,
        SshFailureCode expectedCode)
    {
        SshConnectionException exception = new(message);
        int cleanupCalls = 0;

        TunnelResult result = TunnelManager.ClassifyAndBuildFailureResult(
            exception,
            () => cleanupCalls++,
            isChained);

        Assert.False(result.Success);
        Assert.Equal(expectedCode, result.FailureCode);
        Assert.Equal(1, cleanupCalls);
    }

    [Theory]
    [InlineData("Port forwarding for 'gw.example.net' port '8080' failed to start.")]
    [InlineData("PuTTY key file version 3 is not supported")]
    public void ClassifyAndBuildFailureResult_SshExceptionContainingPortSubstring_IsNotMisclassifiedAsPortInUse(
        string message)
    {
        int directCleanupCalls = 0;
        int chainedCleanupCalls = 0;

        TunnelResult directResult = TunnelManager.ClassifyAndBuildFailureResult(
            new SshException(message),
            () => directCleanupCalls++,
            isChained: false);
        TunnelResult chainedResult = TunnelManager.ClassifyAndBuildFailureResult(
            new SshException(message),
            () => chainedCleanupCalls++,
            isChained: true);

        Assert.NotEqual(SshFailureCode.PortInUse, directResult.FailureCode);
        Assert.Equal(directResult.FailureCode, chainedResult.FailureCode);
        Assert.Equal(1, directCleanupCalls);
        Assert.Equal(1, chainedCleanupCalls);
    }

    [Fact]
    public void ClassifyAndBuildFailureResult_SocketExceptionAddressAlreadyInUse_StillReturnsPortInUseInBothChainShapes()
    {
        int directCleanupCalls = 0;
        int chainedCleanupCalls = 0;

        TunnelResult directResult = TunnelManager.ClassifyAndBuildFailureResult(
            new SocketException((int)SocketError.AddressAlreadyInUse),
            () => directCleanupCalls++,
            isChained: false);
        TunnelResult chainedResult = TunnelManager.ClassifyAndBuildFailureResult(
            new SocketException((int)SocketError.AddressAlreadyInUse),
            () => chainedCleanupCalls++,
            isChained: true);

        Assert.Equal(SshFailureCode.PortInUse, directResult.FailureCode);
        Assert.Equal(SshFailureCode.PortInUse, chainedResult.FailureCode);
        Assert.Equal(1, directCleanupCalls);
        Assert.Equal(1, chainedCleanupCalls);
    }

    // ── Dispose ───────────────────────────────────────────────────────

    [Fact]
    public void Dispose_ClosesAllTunnels()
    {
        var handle = new FakeHandle();
        RegisterFake(10001, handle: handle);

        _manager.Dispose();

        Assert.True(handle.Disposed);
    }

    [Fact]
    public void Dispose_CalledTwice_DoesNotThrow()
    {
        var handle = new FakeHandle();
        RegisterFake(10001, handle: handle);

        _manager.Dispose();
        _manager.Dispose();

        Assert.Equal(1, handle.DisposeCount);
    }

    [Fact]
    public void Dispose_FiresTunnelClosedEvents()
    {
        var closedPorts = new List<int>();
        _manager.TunnelClosed += (port, _) => closedPorts.Add(port);

        RegisterFake(10001);
        RegisterFake(10002);

        _manager.Dispose();

        Assert.Contains(10001, closedPorts);
        Assert.Contains(10002, closedPorts);
    }

    [Fact]
    public void RegisterTunnelSession_AfterDispose_RejectsAndDisposesSession()
    {
        string alias = _manager.AllocateLoopbackAlias();
        var client = new RecordingSshClient();
        var port = new RecordingForwardedPortLocal();
        TunnelInfo info = MakeInfo(10001, localBindHost: alias);
        var session = new TunnelSession(client, port, info);
        _manager.Dispose();

        TunnelResult result = _manager.RegisterTunnelSession(session, info.LocalPort, info);

        Assert.False(result.Success);
        Assert.Equal(SshFailureCode.Cancelled, result.FailureCode);
        Assert.Equal(1, client.DisposeCount);
        Assert.Equal(1, port.DisposeCount);
        Assert.Equal((0, 0, 0, 0), _manager.GetRegistryCounts());
    }

    [Fact]
    public void Dispose_DoesNotHoldRegistryLockWhileDisposing()
    {
        var blockingHandle = new BlockingHandle();
        RegisterFake(10001, handle: blockingHandle);

        var dispose = new OffPoolRun(_manager.Dispose, "tunnel-manager-dispose");
        dispose.Start();
        Assert.True(blockingHandle.WaitForDisposeStarted(RegistryProbeTimeout));

        (int Active, int External, int References, int Reservations) counts = default;
        var probe = new OffPoolRun(() => counts = _manager.GetRegistryCounts(), "registry-counts-probe");
        probe.Start();

        try
        {
            Assert.True(
                probe.Join(RegistryProbeTimeout),
                "Reading registry counts did not complete while a tunnel dispose was in flight, "
                + "so the registry lock is held across dispose.");
            probe.ThrowIfFailed();
            Assert.Equal((0, 0, 0, 0), counts);
        }
        finally
        {
            blockingHandle.AllowDispose();
            Assert.True(dispose.Join(TeardownJoinTimeout));
            dispose.ThrowIfFailed();
        }
    }

    [Fact]
    public async Task Dispose_RacingActiveAndExternalRegistrations_DisposesEverySessionExactlyOnce()
    {
        const int registrationCount = 32;
        var start = new ManualResetEventSlim(false);
        var handles = Enumerable.Range(0, registrationCount)
            .Select(_ => new FakeHandle())
            .ToArray();
        var externalRegistrations = handles
            .Select((handle, index) =>
            {
                string alias = _manager.AllocateLoopbackAlias();
                return Task.Run(() =>
                {
                    start.Wait();
                    return _manager.TryRegisterExternalTunnelCore(
                        MakeInfo(20000 + (index % 16), localBindHost: alias),
                        handle,
                        () => true);
                });
            })
            .ToArray();
        var clients = Enumerable.Range(0, registrationCount)
            .Select(_ => new RecordingSshClient())
            .ToArray();
        var ports = Enumerable.Range(0, registrationCount)
            .Select(_ => new RecordingForwardedPortLocal())
            .ToArray();
        var activeRegistrations = clients
            .Select((client, index) =>
            {
                string alias = _manager.AllocateLoopbackAlias();
                TunnelInfo info = MakeInfo(20000 + (index % 16), localBindHost: alias);
                var session = new TunnelSession(client, ports[index], info);
                return Task.Run(() =>
                {
                    start.Wait();
                    return _manager.RegisterTunnelSession(session, info.LocalPort, info);
                });
            })
            .ToArray();
        Task disposeTask = Task.Run(() =>
        {
            start.Wait();
            _manager.Dispose();
        });

        start.Set();
        Task allTasks = Task.WhenAll(
            externalRegistrations
                .Cast<Task>()
                .Concat(activeRegistrations)
                .Append(disposeTask));
        // Await the real completion rather than racing it against a timer. The
        // registrations and the dispose are all queued on the thread pool, so a
        // timer race measures how fast the pool drains 33 work items, not whether
        // they complete correctly. This is the same defect the ForceCloseTunnel
        // probes had.
        await allTasks.WaitAsync(ConcurrentCompletionBackstop);
        Assert.Equal((0, 0, 0, 0), _manager.GetRegistryCounts());
        Assert.All(handles, handle => Assert.Equal(1, handle.DisposeCount));
        Assert.All(clients, client => Assert.Equal(1, client.DisposeCount));
        Assert.All(ports, port => Assert.Equal(1, port.DisposeCount));
    }

    [Fact]
    public async Task OpenTunnelAsync_DisposeDuringConnect_CancelsManagerLifetime()
    {
        var connectStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new RecordingSshClient();

        static Task<PinnedFingerprintVerifier> ResolvePinnedVerifier(
            SshConnectionParams connectionParams,
            string verificationHost,
            int verificationPort,
            HostKeyStore hostKeyStore,
            IHostKeyVerifier verifier,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(
                new PinnedFingerprintVerifier(verificationHost, verificationPort, "SHA256:test"));
        }

        SshClient CreateSshClient(SshConnectionParams connectionParams) => client;

        async Task ConnectSshClient(
            SshClient sshClient,
            string verificationHost,
            int verificationPort,
            PinnedFingerprintVerifier pinnedVerifier,
            CancellationToken cancellationToken,
            string cancelLogMessage)
        {
            connectStarted.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        using var manager = new TunnelManager(
            ResolvePinnedVerifier,
            CreateSshClient,
            ConnectSshClient);
        Task<TunnelResult> openTask = manager.OpenTunnelAsync(
            MakeSshParams(connectTimeout: TimeSpan.FromSeconds(30)),
            "target.internal",
            3389,
            10001,
            TestHostKeyStore(),
            TestHostKeyVerifier());

        await connectStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        manager.Dispose();
        TunnelResult result = await openTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(result.Success);
        Assert.Equal(SshFailureCode.Cancelled, result.FailureCode);
        Assert.Equal(1, client.DisposeCount);
        Assert.Equal((0, 0, 0, 0), manager.GetRegistryCounts());
    }

    [Fact]
    public void AllocateLoopbackAlias_AfterDispose_ThrowsObjectDisposed()
    {
        _manager.Dispose();

        Assert.Throws<ObjectDisposedException>(_manager.AllocateLoopbackAlias);
    }

    // ── AllocatePort ──────────────────────────────────────────────────

    [Fact]
    public void AllocatePort_WithZero_ReturnsEphemeralPort()
    {
        int port = _manager.AllocatePort(0);

        Assert.True(port > 0);
    }

    [Fact]
    public void AllocatePort_TrackedPort_ReturnsAlternative()
    {
        RegisterFake(10001);

        int port = _manager.AllocatePort(10001);

        // Should return a different port since 10001 is tracked
        Assert.NotEqual(10001, port);
        Assert.True(port > 0);
    }

    [Fact]
    public void AllocatePort_PreferredHeldByExternalProcess_FallsBackToEphemeral()
    {
        // Hold a loopback port so the bind probe inside AllocatePort fails
        // with AddressAlreadyInUse, exercising the SocketException fallback path.
        using var blocker = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        blocker.Start();
        var occupiedPort = ((System.Net.IPEndPoint)blocker.LocalEndpoint).Port;

        try
        {
            int port = _manager.AllocatePort(occupiedPort);

            Assert.NotEqual(occupiedPort, port);
            Assert.True(port > 0);
        }
        finally
        {
            blocker.Stop();
        }
    }

    // ── Loopback alias reservations ─────────────────────────────────

    [Fact]
    public void AllocateLoopbackAlias_StartsAtFirstAliasAndSkipsReservations()
    {
        string first = _manager.AllocateLoopbackAlias();
        string second = _manager.AllocateLoopbackAlias();

        Assert.Equal(LoopbackBinding.FormatAlias(LoopbackBinding.FirstAliasOctet), first);
        Assert.Equal(LoopbackBinding.FormatAlias(LoopbackBinding.FirstAliasOctet + 1), second);
    }

    [Fact]
    public void ReleaseLoopbackAliasReservation_AllowsAliasReuse()
    {
        string alias = _manager.AllocateLoopbackAlias();

        _manager.ReleaseLoopbackAliasReservation(alias);

        Assert.Equal(alias, _manager.AllocateLoopbackAlias());
    }

    [Fact]
    public void AllocateLoopbackAlias_SkipsAliasBoundByActiveExternalTunnel()
    {
        string alias = _manager.AllocateLoopbackAlias();
        Assert.True(_manager.TryRegisterExternalTunnel(
            MakeInfo(10001, localBindHost: alias),
            new FakeHandle(),
            () => true));

        string nextAlias = _manager.AllocateLoopbackAlias();

        Assert.NotEqual(alias, nextAlias);
    }

    [Fact]
    public void ReleaseReference_LastRefReleasesLoopbackAliasReservation()
    {
        string alias = _manager.AllocateLoopbackAlias();
        Assert.True(_manager.TryRegisterExternalTunnel(
            MakeInfo(10001, localBindHost: alias),
            new FakeHandle(),
            () => true));

        Assert.True(_manager.ReleaseReference(10001));

        Assert.Equal(alias, _manager.AllocateLoopbackAlias());
    }

    [Fact]
    public void ForceCloseTunnel_ReleasesLoopbackAliasReservation()
    {
        string alias = _manager.AllocateLoopbackAlias();
        Assert.True(_manager.TryRegisterExternalTunnel(
            MakeInfo(10001, localBindHost: alias),
            new FakeHandle(),
            () => true));

        _manager.ForceCloseTunnel(10001);

        Assert.Equal(alias, _manager.AllocateLoopbackAlias());
    }

    [Fact]
    public void TryRegisterExternalTunnel_NormalizesLocalBindHost()
    {
        Assert.True(_manager.TryRegisterExternalTunnel(
            MakeInfo(10001, localBindHost: "127.000.000.002"),
            new FakeHandle(),
            () => true));

        TunnelInfo? info = _manager.GetTunnel(10001);

        Assert.NotNull(info);
        Assert.Equal(LoopbackBinding.FormatAlias(2), info.LocalBindHost);
    }

    // ── Multiple tunnels on different ports ────────────────────────────

    [Fact]
    public void MultipleTunnels_TrackedIndependently()
    {
        RegisterFake(10001);
        RegisterFake(10002);

        _manager.ForceCloseTunnel(10001);

        Assert.False(_manager.HasTunnel(10001));
        Assert.True(_manager.HasTunnel(10002));
    }

    [Fact]
    public void RefCounting_IndependentPerPort()
    {
        RegisterFake(10001);
        RegisterFake(10002);

        _manager.AddReference(10001);

        // Release 10002 (1 ref) -> should close
        Assert.True(_manager.ReleaseReference(10002));
        Assert.False(_manager.HasTunnel(10002));

        // 10001 still has 2 refs
        Assert.True(_manager.HasTunnel(10001));
    }

    // ── OpenTunnelAsync characterization ─────────────────────────────

    [Fact]
    public async Task OpenTunnelAsync_PortAlreadyTracked_ReturnsPortInUseWithoutEvents()
    {
        var openedCount = 0;
        var closedCount = 0;
        _manager.TunnelOpened += _ => openedCount++;
        _manager.TunnelClosed += (_, _) => closedCount++;
        RegisterFake(10001);
        openedCount = 0;

        var result = await _manager.OpenTunnelAsync(
            MakeSshParams(),
            "target.internal",
            3389,
            10001,
            TestHostKeyStore(),
            TestHostKeyVerifier());

        Assert.False(result.Success);
        Assert.Null(result.Tunnel);
        Assert.Equal(SshFailureCode.PortInUse, result.FailureCode);
        Assert.Equal(TunnelMessageKeys.MessageKeyLocalPortInUse, result.MessageKey);
        Assert.Equal(10001, Assert.Single(result.MessageArguments));
        Assert.Equal(0, openedCount);
        Assert.Equal(0, closedCount);
    }

    [Fact]
    public async Task OpenTunnelAsync_CancelledBeforeConnect_ReturnsCancelledWithoutEvents()
    {
        var openedCount = 0;
        var closedCount = 0;
        _manager.TunnelOpened += _ => openedCount++;
        _manager.TunnelClosed += (_, _) => closedCount++;
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await _manager.OpenTunnelAsync(
            MakeSshParams(),
            "target.internal",
            3389,
            10001,
            TestHostKeyStore(),
            TestHostKeyVerifier(),
            cts.Token);

        Assert.False(result.Success);
        Assert.Null(result.Tunnel);
        Assert.Equal(SshFailureCode.Cancelled, result.FailureCode);
        Assert.Equal(TunnelMessageKeys.MessageKeyEstablishmentCancelled, result.MessageKey);
        Assert.Empty(result.MessageArguments);
        Assert.Equal(0, openedCount);
        Assert.Equal(0, closedCount);
        Assert.False(_manager.HasTunnel(10001));
    }

    // Removed: host-key store without verifier is enforced at compile time after C1 hardening.

    // ── OpenChainedTunnelAsync characterization ──────────────────────

    [Fact]
    public async Task OpenChainedTunnelAsync_EmptyChain_ReturnsUnknown()
    {
        var result = await _manager.OpenChainedTunnelAsync(
            [],
            "target.internal",
            3389,
            10001,
            TestHostKeyStore(),
            TestHostKeyVerifier());

        Assert.False(result.Success);
        Assert.Null(result.Tunnel);
        Assert.Equal(SshFailureCode.Unknown, result.FailureCode);
        Assert.Equal(TunnelMessageKeys.MessageKeyGatewayChainEmpty, result.MessageKey);
    }

    // Every other early return gave back the loopback alias the caller had reserved; this one kept
    // it out of the pool for the life of the process.
    [Fact]
    public async Task OpenChainedTunnelAsync_EmptyChain_GivesBackTheReservedAlias()
    {
        string alias = _manager.AllocateLoopbackAlias();

        await _manager.OpenChainedTunnelAsync(
            [],
            "target.internal",
            3389,
            10001,
            TestHostKeyStore(),
            TestHostKeyVerifier(),
            localBindHost: alias);

        Assert.Equal(0, _manager.GetRegistryCounts().Reservations);
    }

    [Fact]
    public async Task OpenChainedTunnelAsync_PortAlreadyTracked_ReturnsPortInUseWithoutEvents()
    {
        var openedCount = 0;
        var closedCount = 0;
        _manager.TunnelOpened += _ => openedCount++;
        _manager.TunnelClosed += (_, _) => closedCount++;
        RegisterFake(10001);
        openedCount = 0;

        var result = await _manager.OpenChainedTunnelAsync(
            [MakeSshParams("gateway1.example.com"), MakeSshParams("gateway2.example.com")],
            "target.internal",
            3389,
            10001,
            TestHostKeyStore(),
            TestHostKeyVerifier());

        Assert.False(result.Success);
        Assert.Null(result.Tunnel);
        Assert.Equal(SshFailureCode.PortInUse, result.FailureCode);
        Assert.Equal(TunnelMessageKeys.MessageKeyLocalPortInUse, result.MessageKey);
        Assert.Equal(10001, Assert.Single(result.MessageArguments));
        Assert.Equal(0, openedCount);
        Assert.Equal(0, closedCount);
    }

    [Fact]
    public async Task OpenChainedTunnelAsync_CancelledBeforeRootConnect_ReturnsChainedCancelledWithoutEvents()
    {
        var openedCount = 0;
        var closedCount = 0;
        _manager.TunnelOpened += _ => openedCount++;
        _manager.TunnelClosed += (_, _) => closedCount++;
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await _manager.OpenChainedTunnelAsync(
            [MakeSshParams("gateway1.example.com"), MakeSshParams("gateway2.example.com")],
            "target.internal",
            3389,
            10001,
            TestHostKeyStore(),
            TestHostKeyVerifier(),
            cts.Token);

        Assert.False(result.Success);
        Assert.Null(result.Tunnel);
        Assert.Equal(SshFailureCode.Cancelled, result.FailureCode);
        Assert.Equal(TunnelMessageKeys.MessageKeyChainedEstablishmentCancelled, result.MessageKey);
        Assert.Equal(0, openedCount);
        Assert.Equal(0, closedCount);
        Assert.False(_manager.HasTunnel(10001));
    }

    [Fact]
    public async Task OpenChainedTunnelAsync_SingleGateway_DelegatesToSingleHopBehavior()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await _manager.OpenChainedTunnelAsync(
            [MakeSshParams()],
            "target.internal",
            3389,
            10001,
            TestHostKeyStore(),
            TestHostKeyVerifier(),
            cts.Token);

        Assert.False(result.Success);
        Assert.Equal(SshFailureCode.Cancelled, result.FailureCode);
        Assert.Equal(TunnelMessageKeys.MessageKeyEstablishmentCancelled, result.MessageKey);
    }

    [Fact]
    public void TryRegisterExternalTunnel_Duplicate_DoesNotFireOpenOrCloseEvents()
    {
        var openedCount = 0;
        var closedCount = 0;
        _manager.TunnelOpened += _ => openedCount++;
        _manager.TunnelClosed += (_, _) => closedCount++;
        RegisterFake(10001);
        openedCount = 0;

        var result = RegisterFake(10001);

        Assert.False(result);
        Assert.Equal(0, openedCount);
        Assert.Equal(0, closedCount);
    }

    // ── OpenChainedTunnelAsync through every hop ─────────────────────
    //
    // A local forward only starts on a connected SSH session, so these used to stop at the first
    // hop. The harness stands in for the dial and for starting the forwards, and records what the
    // chain did, which is what a real server could not show: the order of the dials, the host
    // each hop's key was pinned to, and what was released when a hop failed.

    [Fact]
    public async Task OpenChainedTunnelAsync_ThreeHops_DialsEachHopThroughThePreviousOne()
    {
        ChainHarness harness = new();
        using TunnelManager manager = harness.CreateManager();

        TunnelResult result = await manager.OpenChainedTunnelAsync(
            ThreeHops(),
            "db.internal",
            5432,
            0,
            TestHostKeyStore(),
            TestHostKeyVerifier());

        Assert.True(result.Success, result.ErrorMessage);

        // The root is dialled directly; each later hop through the forward the previous hop opened.
        Assert.Equal(
            new (string, int)[] { ("bastion1.example", 22), ("127.0.0.1", 50000), ("127.0.0.1", 50001) },
            harness.Dials.Select(dial => (dial.Host, dial.Port)));

        // Every hop's key is pinned to the gateway it belongs to, never to the loopback forward it
        // is reached through: pinning 127.0.0.1 would accept any server behind any forward.
        Assert.Equal(
            new (string, int)[] { ("bastion1.example", 22), ("bastion2.example", 2222), ("bastion3.example", 22) },
            harness.Pins);
        Assert.Equal<(string, int)>(harness.Pins, harness.Dials.Select(dial => (dial.VerifyHost, dial.VerifyPort)));

        // Each forward is opened on the client of the hop before it, and the last one on the final hop.
        Assert.Equal(new[] { 0, 1, 2 }, harness.Forwards.Select(forward => harness.Clients.FindIndex(client => ReferenceEquals(client, forward.Client))));
        Assert.Equal(50002, result.Tunnel!.LocalPort);

        manager.Dispose();
        Assert.All(harness.Clients, client => Assert.Equal(1, client.DisposeCount));
    }

    [Fact]
    public async Task OpenChainedTunnelAsync_ThirdHopRefused_ReleasesEveryHopAndRegistersNothing()
    {
        ChainHarness harness = new() { FailingDial = 2 };
        using TunnelManager manager = harness.CreateManager();

        TunnelResult result = await manager.OpenChainedTunnelAsync(
            ThreeHops(),
            "db.internal",
            5432,
            0,
            TestHostKeyStore(),
            TestHostKeyVerifier());

        Assert.False(result.Success);
        Assert.Equal(SshFailureCode.NetworkRefused, result.FailureCode);
        Assert.Equal(3, harness.Clients.Count);
        Assert.All(harness.Clients, client => Assert.Equal(1, client.DisposeCount));
        Assert.Equal((0, 0, 0, 0), manager.GetRegistryCounts());
    }

    [Fact]
    public async Task OpenChainedTunnelAsync_CancelledBetweenHops_StopsDiallingAndReleasesWhatWasOpened()
    {
        using CancellationTokenSource cancellation = new();
        ChainHarness harness = new() { AfterDial = index => { if (index == 1) cancellation.Cancel(); } };
        using TunnelManager manager = harness.CreateManager();

        TunnelResult result = await manager.OpenChainedTunnelAsync(
            ThreeHops(),
            "db.internal",
            5432,
            0,
            TestHostKeyStore(),
            TestHostKeyVerifier(),
            cancellation.Token);

        Assert.False(result.Success);
        Assert.Equal(SshFailureCode.Cancelled, result.FailureCode);
        Assert.Equal(2, harness.Dials.Count);
        Assert.All(harness.Clients, client => Assert.Equal(1, client.DisposeCount));
        Assert.Equal((0, 0, 0, 0), manager.GetRegistryCounts());
    }

    // ── Dead tunnel detection ───────────────────────────────────────

    // A tunnel whose connection went stayed registered for good: it kept its port, the pane and
    // the badges called it healthy, and nobody was told. Proved against the mutant that never
    // detaches a dead tunnel: it stays registered and this goes red.
    [Fact]
    public void SweepDeadTunnels_ClosesATunnelWhoseConnectionWentAndSaysSo()
    {
        bool alive = true;
        FakeHandle handle = new();
        Assert.True(_manager.TryRegisterExternalTunnel(MakeInfo(45180), handle, () => alive, out long lease));
        List<int> closed = [];
        List<int> lost = [];
        _manager.TunnelClosed += (port, _) => closed.Add(port);
        _manager.TunnelLost += lost.Add;

        Assert.Equal(0, _manager.SweepDeadTunnels());
        alive = false;
        Assert.Equal(1, _manager.SweepDeadTunnels());

        Assert.False(_manager.HasTunnel(45180));
        Assert.True(handle.Disposed);
        Assert.Equal([45180], closed);
        Assert.Equal([45180], lost);

        // The holder still gives its lease back later; that must be harmless.
        Assert.False(_manager.ReleaseReference(45180, lease));
        Assert.Equal(0, _manager.SweepDeadTunnels());
    }

    // A tunnel carried by Plink raises no forwarded-port exception, so without this record the RDP
    // control retries a closed local port until its attempts run out.
    [Fact]
    public void SweepDeadTunnels_RecordsThatTheForwardedPortOfALostTunnelIsGone()
    {
        bool alive = true;
        Assert.True(_manager.TryRegisterExternalTunnel(MakeInfo(45182), new FakeHandle(), () => alive, out _));
        List<TunnelForwardedPortFailure> failures = [];
        _manager.ForwardedPortFailed += failures.Add;

        Assert.Equal(0, _manager.SweepDeadTunnels());
        alive = false;
        Assert.Equal(1, _manager.SweepDeadTunnels());

        TunnelForwardedPortFailure failure = Assert.Single(failures);
        Assert.Equal((45182, "target.internal", 3389), (failure.LocalPort, failure.RemoteHost, failure.RemotePort));
        Assert.True(failure.TunnelLost);
    }

    [Fact]
    public void SweepDeadTunnels_LeavesALiveTunnelAlone()
    {
        FakeHandle handle = new();
        Assert.True(RegisterFake(45181, handle, () => true));

        Assert.Equal(0, _manager.SweepDeadTunnels());

        Assert.True(_manager.HasTunnel(45181));
        Assert.False(handle.Disposed);
    }

    // A dead hop leaves the final client talking to a forward that no longer goes anywhere, so
    // the chain is closed even while its last client still reads as connected.
    [Fact]
    public async Task SweepDeadTunnels_ClosesAChainWhoseFirstHopWent()
    {
        ChainHarness harness = new();
        using TunnelManager manager = harness.CreateManager();
        TunnelResult result = await manager.OpenChainedTunnelAsync(
            ThreeHops(),
            "db.internal",
            5432,
            0,
            TestHostKeyStore(),
            TestHostKeyVerifier());
        Assert.True(result.Success, result.ErrorMessage);
        harness.Clients.ForEach(client => client.Connected = true);

        Assert.Equal(0, manager.SweepDeadTunnels());
        harness.Clients[0].Connected = false;
        Assert.Equal(1, manager.SweepDeadTunnels());

        Assert.False(manager.HasTunnel(result.Tunnel!.LocalPort));
        Assert.All(harness.Clients, client => Assert.Equal(1, client.DisposeCount));
    }

    [Fact]
    public async Task LivenessTimer_ClosesADeadTunnelWithoutBeingAsked()
    {
        using TunnelManager manager = new(
            (_, host, port, _, _, _) => Task.FromResult(new PinnedFingerprintVerifier(host, port, "SHA256:x")),
            _ => new RecordingSshClient(),
            (_, _, _, _, _, _) => Task.CompletedTask,
            (_, _, requested, _) => requested,
            TimeSpan.FromMilliseconds(50));
        Assert.True(manager.TryRegisterExternalTunnel(MakeInfo(45182), new FakeHandle(), () => false));

        DateTime deadline = DateTime.UtcNow + ConcurrentCompletionBackstop;
        while (manager.HasTunnel(45182) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.False(manager.HasTunnel(45182));
    }

    // A later hop is dialled through a loopback forward with parameters copied from its gateway.
    // The copy stopped at the timeout, so a hop needing a keyboard-interactive answer or a longer
    // sign-in wait only got one as the first hop of a chain.
    [Fact]
    public async Task OpenChainedTunnelAsync_ALaterHopKeepsItsOwnSignInSettings()
    {
        ChainHarness harness = new();
        using TunnelManager manager = harness.CreateManager();
        Func<string, string?> responder = _ => "123456";
        List<SshConnectionParams> hops = ThreeHops();
        hops[1] = new SshConnectionParams
        {
            Host = "bastion2.example",
            Port = 2222,
            Username = "ops",
            AuthenticationTimeout = TimeSpan.FromMinutes(3),
            KeepAliveIntervalSeconds = 7,
            KeyboardInteractiveResponder = responder
        };

        TunnelResult result = await manager.OpenChainedTunnelAsync(
            hops, "db.internal", 5432, 0, TestHostKeyStore(), TestHostKeyVerifier());

        Assert.True(result.Success, result.ErrorMessage);
        SshConnectionParams dialled = harness.CreatedParams[1];
        Assert.Equal("127.0.0.1", dialled.Host);
        Assert.Equal(TimeSpan.FromMinutes(3), dialled.AuthenticationTimeout);
        Assert.Equal(7, dialled.KeepAliveIntervalSeconds);
        Assert.Same(responder, dialled.KeyboardInteractiveResponder);
        Assert.Equal("bastion2.example", dialled.HostKeyVerificationHost);
        Assert.Equal(2222, dialled.HostKeyVerificationPort);
    }

    private static List<SshConnectionParams> ThreeHops() =>
    [
        MakeSshParams("bastion1.example", 22),
        MakeSshParams("bastion2.example", 2222),
        MakeSshParams("bastion3.example", 22),
    ];

    private sealed class ChainHarness
    {
        private int _nextBoundPort = 50000;

        public int? FailingDial { get; init; }

        public Action<int>? AfterDial { get; init; }

        public List<RecordingSshClient> Clients { get; } = [];

        public List<(string Host, int Port)> Pins { get; } = [];

        public List<(string Host, int Port, string VerifyHost, int VerifyPort)> Dials { get; } = [];

        public List<(SshClient Client, int RequestedPort)> Forwards { get; } = [];

        public List<string> ForwardTargets { get; } = [];

        private readonly Dictionary<SshClient, SshConnectionParams> _paramsByClient = [];

        public TunnelManager CreateManager() => new(Resolve, Create, Connect, StartForward);

        private Task<PinnedFingerprintVerifier> Resolve(
            SshConnectionParams connectionParams,
            string verificationHost,
            int verificationPort,
            HostKeyStore hostKeyStore,
            IHostKeyVerifier verifier,
            CancellationToken cancellationToken)
        {
            Pins.Add((verificationHost, verificationPort));
            return Task.FromResult(new PinnedFingerprintVerifier(
                verificationHost,
                verificationPort,
                "SHA256:" + verificationHost));
        }

        public List<SshConnectionParams> CreatedParams { get; } = [];

        private SshClient Create(SshConnectionParams connectionParams)
        {
            RecordingSshClient client = new();
            Clients.Add(client);
            CreatedParams.Add(connectionParams);
            _paramsByClient[client] = connectionParams;
            return client;
        }

        private Task Connect(
            SshClient client,
            string verificationHost,
            int verificationPort,
            PinnedFingerprintVerifier pinnedVerifier,
            CancellationToken cancellationToken,
            string cancelLogMessage)
        {
            SshConnectionParams dialled = _paramsByClient[client];
            int index = Dials.Count;
            Dials.Add((dialled.Host, dialled.Port, verificationHost, verificationPort));
            if (index == FailingDial)
            {
                throw new SshConnectionException("Connection refused by remote host");
            }

            AfterDial?.Invoke(index);
            return Task.CompletedTask;
        }

        private int StartForward(SshClient client, ForwardedPortLocal port, int requestedLocalPort, string logContext)
        {
            Forwards.Add((client, requestedLocalPort));
            ForwardTargets.Add(port.Host);
            return requestedLocalPort > 0 ? requestedLocalPort : _nextBoundPort++;
        }
    }

    // A bracketed IPv6 literal is how the address is written beside a port. The gateway is asked
    // for the address itself; the tunnel keeps the text it was asked for, which reuse compares.
    [Fact]
    public async Task OpenChainedTunnel_BracketedIpv6_AsksTheGatewaysForTheBareAddress()
    {
        ChainHarness harness = new();
        using TunnelManager manager = harness.CreateManager();

        TunnelResult result = await manager.OpenChainedTunnelAsync(
            [MakeSshParams("bastion1.example", 22), MakeSshParams("[2001:db8::2]", 22)],
            "[2001:db8::1]",
            3389,
            0,
            TestHostKeyStore(),
            TestHostKeyVerifier());

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(["2001:db8::2", "2001:db8::1"], harness.ForwardTargets);
        Assert.Equal("[2001:db8::1]", result.Tunnel!.RemoteHost);
    }

    // ── TunnelSession.Dispose ─────────────────────────────────────────

    [Fact]
    public void TunnelSession_Dispose_WhenIntermediateCleanupThrows_ContinuesWithRemainingResources()
    {
        RecordingForwardedPortLocal remainingIntermediatePort = new();
        ThrowingStopForwardedPortLocal throwingIntermediatePort = new();
        RecordingSshClient remainingIntermediateClient = new();
        ThrowingDisposeSshClient throwingIntermediateClient = new();
        RecordingSshClient finalClient = new();
        RecordingForwardedPortLocal finalPort = new();
        TunnelSession session = new(
            finalClient,
            finalPort,
            MakeInfo(10001),
            [remainingIntermediateClient, throwingIntermediateClient],
            [remainingIntermediatePort, throwingIntermediatePort]);

        Exception? exception = Record.Exception(session.Dispose);

        Assert.Null(exception);
        Assert.Equal(1, throwingIntermediatePort.StopCount);
        Assert.Equal(1, finalPort.DisposeCount);
        Assert.Equal(1, remainingIntermediatePort.DisposeCount);
        Assert.Equal(1, finalClient.DisposeCount);
        Assert.Equal(1, throwingIntermediateClient.DisposeCount);
        Assert.Equal(1, remainingIntermediateClient.DisposeCount);
    }

    // ── TunnelBuildContext.Cleanup ───────────────────────────────────

    [Fact]
    public void TunnelBuildContext_Cleanup_DisposesEveryIntermediateAndFinalResource()
    {
        TunnelManager.TunnelBuildContext context = new TunnelManager.TunnelBuildContext();
        SshClient firstIntermediateClient = new SshClient("127.0.0.1", "u", "p");
        SshClient secondIntermediateClient = new SshClient("127.0.0.1", "u", "p");
        SshClient finalClient = new SshClient("127.0.0.1", "u", "p");
        ForwardedPortLocal firstIntermediatePort = new ForwardedPortLocal("127.0.0.1", 0u, "remote.invalid", 22u);
        ForwardedPortLocal secondIntermediatePort = new ForwardedPortLocal("127.0.0.1", 0u, "remote.invalid", 22u);
        ForwardedPortLocal finalPort = new ForwardedPortLocal("127.0.0.1", 0u, "remote.invalid", 22u);

        context.IntermediateClients.Add(firstIntermediateClient);
        context.IntermediateClients.Add(secondIntermediateClient);
        context.IntermediatePorts.Add(firstIntermediatePort);
        context.IntermediatePorts.Add(secondIntermediatePort);
        context.FinalClient = finalClient;
        context.FinalPort = finalPort;

        Exception? cleanupException = Record.Exception(() => context.Cleanup());

        Assert.Null(cleanupException);
        Assert.Throws<ObjectDisposedException>(() => firstIntermediateClient.Connect());
        Assert.Throws<ObjectDisposedException>(() => secondIntermediateClient.Connect());
        Assert.Throws<ObjectDisposedException>(() => finalClient.Connect());
        Assert.Throws<ObjectDisposedException>(() => firstIntermediatePort.Start());
        Assert.Throws<ObjectDisposedException>(() => secondIntermediatePort.Start());
        Assert.Throws<ObjectDisposedException>(() => finalPort.Start());
    }

    [Fact]
    public void TunnelBuildContext_Cleanup_OnEmptyContext_DoesNotThrow()
    {
        TunnelManager.TunnelBuildContext context = new TunnelManager.TunnelBuildContext();

        Exception? cleanupException = Record.Exception(() => context.Cleanup());

        Assert.Null(cleanupException);
    }
}
