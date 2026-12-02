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

using System.Net;
using System.Net.Sockets;
using System.Text;
using Heimdall.Terminal;

namespace Heimdall.Terminal.Tests;

public sealed class TerminalSessionLifecycleTests
{
    private const byte Iac = 255;
    private const byte Do = 253;
    private const byte Sb = 250;
    private const byte Se = 240;
    private const byte Naws = 31;
    private const int AnyAvailablePort = 0;
    private const int ListenBacklog = 1;

    [Fact]
    public async Task PipeModeSession_Dispose_TerminatesRunningProcess()
    {
        PipeModeSession session = new();
        await session.StartAsync(
            TerminalTestHelpers.ResolvePowerShellExecutable(),
            "-NoLogo -NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 60\"");
        int processId = Assert.IsType<int>(session.ProcessId);

        session.Dispose();

        TerminalTestHelpers.AssertProcessHasExited(processId);
    }

    [Fact]
    public async Task PipeModeSession_StartAsync_AfterFailedStart_CanBeRetried()
    {
        PipeModeSession session = new();

        await Assert.ThrowsAnyAsync<Exception>(() => session.StartAsync(
            Path.Combine(Path.GetTempPath(), $"heimdall_missing_{Guid.NewGuid():N}.exe"),
            string.Empty));

        await session.StartAsync(
            TerminalTestHelpers.ResolvePowerShellExecutable(),
            "-NoLogo -NoProfile -NonInteractive -Command \"exit 0\"");
        session.Dispose();
    }

    [Fact]
    public async Task TelnetSession_StartAsync_AfterFailedConnect_CanBeRetried()
    {
        // The port is held by a socket that is bound but not yet listening. Connections to such a
        // port are refused, and no other process can bind it, so the first connect fails every time
        // instead of depending on a port number that was released and might be taken meanwhile. The
        // same socket then starts listening for the retry, so the port is never free in between.
        using Socket reservation = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reservation.ExclusiveAddressUse = true;
        reservation.Bind(new IPEndPoint(IPAddress.Loopback, AnyAvailablePort));
        int port = ((IPEndPoint)reservation.LocalEndPoint!).Port;
        TelnetSession session = new(IPAddress.Loopback.ToString(), port, connectTimeoutMs: 250);

        await Assert.ThrowsAnyAsync<Exception>(() => session.StartAsync(string.Empty, string.Empty));

        reservation.Listen(ListenBacklog);
        Task<Socket> acceptTask = reservation.AcceptAsync();

        try
        {
            await session.StartAsync(string.Empty, string.Empty);
            using Socket acceptedClient = await acceptTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            session.Dispose();
        }
    }

    [Fact]
    public async Task PipeModeSession_DataReceivedSubscriberException_DoesNotStopReadLoop()
    {
        PipeModeSession session = new();
        TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int callbackCount = 0;
        long receivedByteCount = 0;
        int processExitNotificationCount = 0;
        int observedExitCode = int.MinValue;

        TaskCompletionSource<bool> firstLineSeen = new(TaskCreationOptions.RunContinuationsAsynchronously);
        session.DataReceived += data =>
        {
            Interlocked.Increment(ref callbackCount);
            Interlocked.Add(ref receivedByteCount, data.Length);

            // Signalled before the throw, so the caller can answer the child even though this
            // subscriber is about to fail - which is the situation under test.
            if (Encoding.UTF8.GetString(data.Span).Contains("first", StringComparison.Ordinal))
            {
                firstLineSeen.TrySetResult(true);
            }

            throw new InvalidOperationException("Test subscriber failure.");
        };
        session.ProcessExited += exitCode =>
        {
            Interlocked.Increment(ref processExitNotificationCount);
            Interlocked.Exchange(ref observedExitCode, exitCode);
            exited.TrySetResult(exitCode);
        };

        // Two lines that cannot arrive in one read, because the child cannot write the second
        // until this test has answered the first. Produced by the command processor rather than a
        // PowerShell host, whose cold start is what CI runs measured stalling past sixty seconds.
        await session.StartAsync(
            TerminalTestHelpers.ResolveExitCodeChildExecutable(),
            TerminalTestHelpers.BuildTwoStageOutputChildArguments("first", "second"));

        await TerminalTestHelpers.AwaitProcessEventAsync(firstLineSeen.Task, "FirstChildLine");
        session.Write(Encoding.UTF8.GetBytes("go\r\n"));

        TerminalTimeoutContext timeoutContext = new(
            "ProcessExited",
            () => session.ProcessId,
            () => session.IsRunning,
            () => Volatile.Read(ref callbackCount),
            () => Interlocked.Read(ref receivedByteCount),
            () => Volatile.Read(ref processExitNotificationCount),
            () => Volatile.Read(ref observedExitCode) == int.MinValue
                ? null
                : Volatile.Read(ref observedExitCode));
        int exitCode = await TerminalTestHelpers.AwaitProcessEventAsync(
            exited.Task,
            timeoutContext);
        session.Dispose();

        Assert.Equal(0, exitCode);
        Assert.True(callbackCount >= 2, $"Expected the read loop to survive the first subscriber exception, got {callbackCount} callback(s).");
    }

    [Fact]
    public async Task PipeModeSession_ProcessExitedSubscriberException_DoesNotSurfaceToCaller()
    {
        PipeModeSession session = new();
        TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int dataNotificationCount = 0;
        long receivedByteCount = 0;
        int processExitNotificationCount = 0;
        int observedExitCode = int.MinValue;

        session.DataReceived += data =>
        {
            Interlocked.Increment(ref dataNotificationCount);
            Interlocked.Add(ref receivedByteCount, data.Length);
        };
        session.ProcessExited += exitCode =>
        {
            Interlocked.Increment(ref processExitNotificationCount);
            Interlocked.Exchange(ref observedExitCode, exitCode);
            exited.TrySetResult(exitCode);
        };
        session.ProcessExited += _ => throw new InvalidOperationException("Test subscriber failure.");

        Exception? observedException = await Record.ExceptionAsync(async () =>
        {
            await session.StartAsync(
                TerminalTestHelpers.ResolveExitCodeChildExecutable(),
                TerminalTestHelpers.BuildExitCodeChildArguments(12));
            TerminalTimeoutContext timeoutContext = new(
                "ProcessExited",
                () => session.ProcessId,
                () => session.IsRunning,
                () => Volatile.Read(ref dataNotificationCount),
                () => Interlocked.Read(ref receivedByteCount),
                () => Volatile.Read(ref processExitNotificationCount),
                () => Volatile.Read(ref observedExitCode) == int.MinValue
                    ? null
                    : Volatile.Read(ref observedExitCode));
            int exitCode = await TerminalTestHelpers.AwaitProcessEventAsync(
                exited.Task,
                timeoutContext);
            Assert.Equal(12, exitCode);
            session.Dispose();
        });

        Assert.Null(observedException);
    }

    [Fact]
    public async Task TelnetSession_DataReceivedSubscriberException_DoesNotStopReadLoop()
    {
        int port = TerminalTestHelpers.ReserveLoopbackPort();
        TcpListener listener = new(IPAddress.Loopback, port);
        TelnetSession session = new(IPAddress.Loopback.ToString(), port, connectTimeoutMs: 1000);
        TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int callbackCount = 0;

        listener.Start();
        Task serverTask = SendTwoTelnetChunksAsync(listener);

        session.DataReceived += _ =>
        {
            Interlocked.Increment(ref callbackCount);
            throw new InvalidOperationException("Test subscriber failure.");
        };
        session.ProcessExited += exitCode => exited.TrySetResult(exitCode);

        try
        {
            await session.StartAsync(string.Empty, string.Empty);
            await serverTask.WaitAsync(TimeSpan.FromSeconds(10));
            int exitCode = await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(0, exitCode);
            Assert.True(callbackCount >= 2, $"Expected the read loop to survive the first subscriber exception, got {callbackCount} callback(s).");
        }
        finally
        {
            session.Dispose();
            listener.Stop();
        }
    }

    [Fact]
    public async Task TelnetSession_Parser_EscapedIacSplitByteByByte_EmitsSingleLiteralIac()
    {
        await AssertTelnetByteByByteAsync(
            new byte[] { Iac, Iac },
            new byte[] { Iac });
    }

    [Fact]
    public async Task TelnetSession_Parser_DoNawsSplitByteByByte_DoesNotLeakNegotiationBytes()
    {
        await AssertTelnetByteByByteAsync(
            new byte[] { Iac, Do, Naws, (byte)'X' },
            new byte[] { (byte)'X' });
    }

    [Fact]
    public async Task TelnetSession_Parser_BareTrailingIacThenData_DropsOnlyIac()
    {
        await AssertTelnetByteByByteAsync(
            new byte[] { Iac, (byte)'X' },
            new byte[] { (byte)'X' });
    }

    [Fact]
    public async Task TelnetSession_Parser_NawsSubnegotiationSplitByteByByte_DoesNotLeakSubnegotiationBytes()
    {
        await AssertTelnetByteByByteAsync(
            new byte[]
            {
                Iac,
                Sb,
                Naws,
                0x00,
                0x50,
                0x00,
                0x18,
                Iac,
                Se,
                (byte)'X'
            },
            new byte[] { (byte)'X' });
    }

    [Fact]
    public async Task TelnetSession_Parser_AsciiSplitByteByByte_EmitsBytesInOrder()
    {
        await AssertTelnetByteByByteAsync(
            Encoding.ASCII.GetBytes("hello"),
            Encoding.ASCII.GetBytes("hello"));
    }

    [Fact]
    public async Task TelnetSession_IsRunning_TracksReadLoopExit()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        TelnetSession session = new(IPAddress.Loopback.ToString(), port, connectTimeoutMs: 1000);
        TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        session.ProcessExited += exitCode => exited.TrySetResult(exitCode);

        // The server keeps the connection open until the test has observed the running
        // state, then closes it on a signal. This makes the read loop exit deterministic
        // rather than racing StartAsync, which would otherwise let the loop end before the
        // running state can be asserted.
        TaskCompletionSource closeServer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task serverTask = Task.Run(async () =>
        {
            using TcpClient client = await listener.AcceptTcpClientAsync();
            client.NoDelay = true;
            await using NetworkStream stream = client.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes("X"));
            await stream.FlushAsync();
            await closeServer.Task;
        });

        try
        {
            await session.StartAsync(string.Empty, string.Empty);

            // IsRunning flips true on a background read loop; await the real transition.
            await TerminalTestHelpers.WaitForConditionAsync(
                () => session.IsRunning,
                TimeSpan.FromSeconds(10),
                "Session did not report IsRunning after StartAsync.");

            // Release the server so it closes the connection and the read loop exits.
            closeServer.TrySetResult();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(10));
            await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));

            // Once the read loop has exited, IsRunning must flip back to false.
            await TerminalTestHelpers.WaitForConditionAsync(
                () => !session.IsRunning,
                TimeSpan.FromSeconds(10),
                "Session still reported IsRunning after the read loop exited.");
        }
        finally
        {
            closeServer.TrySetResult();
            session.Dispose();
            listener.Stop();
        }
    }

    private static async Task SendTwoTelnetChunksAsync(TcpListener listener)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync();
        await using NetworkStream stream = client.GetStream();

        byte[] first = Encoding.ASCII.GetBytes("first");
        byte[] second = Encoding.ASCII.GetBytes("second");

        await stream.WriteAsync(first);
        await stream.FlushAsync();
        await Task.Delay(300);
        await stream.WriteAsync(second);
        await stream.FlushAsync();
    }

    private static async Task AssertTelnetByteByByteAsync(byte[] serverBytes, byte[] expectedBytes)
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        TelnetSession session = new(IPAddress.Loopback.ToString(), port, connectTimeoutMs: 1000);
        List<byte> observed = new List<byte>();
        object observedLock = new object();
        TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

        session.DataReceived += data =>
        {
            lock (observedLock)
            {
                observed.AddRange(data.ToArray());
            }
        };
        session.ProcessExited += exitCode => exited.TrySetResult(exitCode);

        Task serverTask = TerminalTestHelpers.SendBytesOneAtATimeAsync(listener, serverBytes);

        // Names which wait ran out so a timeout does not read as an anonymous TimeoutException.
        static async Task WaitNamedAsync(Task task, string waitName)
        {
            try
            {
                await task.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (TimeoutException ex)
            {
                throw new TimeoutException(
                    $"The Telnet byte-by-byte test timed out after 10 s waiting for '{waitName}'.", ex);
            }
        }

        try
        {
            await session.StartAsync(string.Empty, string.Empty);
            await WaitNamedAsync(serverTask, "serverTask");
            await WaitNamedAsync(exited.Task, "exited");

            byte[] actual;
            lock (observedLock)
            {
                actual = observed.ToArray();
            }

            Assert.Equal(expectedBytes, actual);
        }
        finally
        {
            session.Dispose();
            listener.Stop();
        }
    }

}
