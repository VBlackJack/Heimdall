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
using System.Runtime.CompilerServices;
using Heimdall.Core.Ssh;
using Heimdall.Ssh.Agents;
using Heimdall.Ssh.OpenSsh;
using Heimdall.Ssh.Pageant;

namespace Heimdall.Ssh.Tests;

/// <summary>
/// An agent that asks for confirmation is given time to be answered, and one that stays silent is reported as
/// an agent that did not answer.
/// </summary>
public sealed class SshAgentSignWaitTests
{
    // Longer than the five seconds the signature used to be given.
    private static readonly TimeSpan ConfirmationDelay = TimeSpan.FromSeconds(6);
    private const int ShortWaitMilliseconds = 200;
    private const int CollectionRounds = 5;
    private const int OrdinarySignWaitMilliseconds = 30_000;
    private const string NoAnswerKey = "ErrorSshAgentSignTimeout";
    private static readonly TimeSpan CancelledWait = TimeSpan.FromSeconds(15);

    private static readonly byte[] KeyBlob = OpenSshAgentProtocolTests.BuildKeyBlob("ssh-ed25519");

    [Fact]
    public async Task OpenSshOrdinaryKey_AnsweredAfterAConfirmation_Signs()
    {
        byte[] signature = OpenSshAgentProtocolTests.BuildSignatureBlob("ssh-ed25519", [6, 5, 4]);
        byte[] response = OpenSshAgentProtocol.BuildMessage(
            OpenSshAgentProtocol.SshAgentSignResponse,
            writer => writer.WriteString(signature));
        string pipeName = NewPipeName();
        await using NamedPipeServerStream server = CreateServer(pipeName);
        Task serving = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            _ = await server.ReadAsync(new byte[4096]);
            await Task.Delay(ConfirmationDelay);
            await server.WriteAsync(response);
            await server.FlushAsync();
        });
        var key = new OpenSshAgentKey(new OpenSshPipeAgent(pipeName), KeyBlob, "test", "ssh-ed25519");

        byte[] signed = key.Sign([1, 2, 3], SshAgentSignFlags.None);
        await serving;

        Assert.Equal(signature, signed);
    }

    [Fact]
    public async Task OpenSshSilentAgent_IsReportedAsNotAnswering()
    {
        string pipeName = NewPipeName();
        await using NamedPipeServerStream server = CreateServer(pipeName);
        Task accepted = server.WaitForConnectionAsync();
        var key = new OpenSshAgentKey(new OpenSshPipeAgent(pipeName), KeyBlob, "test", "ssh-ed25519");

        Exception? failure = Record.Exception(
            () => key.Sign([1, 2, 3], SshAgentSignFlags.None, ShortWaitMilliseconds));
        await accepted.WaitAsync(CancelledWait);

        AssertNotAnswering(failure);
    }

    [Fact]
    public void PageantOrdinaryKey_IsGivenTheConfirmationWait()
    {
        var client = new RecordingPageant();
        PageantAgentKey key = PageantKeyOver(client);

        key.Sign([1, 2, 3], SshAgentSignFlags.None);

        Assert.Equal((uint)OrdinarySignWaitMilliseconds, client.TimeoutMilliseconds);
        Assert.True(client.AllowInteractiveWait);
    }

    [Fact]
    public void PageantSilentAgent_IsReportedAsNotAnswering()
    {
        PageantAgentKey key = PageantKeyOver(new RecordingPageant { Failure = new TimeoutException("no answer") });

        AssertNotAnswering(Record.Exception(() => key.Sign([1, 2, 3], SshAgentSignFlags.None)));
    }

    [Fact]
    public async Task CancellingTheConnect_EndsTheWaitForASilentOpenSshAgent()
    {
        string pipeName = NewPipeName();
        await using NamedPipeServerStream server = CreateServer(pipeName);
        Task accepted = server.WaitForConnectionAsync();
        var key = new OpenSshAgentKey(new OpenSshPipeAgent(pipeName), KeyBlob, "test", "ssh-ed25519");

        Exception? failure = await SignDuringACancelledConnectAsync(key, accepted);

        Assert.IsAssignableFrom<OperationCanceledException>(failure);
    }

    [Fact]
    public async Task CancellingTheConnect_StopsWaitingForPageant()
    {
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        PageantAgentKey key = PageantKeyOver(new RecordingPageant { Block = release, Entered = entered });

        Exception? failure = await SignDuringACancelledConnectAsync(
            key, Task.Run(() => entered.Wait(CancelledWait)));

        // Still blocked: the signature was abandoned, not answered.
        Assert.False(release.IsSet);
        release.Set();
        Assert.IsAssignableFrom<OperationCanceledException>(failure);
    }

    [Fact]
    public async Task ACancelledPageantWait_LeavesNoUnobservedFailure()
    {
        string marker = Guid.NewGuid().ToString("N");
        bool unobserved = false;
        EventHandler<UnobservedTaskExceptionEventArgs> watch = (_, args) =>
        {
            if (args.Exception.ToString().Contains(marker, StringComparison.Ordinal))
            {
                unobserved = true;
            }
        };
        TaskScheduler.UnobservedTaskException += watch;
        try
        {
            await AbandonAFailingSignatureAsync(marker);
            for (int i = 0; i < CollectionRounds; i++)
            {
                await Task.Delay(ShortWaitMilliseconds);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Assert.False(unobserved);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= watch;
        }
    }

    // Kept out of line so nothing of the abandoned worker stays reachable from the test's frame.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task AbandonAFailingSignatureAsync(string marker)
    {
        var release = new ManualResetEventSlim();
        var entered = new ManualResetEventSlim();
        PageantAgentKey key = PageantKeyOver(new RecordingPageant
        {
            Block = release,
            Entered = entered,
            Failure = new InvalidOperationException(marker)
        });

        _ = await SignDuringACancelledConnectAsync(key, Task.Run(() => entered.Wait(CancelledWait)));
        release.Set();
    }

    // Cancels once the agent has been reached, so the cancel cannot come before the request.
    private static async Task<Exception?> SignDuringACancelledConnectAsync(ISshAgentKey key, Task reached)
    {
        var algorithm = new SshAgentHostAlgorithm("ssh-ed25519", key);
        using var cancellation = new CancellationTokenSource();
        SshAgentSignCancellation.Current = cancellation.Token;
        try
        {
            Task<Exception?> signing = Task.Run<Exception?>(() => Record.Exception(() => algorithm.Sign([1, 2, 3])));
            await reached.WaitAsync(CancelledWait);
            cancellation.Cancel();

            // Well under the signing wait: only the cancellation can end it in time.
            Task first = await Task.WhenAny(signing, Task.Delay(CancelledWait));
            Assert.True(ReferenceEquals(first, signing), "The signature was still waited for after the cancel.");
            return await signing;
        }
        finally
        {
            SshAgentSignCancellation.Current = CancellationToken.None;
        }
    }

    private static void AssertNotAnswering(Exception? failure)
    {
        Assert.IsAssignableFrom<TimeoutException>(failure);

        SshFailureInfo classified = FailureClassifier.Classify(failure!);

        Assert.Equal(SshFailureCode.AuthTimeout, classified.Code);
        Assert.Equal(
            NoAnswerKey,
            FailureClassifier.FormatMessage(classified, static key => key));
    }

    private static PageantAgentKey PageantKeyOver(IPageantClient client) =>
        new(new PageantKey(KeyBlob, "test", "ssh-ed25519"), () => client);

    private static string NewPipeName() => $"heimdall-sign-wait-{Guid.NewGuid():N}";

    private static NamedPipeServerStream CreateServer(string pipeName) => new(
        pipeName,
        PipeDirection.InOut,
        maxNumberOfServerInstances: 1,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous);

    private sealed class RecordingPageant : IPageantClient
    {
        public uint TimeoutMilliseconds { get; private set; }

        public bool AllowInteractiveWait { get; private set; }

        public Exception? Failure { get; init; }

        public ManualResetEventSlim? Block { get; init; }

        public ManualResetEventSlim? Entered { get; init; }

        public byte[] SignData(byte[] keyBlob, byte[] data, uint flags = 0) =>
            Failure is null ? [1] : throw Failure;

        public byte[] SignData(byte[] keyBlob, byte[] data, uint flags, uint timeoutMilliseconds, bool allowInteractiveWait)
        {
            TimeoutMilliseconds = timeoutMilliseconds;
            AllowInteractiveWait = allowInteractiveWait;
            Entered?.Set();
            Block?.Wait(TimeSpan.FromSeconds(60));
            return SignData(keyBlob, data, flags);
        }
    }
}
