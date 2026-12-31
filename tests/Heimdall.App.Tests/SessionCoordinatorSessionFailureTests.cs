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

using System.IO;
using Heimdall.App.Services;
using Heimdall.App.Services.SharedSessions;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Session;
using Heimdall.App.Views;
using Heimdall.Core.Configuration;
using Heimdall.Core.Models;

namespace Heimdall.App.Tests;

/// <summary>
/// Pane reconnects around the Windows Hello question, and connections that fail before the
/// pipeline starts.
/// </summary>
public sealed partial class SessionCoordinatorPreMountTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutomaticPaneReconnect_RefusedByWindowsHello_AsksOnlyOnce(bool cancelled)
    {
        RefusingWindowsHello hello = new(cancelled);
        using TestHarness harness = TestHarness.Create(windowsHello: hello);
        int delays = 0;
        harness.Main.Session.ReconnectDelayAsync = (_, _) =>
        {
            delays++;
            return Task.CompletedTask;
        };
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        await RequireWindowsHelloAsync(harness);
        (SessionTabViewModel tab, SessionPaneModel pane) = AddSplitSshTab(harness, server);

        RaiseHostReconnect(harness, tab, pane, ReconnectRequestContext.Automatic(1, 3));
        await WaitUntilAsync(() => pane.HasFailureDetails);
        await Task.Delay(200);

        Assert.Equal(1, hello.VerifyCalls);
        Assert.Equal(0, delays);
        Assert.False(harness.GetHandler("SSH").Started.Task.IsCompleted);
        Assert.Equal("WarnWindowsHelloFailed", pane.FailureDetails?.MessageKey);
    }

    [Fact]
    public async Task ManualPaneReconnect_LockedWhileWindowsHelloIsAsked_WaitsForTheUnlock()
    {
        HeldWindowsHello hello = new();
        using TestHarness harness = TestHarness.Create(windowsHello: hello);
        ServerProfileDto server = harness.CreateServer("SSH");
        await harness.PersistServerAsync(server);
        await RequireWindowsHelloAsync(harness);
        (SessionTabViewModel tab, SessionPaneModel pane) = AddSplitSshTab(harness, server);
        object? host = pane.HostControl;
        ControlledProtocolHandler ssh = harness.GetHandler("SSH");

        Task manual = harness.Main.Split.ReconnectPaneAsync(tab, pane.PaneId);
        await WaitUntilAsync(() => hello.Questions.Count == 1);
        harness.Main.IsWorkspaceLocked = true;
        hello.Questions[0].SetResult(true);
        await manual.WaitAsync(TestTimeout);

        Assert.False(ssh.Started.Task.IsCompleted);
        Assert.Same(host, pane.HostControl);
        Assert.False(pane.HasFailureDetails);

        harness.Main.IsWorkspaceLocked = false;
        harness.Main.Session.ResumeDeferredReconnects();
        await WaitUntilAsync(() => hello.Questions.Count == 2);
        hello.Questions[1].SetResult(true);
        await ssh.Started.Task.WaitAsync(TestTimeout);
        ssh.Result.SetResult(Refused());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AConnectionThatThrowsBeforeThePipeline_IsReported(bool reopen)
    {
        ThrowingProfileLookup? lookup = null;
        using TestHarness harness = TestHarness.Create(
            profileLookupFactory: configManager => lookup = new(ProfileLookup.LocalOnly(configManager)));
        ServerProfileDto server = harness.CreateServer("SFTP");
        await harness.PersistServerAsync(server);
        SessionTabViewModel tab = AddTabOf(harness, server, "source-1");
        if (reopen)
        {
            harness.Main.Connection.CloseSessionCommand.Execute(tab);
            await WaitUntilAsync(() => harness.Main.Connection.AllOpenSessions.Count() == 0);
        }

        lookup!.Throws = true;

        if (reopen)
        {
            harness.Main.Session.ReopenClosedTab();
        }
        else
        {
            harness.Main.Session.DuplicateSession(tab);
        }

        await WaitUntilAsync(() => harness.DialogService.ErrorCallCount == 1);
    }

    [Fact]
    public void NoConnectionIsStartedWithoutItsFailureBeingReported()
    {
        foreach (string[] path in new[]
        {
            new[] { "ViewModels", "Session", "SessionCoordinator.cs" },
            new[] { "ViewModels", "CommandPalette", "CommandPaletteViewModel.cs" },
        })
        {
            string logic = SourceStatements.Logic(["src", "Heimdall.App", .. path]);

            Assert.DoesNotContain("ConnectAlongsideAsync(", logic, StringComparison.Ordinal);
        }
    }

    // The temporary connection of a dropped file has its own id, which nothing else reads.
    [Fact]
    public void TheTerminalDropSftpConnection_TakesItsStoredWarning()
    {
        string logic = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "Session", "SessionCoordinator.cs"),
            "private async Task UploadDroppedFilesToTerminalAsync(");

        SourceStatements.AssertStatementChain(
            logic,
            "try",
            "try",
            "if (browser is null)",
            "_ = _main.ServerList.ConnectionService.TakeConnectWarning(sftpProfile.Id);");
    }

    private sealed class RefusingWindowsHello(bool cancelled) : IWindowsHelloService
    {
        public int VerifyCalls { get; private set; }

        public Task<bool> IsAvailableAsync() => Task.FromResult(true);

        public Task<bool> VerifyAsync(string message, CancellationToken ct)
        {
            VerifyCalls++;
            return cancelled
                ? Task.FromException<bool>(new OperationCanceledException())
                : Task.FromResult(false);
        }
    }

    private sealed class ThrowingProfileLookup(IProfileLookup inner) : IProfileLookup
    {
        public bool Throws { get; set; }

        public ISharedSessionProvider SharedSessions => inner.SharedSessions;

        public Task<ServerProfileDto?> FindAsync(string profileId)
            => Throws
                ? Task.FromException<ServerProfileDto?>(new IOException("locked"))
                : inner.FindAsync(profileId);

        public Task<IReadOnlyList<ServerProfileDto>> GetAllAsync() => inner.GetAllAsync();

        public AppSettings EffectiveSettingsFor(ServerProfileDto profile, AppSettings settings)
            => inner.EffectiveSettingsFor(profile, settings);
    }
}
