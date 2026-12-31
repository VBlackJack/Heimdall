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
using Heimdall.App.ViewModels;
using Heimdall.App.Views;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;
using Heimdall.Core.SessionDiagnostics;

namespace Heimdall.App.Tests;

/// <summary>
/// The Windows Hello gate applies to a split with a server and to every pane reconnect, as it does
/// to a tab.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    private static async Task RequireWindowsHelloAsync(TestHarness harness)
    {
        AppSettings settings = await harness.Main.ConfigManager.LoadSettingsAsync();
        settings.RequireWindowsHelloOnConnect = true;
        settings.WindowsHelloGraceMinutes = 0;
        await harness.Main.ConfigManager.SaveSettingsAsync(settings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SplitWithAServer_AsksWindowsHelloBeforeItConnects(bool verified)
    {
        RecordingWindowsHello hello = new(verified);
        using TestHarness harness = TestHarness.Create(windowsHello: hello);
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        await RequireWindowsHelloAsync(harness);
        SessionTabViewModel tab = harness.Main.Connection.AddSession("hello-split", "Demo", "SSH");
        object root = tab.RootContent;
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        ssh.Result.SetResult(SuccessWithTerminalSession());

        await harness.Main.Split.SplitSessionWithServerAsync(tab, server.Id, SplitOrientation.Vertical)
            .WaitAsync(TestTimeout);

        Assert.Equal(1, hello.VerifyCalls);
        Assert.Equal(verified, ssh.Started.Task.IsCompleted);
        Assert.Equal(!verified, ReferenceEquals(root, tab.RootContent));
    }

    [Fact]
    public async Task ManualPaneReconnect_RefusedByWindowsHello_LeavesThePaneAsItWas()
    {
        RecordingWindowsHello hello = new(verified: false);
        using TestHarness harness = TestHarness.Create(windowsHello: hello);
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        await RequireWindowsHelloAsync(harness);
        (SessionTabViewModel tab, SessionPaneModel pane) = AddSplitSshTab(harness, server);
        object? host = pane.HostControl;
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        ssh.Result.SetResult(SuccessWithTerminalSession());

        await harness.Main.Split.ReconnectPaneAsync(tab, pane.PaneId).WaitAsync(TestTimeout);

        Assert.Equal(1, hello.VerifyCalls);
        Assert.False(ssh.Started.Task.IsCompleted);
        Assert.Same(host, pane.HostControl);
        Assert.False(pane.HasFailureDetails);
    }

    [Fact]
    public async Task AutomaticPaneReconnect_RefusedByWindowsHello_FailsThePaneWithoutConnecting()
    {
        RecordingWindowsHello hello = new(verified: false);
        using TestHarness harness = TestHarness.Create(windowsHello: hello);
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        await RequireWindowsHelloAsync(harness);
        (SessionTabViewModel tab, SessionPaneModel pane) = AddSplitSshTab(harness, server);
        object? host = pane.HostControl;
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        ssh.Result.SetResult(SuccessWithTerminalSession());

        RaiseHostReconnect(harness, tab, pane, ReconnectRequestContext.Automatic(3, 3));
        await WaitUntilAsync(() => pane.HasFailureDetails
            || (pane.HostControl is not null && !ReferenceEquals(host, pane.HostControl)));

        Assert.False(ssh.Started.Task.IsCompleted);
        Assert.True(pane.HasFailureDetails);
        Assert.Equal("WarnWindowsHelloFailed", pane.FailureDetails?.MessageKey);
        Assert.Equal(1, hello.VerifyCalls);
    }

    // A retry delay that expires while the user is still answering the manual Reconnect starts
    // nothing: two verified attempts would run under one state key.
    [Fact]
    public async Task AutomaticPaneRetry_WhileAManualReconnectAwaitsWindowsHello_StartsNothing()
    {
        HeldWindowsHello hello = new();
        using TestHarness harness = TestHarness.Create(windowsHello: hello);
        ManualReconnectDelayScheduler scheduler = new();
        harness.Main.Session.ReconnectDelayAsync = scheduler.DelayAsync;
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        await RequireWindowsHelloAsync(harness);
        (SessionTabViewModel tab, SessionPaneModel pane) = AddSplitSshTab(harness, server);
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");
        ssh.Result.SetResult(Refused());

        RaiseHostReconnect(harness, tab, pane, ReconnectRequestContext.Automatic(1, 3));
        await WaitUntilAsync(() => hello.Questions.Count == 1);
        hello.Questions[0].SetResult(true);
        ScheduledReconnectDelay next = await scheduler.TakeAsync();
        ssh.Reset();

        Task manual = harness.Main.Split.ReconnectPaneAsync(tab, pane.PaneId);
        await WaitUntilAsync(() => hello.Questions.Count == 2);
        next.Release();
        await Task.Delay(200);

        Assert.Equal(2, hello.Questions.Count);
        Assert.False(ssh.Started.Task.IsCompleted);

        hello.Questions[1].SetResult(true);
        await ssh.Started.Task.WaitAsync(TestTimeout);
        ssh.Result.SetResult(Refused());
        await manual.WaitAsync(TestTimeout);
    }

    // A failed pane has no host before and after another attempt starts, so the host alone does
    // not tell the manual Reconnect that it was overtaken.
    [Fact]
    public async Task ManualPaneReconnect_OvertakenWhileWindowsHelloIsAsked_DoesNotConnectTwice()
    {
        HeldWindowsHello hello = new();
        using TestHarness harness = TestHarness.Create(windowsHello: hello);
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        await RequireWindowsHelloAsync(harness);
        (SessionTabViewModel tab, SessionPaneModel pane) = AddSplitSshTab(harness, server);
        pane.HostControl = null;
        pane.FailureDetails = new SessionDiagnostic(SessionFailureStage.GenericFailure, "ErrorConnectionFailed");
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");

        Task manual = harness.Main.Split.ReconnectPaneAsync(tab, pane.PaneId);
        await WaitUntilAsync(() => hello.Questions.Count == 1);
        Task automatic = harness.Main.Split.ReconnectPaneAsync(tab, pane.PaneId, new BackgroundPromptRecorder());
        await WaitUntilAsync(() => hello.Questions.Count == 2);
        hello.Questions[1].SetResult(true);
        await ssh.Started.Task.WaitAsync(TestTimeout);
        TaskCompletionSource<ConnectionResult> firstAttempt = ssh.Result;
        ssh.Reset();

        hello.Questions[0].SetResult(true);
        await Task.Delay(200);

        Assert.False(ssh.Started.Task.IsCompleted);
        firstAttempt.SetResult(Refused());
        await automatic.WaitAsync(TestTimeout);
        await manual.WaitAsync(TestTimeout);
    }

    private sealed class HeldWindowsHello : IWindowsHelloService
    {
        public List<TaskCompletionSource<bool>> Questions { get; } = [];

        public Task<bool> IsAvailableAsync() => Task.FromResult(true);

        public Task<bool> VerifyAsync(string message, CancellationToken ct)
        {
            TaskCompletionSource<bool> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Questions.Add(answer);
            return answer.Task;
        }
    }

    private sealed class RecordingWindowsHello(bool verified) : IWindowsHelloService
    {
        public int VerifyCalls { get; private set; }

        public Task<bool> IsAvailableAsync() => Task.FromResult(true);

        public Task<bool> VerifyAsync(string message, CancellationToken ct)
        {
            VerifyCalls++;
            return Task.FromResult(verified);
        }
    }
}
