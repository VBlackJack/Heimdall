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

using Heimdall.App.Services;
using Heimdall.App.Services.Handlers;
using Heimdall.App.Services.PostConnect;
using Heimdall.App.ViewModels;
using Heimdall.App.Views;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// The Reconnect of an SSH pane runs the profile's post-connect steps, as a tab does.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    private static ServerProfileDto ServerWithOneStep(TestHarness harness, bool approved)
    {
        ServerProfileDto server = harness.CreateServer("SSH");
        server.PostConnectSteps = [new PostConnectStep { Input = "echo ready", Enabled = true }];
        server.ExecutionConfirmed = approved;
        return server;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SshPaneReconnect_RunsThePostConnectSteps(bool automatic)
    {
        RecordingPostConnectRunner runner = new();
        using TestHarness harness = TestHarness.Create(postConnectRunner: runner);
        ServerProfileDto server = ServerWithOneStep(harness, approved: true);
        await harness.PersistServerAsync(server);
        (SessionTabViewModel tab, SessionPaneModel pane) = AddSplitSshTab(harness, server);
        harness.GetHandler("SSH").Result.SetResult(
            new ConnectionResult(true, null, new SshSessionResult(new SshShellSession())));

        RaiseHostReconnect(
            harness,
            tab,
            pane,
            automatic ? ReconnectRequestContext.Automatic(1, 3) : ReconnectRequestContext.Manual);

        await runner.Ran.Task.WaitAsync(TestTimeout);
        Assert.Equal(1, runner.Calls);
    }

    // The pane gets its steps when it is opened, so it is under the same account before and after
    // a reconnect. The user opened it: unapproved steps are asked for.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SplitWithAnSshServer_RunsThePostConnectStepsOnTheFirstOpen(bool approved)
    {
        RecordingPostConnectRunner runner = new();
        using TestHarness harness = TestHarness.Create(postConnectRunner: runner);
        ServerProfileDto server = ServerWithOneStep(harness, approved);
        await harness.PersistServerAsync(server);
        SessionTabViewModel tab = harness.Main.Connection.AddSession("steps-split", "Demo", "SSH");
        harness.GetHandler("SSH").Result.SetResult(
            new ConnectionResult(true, null, new SshSessionResult(new SshShellSession())));
        harness.DialogService.ConfirmResult = true;

        await harness.Main.Split.SplitSessionWithServerAsync(tab, server.Id, SplitOrientation.Vertical)
            .WaitAsync(TestTimeout);

        await runner.Ran.Task.WaitAsync(TestTimeout);
        Assert.Equal(1, runner.Calls);
        Assert.Equal(approved ? 0 : 1, harness.DialogService.ConfirmCallCount);
    }

    // An automatic reconnect never asks: unapproved steps are skipped, and the user is told.
    [Fact]
    public async Task AutomaticPaneReconnect_WithUnapprovedSteps_AsksNothingAndRunsNothing()
    {
        RecordingPostConnectRunner runner = new();
        using TestHarness harness = TestHarness.Create(postConnectRunner: runner);
        ServerProfileDto server = ServerWithOneStep(harness, approved: false);
        await harness.PersistServerAsync(server);
        (SessionTabViewModel tab, SessionPaneModel pane) = AddSplitSshTab(harness, server);
        harness.GetHandler("SSH").Result.SetResult(
            new ConnectionResult(true, null, new SshSessionResult(new SshShellSession())));
        string declined = harness.Main.GetLocalizer().Format(
            "StatusPostConnectDeclined",
            server.DisplayName);

        RaiseHostReconnect(harness, tab, pane, ReconnectRequestContext.Automatic(1, 3));

        await WaitUntilAsync(() => string.Equals(harness.Main.StatusText, declined, StringComparison.Ordinal));
        Assert.Equal(0, runner.Calls);
        Assert.Equal(0, harness.DialogService.ConfirmCallCount);
    }

    // The progress and its Cancel button belong to the tab: a pane that has no steps leaves them to
    // the pane whose commands are still being sent.
    [Fact]
    public async Task PaneWithoutSteps_LeavesTheRunningSequenceOfAnotherPaneShown()
    {
        HeldPostConnectRunner runner = new();
        using TestHarness harness = TestHarness.Create(postConnectRunner: runner);
        ServerProfileDto stepped = ServerWithOneStep(harness, approved: true);
        ServerProfileDto plain = harness.CreateServer("SSH");
        plain.Id = "plain-ssh";
        await harness.PersistServerAsync(stepped);
        await harness.PersistServerAsync(plain);
        SessionTabViewModel tab = harness.Main.Connection.AddSession("steps-shared", "Demo", "SSH");
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        ssh.Result.SetResult(SshConnected());
        await SplitWithAsync(harness, tab, stepped);
        await WaitUntilAsync(() => runner.Runs.Count == 1 && tab.IsPostConnectRunning);
        ssh.Reset();
        ssh.Result.SetResult(SshConnected());

        await SplitWithAsync(harness, tab, plain);
        await Task.Delay(300);

        Assert.True(tab.IsPostConnectRunning);
        Assert.True(tab.CancelPostConnectCommand.CanExecute(null));
    }

    // Two panes of one tab running their steps: the indicator stays until the last one ends.
    [Fact]
    public async Task TwoPaneSequences_KeepTheIndicatorUntilTheLastOneEnds()
    {
        (TestHarness harness, SessionTabViewModel tab, HeldPostConnectRunner runner) = await StartTwoSequencesAsync();
        using TestHarness owned = harness;

        runner.Runs[1].End.SetResult();
        await Task.Delay(300);

        Assert.True(tab.IsPostConnectRunning);
        runner.Runs[0].End.SetResult();
        await WaitUntilAsync(() => !tab.IsPostConnectRunning);
    }

    [Fact]
    public async Task CancelPostConnect_StopsEveryRunningSequenceOfTheTab()
    {
        (TestHarness harness, SessionTabViewModel tab, HeldPostConnectRunner runner) = await StartTwoSequencesAsync();
        using TestHarness owned = harness;

        tab.CancelPostConnectCommand.Execute(null);

        Assert.True(runner.Runs[0].Token.IsCancellationRequested);
        Assert.True(runner.Runs[1].Token.IsCancellationRequested);
    }

    private static async Task<(TestHarness, SessionTabViewModel, HeldPostConnectRunner)> StartTwoSequencesAsync()
    {
        HeldPostConnectRunner runner = new();
        TestHarness harness = TestHarness.Create(postConnectRunner: runner);
        ServerProfileDto server = ServerWithOneStep(harness, approved: true);
        await harness.PersistServerAsync(server);
        SessionTabViewModel tab = harness.Main.Connection.AddSession("steps-twice", "Demo", "SSH");
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        ssh.Result.SetResult(SshConnected());
        await SplitWithAsync(harness, tab, server);
        await WaitUntilAsync(() => runner.Runs.Count == 1);
        ssh.Reset();
        ssh.Result.SetResult(SshConnected());
        await SplitWithAsync(harness, tab, server);
        await WaitUntilAsync(() => runner.Runs.Count == 2);
        return (harness, tab, runner);
    }

    private static ConnectionResult SshConnected()
        => new(true, null, new SshSessionResult(new SshShellSession()));

    private static Task SplitWithAsync(TestHarness harness, SessionTabViewModel tab, ServerProfileDto server)
        => harness.Main.Split.SplitSessionWithServerAsync(tab, server.Id, SplitOrientation.Vertical)
            .WaitAsync(TestTimeout);

    /// <summary>A runner whose sequences last until the test ends them or they are cancelled.</summary>
    private sealed class HeldPostConnectRunner : IPostConnectSequenceRunner
    {
        public List<(CancellationToken Token, TaskCompletionSource End)> Runs { get; } = [];

        public async Task<PostConnectRunResult> RunAsync(
            IReadOnlyList<PostConnectStep> steps,
            Action<string> writeCallback,
            IProgress<PostConnectRunProgress>? progress,
            CancellationToken ct,
            IPostConnectStepResolver? resolver = null)
        {
            TaskCompletionSource end = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Runs.Add((ct, end));
            await end.Task.WaitAsync(ct);
            return new PostConnectRunResult();
        }
    }

    private sealed class RecordingPostConnectRunner : IPostConnectSequenceRunner
    {
        public int Calls { get; private set; }

        public TaskCompletionSource Ran { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<PostConnectRunResult> RunAsync(
            IReadOnlyList<PostConnectStep> steps,
            Action<string> writeCallback,
            IProgress<PostConnectRunProgress>? progress,
            CancellationToken ct,
            IPostConnectStepResolver? resolver = null)
        {
            Calls++;
            Ran.TrySetResult();
            return Task.FromResult(new PostConnectRunResult());
        }
    }
}
