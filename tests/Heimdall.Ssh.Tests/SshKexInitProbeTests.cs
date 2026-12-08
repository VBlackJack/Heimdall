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

using System.Buffers.Binary;
using System.IO;
using System.Text;
using Heimdall.Ssh;

namespace Heimdall.Ssh.Tests;

public sealed class SshKexInitProbeTests
{
    [Fact]
    public void ParseKexInitPayload_ValidPayload_ExtractsAllEightNameLists()
    {
        using var ms = new MemoryStream();
        ms.WriteByte(20); // SSH_MSG_KEXINIT
        ms.Write(new byte[16]); // cookie

        WriteNameList(ms, "mlkem768x25519-sha256,curve25519-sha256,kex-strict-s-v00@openssh.com");
        WriteNameList(ms, "ssh-ed25519,rsa-sha2-512");
        WriteNameList(ms, "chacha20-poly1305@openssh.com,aes256-gcm@openssh.com");
        WriteNameList(ms, "chacha20-poly1305@openssh.com,aes256-gcm@openssh.com");
        WriteNameList(ms, "hmac-sha2-512-etm@openssh.com");
        WriteNameList(ms, "hmac-sha2-512-etm@openssh.com");
        WriteNameList(ms, "none,zlib@openssh.com");
        WriteNameList(ms, "none,zlib@openssh.com");

        var snap = SshKexInitProbe.ParseKexInitPayload("srv.local", 22, "SSH-2.0-OpenSSH_9.9", ms.ToArray());

        Assert.Equal("srv.local", snap.Host);
        Assert.Equal(22, snap.Port);
        Assert.Equal("SSH-2.0-OpenSSH_9.9", snap.ServerBanner);
        Assert.Equal(["mlkem768x25519-sha256", "curve25519-sha256", "kex-strict-s-v00@openssh.com"], snap.KeyExchange);
        Assert.Equal(["ssh-ed25519", "rsa-sha2-512"], snap.HostKeys);
        Assert.Equal(["hmac-sha2-512-etm@openssh.com"], snap.MacC2S);
        Assert.Equal(["none", "zlib@openssh.com"], snap.CompressionS2C);
    }

    [Fact]
    public void ParseKexInitPayload_WrongMessageTypeOrTruncated_ThrowsInvalidData()
    {
        byte[] wrongType = new byte[20];
        wrongType[0] = 21;
        Assert.Throws<InvalidDataException>(() =>
            SshKexInitProbe.ParseKexInitPayload("h", 22, "SSH-2.0-Test", wrongType));

        Assert.Throws<InvalidDataException>(() =>
            SshKexInitProbe.ParseKexInitPayload("h", 22, "SSH-2.0-Test", [20, 1, 2, 3]));
    }

    [Theory]
    [InlineData("SSH-1.5-OldServer", true)]
    [InlineData("SSH-1.3-OldServer", true)]
    [InlineData("SSH-1.99-OpenSSH_3.9", false)]
    [InlineData("SSH-2.0-OpenSSH_9.9", false)]
    public void IsSsh1OnlyBanner_OnlyFlagsProtocolOneWithoutTheSsh2CompatibleMarker(string banner, bool expected)
    {
        Assert.Equal(expected, SshKexInitProbe.IsSsh1OnlyBanner(banner));
    }

    [Fact]
    public async Task ProbeAsync_Ssh1OnlyServer_ReturnsTheBannerAndGradesFInsteadOfFailing()
    {
        using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        Task server = Task.Run(async () =>
        {
            using TcpClient client = await listener.AcceptTcpClientAsync();
            using NetworkStream stream = client.GetStream();
            byte[] banner = Encoding.ASCII.GetBytes("SSH-1.5-OldServer\r\n");
            await stream.WriteAsync(banner);
            await stream.FlushAsync();
            // An SSH-1 server then waits for the client banner or sends an SSH-1 packet; closing
            // here makes any attempt to read an SSH-2 KEXINIT fail.
        });

        var snap = await SshKexInitProbe.ProbeAsync(
            "127.0.0.1",
            port,
            displayHost: "legacy.corp",
            displayPort: 22,
            timeout: TimeSpan.FromSeconds(5));
        await server.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("legacy.corp", snap.Host);
        Assert.Equal(22, snap.Port);
        Assert.Equal("SSH-1.5-OldServer", snap.ServerBanner);
        Assert.Empty(snap.KeyExchange);
        Assert.Empty(snap.EncryptionC2S);

        var report = Heimdall.Core.Security.SshServerAuditEngine.Evaluate(snap);
        Assert.Equal(Heimdall.Core.Security.SshAuditGrade.F, report.Grade);
        Assert.Contains(report.Findings, f => f.Code == "SSH_PROTO_V1"
            && f.Severity == Heimdall.Core.Security.SshAuditFindingSeverity.Critical);
        Assert.False(report.IsAnssiCompliant);
    }

    private static void WriteNameList(Stream stream, string csv)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(csv);
        byte[] lenBuf = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lenBuf, (uint)bytes.Length);
        stream.Write(lenBuf);
        stream.Write(bytes);
    }
}
