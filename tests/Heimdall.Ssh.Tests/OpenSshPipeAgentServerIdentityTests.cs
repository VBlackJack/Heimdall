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
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Heimdall.Ssh.OpenSsh;

namespace Heimdall.Ssh.Tests;

public sealed class OpenSshPipeAgentServerIdentityTests
{
    private static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(60);

    [Fact]
    public void IsTrustedAgentPipeOwner_AcceptsOnlyLocalSystemAdministratorsAndCurrentUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var current = identity.User!;
        var anotherUser = new SecurityIdentifier("S-1-5-21-1111111111-2222222222-3333333333-1001");

        Assert.True(OpenSshPipeAgent.IsTrustedAgentPipeOwner(new SecurityIdentifier("S-1-5-18"), current));
        Assert.True(OpenSshPipeAgent.IsTrustedAgentPipeOwner(new SecurityIdentifier("S-1-5-32-544"), current));
        Assert.True(OpenSshPipeAgent.IsTrustedAgentPipeOwner(current, current));

        Assert.False(OpenSshPipeAgent.IsTrustedAgentPipeOwner(anotherUser, current));
        Assert.False(OpenSshPipeAgent.IsTrustedAgentPipeOwner(new SecurityIdentifier("S-1-5-20"), current));
        Assert.False(OpenSshPipeAgent.IsTrustedAgentPipeOwner(new SecurityIdentifier("S-1-5-19"), current));
        Assert.False(OpenSshPipeAgent.IsTrustedAgentPipeOwner(new SecurityIdentifier("S-1-1-0"), current));
    }

    [Fact]
    public async Task GetIdentities_WhenServerPipeIsOwnedByCurrentUser_RoundTrips()
    {
        var pipeName = $"heimdall-test-{Guid.NewGuid():N}";
        var keyBlob = OpenSshAgentProtocolTests.BuildKeyBlob("ssh-rsa");
        var response = BuildIdentitiesAnswer(keyBlob, "rsa@test");
        var serverTask = Task.Run(async () =>
        {
            await using var server = CreateCurrentUserOwnedServer(pipeName);
            using var cts = new CancellationTokenSource(ServerTimeout);
            await server.WaitForConnectionAsync(cts.Token).ConfigureAwait(false);
            ReadFramedMessage(server);
            await server.WriteAsync(response, cts.Token).ConfigureAwait(false);
            await server.FlushAsync(cts.Token).ConfigureAwait(false);
        });
        var agent = new OpenSshPipeAgent(pipeName, availabilityTimeoutMs: 30000, requestTimeoutMs: 30000);

        var identities = agent.GetIdentities();
        await serverTask;

        var identity = Assert.Single(identities);
        Assert.Equal("rsa@test", identity.Comment);
        Assert.Equal(keyBlob, identity.PublicKeyBlob);
    }

    [Fact]
    public async Task IsAvailable_WhenServerPipeIsOwnedByCurrentUser_ReturnsTrue()
    {
        var pipeName = $"heimdall-test-{Guid.NewGuid():N}";
        await using var server = CreateCurrentUserOwnedServer(pipeName);
        using var cts = new CancellationTokenSource(ServerTimeout);

        // The wait is registered before the client probes: IsAvailable connects and closes at once,
        // and a client gone before the server waits fails the wait with "The pipe is being closed".
        var connected = server.WaitForConnectionAsync(cts.Token);
        var agent = new OpenSshPipeAgent(pipeName, availabilityTimeoutMs: 30000, requestTimeoutMs: 30000);

        var available = agent.IsAvailable();

        // Before the server waits: a probe that never connected would otherwise wait out the timeout.
        Assert.True(available);
        await connected;

        // Returns 0 once the client has closed its end.
        _ = await server.ReadAsync(new byte[1], cts.Token);
    }

    [Fact]
    public async Task Client_ConnectsAtIdentificationLevel_SoTheServerCannotImpersonate()
    {
        var pipeName = $"heimdall-test-{Guid.NewGuid():N}";
        var response = BuildIdentitiesAnswer(OpenSshAgentProtocolTests.BuildKeyBlob("ssh-rsa"), "rsa@test");
        TokenImpersonationLevel observedLevel = TokenImpersonationLevel.None;
        var serverTask = Task.Run(async () =>
        {
            await using var server = CreateCurrentUserOwnedServer(pipeName);
            using var cts = new CancellationTokenSource(ServerTimeout);
            await server.WaitForConnectionAsync(cts.Token).ConfigureAwait(false);
            ReadFramedMessage(server);
            server.RunAsClient(() =>
            {
                using var impersonated = WindowsIdentity.GetCurrent(true);
                observedLevel = impersonated!.ImpersonationLevel;
            });
            await server.WriteAsync(response, cts.Token).ConfigureAwait(false);
            await server.FlushAsync(cts.Token).ConfigureAwait(false);
        });
        var agent = new OpenSshPipeAgent(pipeName, availabilityTimeoutMs: 30000, requestTimeoutMs: 30000);

        agent.GetIdentities();
        await serverTask;

        Assert.Equal(TokenImpersonationLevel.Identification, observedLevel);
    }

    private static byte[] BuildIdentitiesAnswer(byte[] keyBlob, string comment)
    {
        return OpenSshAgentProtocol.BuildMessage(
            OpenSshAgentProtocol.SshAgentIdentitiesAnswer,
            writer =>
            {
                writer.WriteUInt32(1);
                writer.WriteString(keyBlob);
                writer.WriteUtf8String(comment);
            });
    }

    private static NamedPipeServerStream CreateCurrentUserOwnedServer(string pipeName)
    {
        // The owner is set explicitly so the current-user branch is exercised even when the test host is elevated
        // (an elevated process would otherwise own the pipe as BUILTIN\Administrators).
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!;
        var security = new PipeSecurity();
        security.SetOwner(user);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 0,
            outBufferSize: 0,
            security);
    }

    private static byte[] ReadFramedMessage(Stream stream)
    {
        var lengthBytes = ReadExact(stream, sizeof(uint));
        var length = BinaryPrimitives.ReadUInt32BigEndian(lengthBytes);
        var payload = ReadExact(stream, (int)length);
        var message = new byte[sizeof(uint) + payload.Length];
        lengthBytes.CopyTo(message.AsSpan(0, sizeof(uint)));
        payload.CopyTo(message.AsSpan(sizeof(uint)));
        return message;
    }

    private static byte[] ReadExact(Stream stream, int length)
    {
        var buffer = new byte[length];
        var offset = 0;
        while (offset < length)
        {
            var read = stream.Read(buffer, offset, length - offset);
            if (read == 0)
            {
                throw new EndOfStreamException("Pipe closed before the expected bytes were read.");
            }

            offset += read;
        }

        return buffer;
    }
}
