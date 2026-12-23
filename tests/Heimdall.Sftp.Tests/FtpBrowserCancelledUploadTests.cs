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
using FluentFTP.Exceptions;
using Heimdall.Sftp;

namespace Heimdall.Sftp.Tests;

/// <summary>
/// A server can answer errors for a moment after an upload is cut, so the temporary file of a
/// cancelled upload is removed with a few attempts. Any other failed upload keeps one attempt.
/// In the collection that serializes the tests re-pointing the global logger.
/// </summary>
[Collection(SftpPreflightLogCollection.Name)]
public sealed class FtpBrowserCancelledUploadTests : IDisposable
{
    private const string Destination = "/parent/data.bin";
    private const int PayloadBytes = 16 * 1024 * 1024;
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ShortDisconnectBound = TimeSpan.FromMilliseconds(10);

    /// <summary>Longer than the backstop: only the end of the rollback can let Disconnect through.</summary>
    private static readonly TimeSpan LongRollbackBound = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DisconnectHeadStart = TimeSpan.FromMilliseconds(200);

    private readonly string _localPath = Path.Combine(Path.GetTempPath(), $"heimdall-ftp-cancel-{Guid.NewGuid():N}.bin");

    public FtpBrowserCancelledUploadTests()
    {
        File.WriteAllBytes(_localPath, new byte[PayloadBytes]);
    }

    public void Dispose() => File.Delete(_localPath);

    [Fact]
    public async Task ACancelledUpload_RemovesItsTemporaryFileOnceTheServerAnswersAgain()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions { KeepCutUpload = true, SizeErrorsAfterStor = 2 });
        server.AddFile(Destination, "original");
        using FtpBrowser browser = await ConnectAsync(server);
        using CancellationTokenSource cancellation = new();
        browser.TransferProgress += _ => cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => browser.UploadFileAsync(_localPath, Destination, cancellation.Token).WaitAsync(Backstop));

        string temporary = TemporaryPath(server);
        Assert.False(server.Exists(temporary), string.Join(" | ", server.Commands));
        Assert.True(server.Exists(Destination));
        Assert.DoesNotContain(
            server.Commands,
            line => line == "DELE " + Destination || line == "RNFR " + Destination || line == "STOR " + Destination);
    }

    [Fact]
    public async Task ADisconnectDuringTheRollback_WaitsForItToRemoveTheTemporaryFile()
    {
        FtpBrowser? browser = null;
        Thread? disconnect = null;
        bool stored = false;
        using ScriptedFtpServer server = new(new ScriptedFtpOptions
        {
            KeepCutUpload = true,
            OnCommand = line =>
            {
                stored |= line.StartsWith("STOR ", StringComparison.Ordinal);
                if (stored && disconnect is null && line.StartsWith("SIZE ", StringComparison.Ordinal))
                {
                    // The rollback holds the lock. A disconnect that does not wait for it has
                    // the time to tear the client down before this command is answered.
                    disconnect = new Thread(() => browser!.Disconnect()) { IsBackground = true };
                    disconnect.Start();
                    disconnect.Join(DisconnectHeadStart);
                }
            },
        });
        server.AddFile(Destination, "original");
        using FtpBrowser connected = new(ShortDisconnectBound, LongRollbackBound);
        browser = connected;
        await connected.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);
        using CancellationTokenSource cancellation = new();
        connected.TransferProgress += _ => cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => connected.UploadFileAsync(_localPath, Destination, cancellation.Token).WaitAsync(Backstop));

        Assert.NotNull(disconnect);
        Assert.True(disconnect.Join(Backstop));
        string temporary = TemporaryPath(server);
        Assert.Contains("DELE " + temporary, server.Commands);
        Assert.False(server.Exists(temporary));
        Assert.True(server.Exists(Destination));
        Assert.DoesNotContain("DELE " + Destination, server.Commands);
        Assert.False(connected.IsConnected);
    }

    [Fact]
    public async Task ACancelledUploadOnADeadConnection_GivesUpItsRollbackAtOnce()
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions { KeepCutUpload = true, DieAfterCutStor = true });
        server.AddDirectory("/parent");
        using FtpBrowser browser = await ConnectAsync(server);
        using CancellationTokenSource cancellation = new();
        browser.TransferProgress += _ => cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => browser.UploadFileAsync(_localPath, Destination, cancellation.Token).WaitAsync(Backstop));

        Assert.InRange(server.RefusedConnections, 0, 1);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task AFailedUploadThatWasNotCancelled_TriesItsRollbackOnce(int sizeErrors, bool leftBehind)
    {
        using ScriptedFtpServer server = new(new ScriptedFtpOptions
        {
            RefuseStorCompletion = true,
            SizeErrorsAfterStor = sizeErrors,
        });
        server.AddDirectory("/parent");
        using FtpBrowser browser = await ConnectAsync(server);

        await Assert.ThrowsAsync<IOException>(
            () => browser.UploadFileAsync(_localPath, Destination).WaitAsync(Backstop));

        string temporary = TemporaryPath(server);
        int stored = server.Commands.ToList().IndexOf("STOR " + temporary);
        Assert.Equal(1, server.Commands.Skip(stored).Count(line => line == "SIZE " + temporary));
        Assert.Equal(leftBehind, server.Exists(temporary));
    }

    private static string TemporaryPath(ScriptedFtpServer server)
        => server.Commands.First(line => line.StartsWith("STOR ", StringComparison.Ordinal))["STOR ".Length..];

    private static async Task<FtpBrowser> ConnectAsync(ScriptedFtpServer server)
    {
        FtpBrowser browser = new();
        await browser.ConnectAsync(IPAddress.Loopback.ToString(), server.Port, "operator", "secret", passiveMode: true, useSsl: false)
            .WaitAsync(Backstop);
        return browser;
    }
}
