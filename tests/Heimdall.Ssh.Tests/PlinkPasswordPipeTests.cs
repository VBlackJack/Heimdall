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

using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Heimdall.Ssh.Plink;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// The password pipe hands the secret to the launcher process and to nobody else, exactly once,
/// and leaves nothing connectable behind.
/// </summary>
public sealed class PlinkPasswordPipeTests
{
    private const string Password = "p\u00e4ss w\u00f6rd:1";
    private const string PipeNamespace = @"\\.\pipe\";
    private static readonly TimeSpan LongTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Fact]
    public void TheNameIsTheFixedPrefixAndThirtyTwoLowerCaseHexCharacters()
    {
        using PlinkPasswordPipe pipe = PlinkPasswordPipe.Create(Password);

        Assert.Matches(new Regex("^heimdall-pw-[0-9a-f]{32}$"), pipe.Name);
        Assert.Equal(@"\\.\pipe\" + pipe.Name, pipe.PipePath);
    }

    [Fact]
    public void TwoPipesNeverShareAName()
    {
        using PlinkPasswordPipe first = PlinkPasswordPipe.Create(Password);
        using PlinkPasswordPipe second = PlinkPasswordPipe.Create(Password);

        Assert.NotEqual(first.Name, second.Name);
    }

    [Fact]
    public async Task TheMatchingProcessReadsTheExactBytesThenEndOfStream()
    {
        using PlinkPasswordPipe pipe = PlinkPasswordPipe.Create(Password);
        pipe.Serve(Environment.ProcessId, LongTimeout);

        byte[] received = await ReadAllAsync(pipe.Name);

        Assert.Equal(new UTF8Encoding(false).GetBytes(Password), received);
        Assert.NotEqual(0xEF, received[0]);
        Assert.NotEqual((byte)'\n', received[^1]);
    }

    [Fact]
    public async Task AProcessThatIsNotTheLauncherReadsNothing()
    {
        using PlinkPasswordPipe pipe = PlinkPasswordPipe.Create(Password);
        pipe.Serve(Environment.ProcessId + 1, LongTimeout);

        byte[] received = await ReadAllAsync(pipe.Name);

        Assert.Empty(received);
    }

    [Fact]
    public async Task AWrongClientNeverGetsASecondChance()
    {
        using PlinkPasswordPipe pipe = PlinkPasswordPipe.Create(Password);
        pipe.Serve(Environment.ProcessId + 1, LongTimeout);
        Assert.Empty(await ReadAllAsync(pipe.Name));

        await AssertNotConnectableAsync(pipe.Name);
    }

    [Fact]
    public async Task AnUnknownLauncherProcessClosesThePipeWithoutAWrite()
    {
        using PlinkPasswordPipe pipe = PlinkPasswordPipe.Create(Password);

        pipe.Serve(null, LongTimeout);

        await AssertNotConnectableAsync(pipe.Name);
    }

    [Fact]
    public async Task NoClientWithinTheTimeoutClosesThePipeUnwritten()
    {
        using PlinkPasswordPipe pipe = PlinkPasswordPipe.Create(Password);

        pipe.Serve(Environment.ProcessId, TimeSpan.FromMilliseconds(150));

        // Waited out well past the timeout before looking, so a pipe that only closes on a later
        // path cannot pass.
        await Task.Delay(TimeSpan.FromMilliseconds(2000));
        await AssertNotConnectableAsync(pipe.Name);
    }

    [Fact]
    public async Task ASecondClientIsRefusedOnceTheFirstHasBeenServed()
    {
        using PlinkPasswordPipe pipe = PlinkPasswordPipe.Create(Password);
        pipe.Serve(Environment.ProcessId, LongTimeout);
        Assert.NotEmpty(await ReadAllAsync(pipe.Name));

        await AssertNotConnectableAsync(pipe.Name);
    }

    [Fact]
    public void AnotherServerOfTheSameNameIsRefused()
    {
        using PlinkPasswordPipe pipe = PlinkPasswordPipe.Create(Password);

        Exception? refusal = Record.Exception(() =>
        {
            using NamedPipeServerStream squatter = NamedPipeServerStreamAcl.Create(
                pipe.Name,
                PipeDirection.Out,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.FirstPipeInstance,
                0,
                0,
                null);
        });

        Assert.True(refusal is UnauthorizedAccessException or IOException, refusal?.GetType().Name);
    }

    [Fact]
    public void NoSecondInstanceCanBeAddedToTheSamePipe()
    {
        using PlinkPasswordPipe pipe = PlinkPasswordPipe.Create(Password);

        // Asks for the instance count a looser pipe would have, so only a pipe that allows more
        // than one instance can accept it.
        Exception? refusal = Record.Exception(() =>
        {
            using NamedPipeServerStream second = new(
                pipe.Name,
                PipeDirection.Out,
                2,
                PipeTransmissionMode.Byte,
                PipeOptions.None);
        });

        Assert.NotNull(refusal);
    }

    [Fact]
    public void TheSecurityIsProtectedAllowsTheCurrentUserOnlyAndDeniesTheNetwork()
    {
        using PlinkPasswordPipe pipe = PlinkPasswordPipe.Create(Password);
        SecurityIdentifier me = WindowsIdentity.GetCurrent().User!;
        SecurityIdentifier network = new(WellKnownSidType.NetworkSid, null);

        using NamedPipeClientStream client = new(
            ".",
            pipe.Name,
            PipeAccessRights.ReadData | PipeAccessRights.ReadPermissions,
            PipeOptions.None,
            System.Security.Principal.TokenImpersonationLevel.None,
            HandleInheritability.None);
        client.Connect((int)Patience.TotalMilliseconds);
        PipeSecurity security = client.GetAccessControl();

        Assert.True(security.AreAccessRulesProtected);
        List<PipeAccessRule> rules = [.. security.GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<PipeAccessRule>()];
        Assert.Equal(2, rules.Count);
        PipeAccessRule allow = Assert.Single(rules, rule => rule.AccessControlType == AccessControlType.Allow);
        PipeAccessRule deny = Assert.Single(rules, rule => rule.AccessControlType == AccessControlType.Deny);
        Assert.Equal(me, allow.IdentityReference);
        Assert.Equal(network, deny.IdentityReference);
    }

    [Fact]
    public async Task DisposingTwiceIsHarmlessAndLeavesNothingConnectable()
    {
        PlinkPasswordPipe pipe = PlinkPasswordPipe.Create(Password);
        string name = pipe.Name;

        pipe.Dispose();
        pipe.Dispose();

        await AssertNotConnectableAsync(name);
    }

    [Fact]
    public async Task ServingAfterDisposeDoesNothing()
    {
        PlinkPasswordPipe pipe = PlinkPasswordPipe.Create(Password);
        string name = pipe.Name;
        pipe.Dispose();

        pipe.Serve(Environment.ProcessId, LongTimeout);

        await AssertNotConnectableAsync(name);
    }

    private static async Task<byte[]> ReadAllAsync(string name)
    {
        return await Task.Run(() =>
        {
            using NamedPipeClientStream client = new(".", name, PipeDirection.In);
            client.Connect((int)Patience.TotalMilliseconds);
            using MemoryStream buffer = new();
            client.CopyTo(buffer);
            return buffer.ToArray();
        }).WaitAsync(Patience);
    }

    private static async Task AssertNotConnectableAsync(string name)
    {
        // Never connects: a successful connect would itself occupy the single instance and make
        // every later attempt time out whatever the code under test does. The pipe namespace is
        // listed instead, so the name is only absent once the server end is really closed. The
        // close happens on a background task, hence the bounded poll.
        DateTime deadline = DateTime.UtcNow + Patience;
        while (DateTime.UtcNow < deadline)
        {
            if (!Directory.GetFiles(PipeNamespace).Any(path => path.EndsWith(name, StringComparison.Ordinal)))
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail("The pipe stayed open.");
    }
}
