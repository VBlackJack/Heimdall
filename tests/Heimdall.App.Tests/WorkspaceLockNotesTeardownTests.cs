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
using System.Reflection;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.Security;
using Heimdall.Core.Security.Vault;

namespace Heimdall.App.Tests;

/// <summary>
/// Locking the workspace with disconnect-on-lock tears every pane down without waiting, and the
/// disposal of a pane can run after the unlock. The lock therefore says so to each pane host before
/// it starts, and says nothing when it does not tear sessions down.
/// </summary>
[Collection(CredentialProtectorAppCollection.Name)]
public sealed class WorkspaceLockNotesTeardownTests
{
    private const string LockTestPassword = "LockTest2026!Pass";

    private static readonly Argon2idParameters FastLockParameters = new(MemoryKib: 256, Iterations: 1, Parallelism: 1);

    [Fact]
    public void NotingTheLockTeardown_ReachesEveryPaneHost_TheDetachedOnesIncluded()
    {
        RecordingHost docked = new();
        RecordingHost detachedHost = new();
        ConnectionViewModel connection = NewConnection(detached: [detachedHost]);
        SessionTabViewModel tab = new() { ServerId = Guid.NewGuid().ToString("N"), Title = "Docked", ConnectionType = "SSH" };
        tab.HostControl = docked;
        connection.ActiveSessions.Add(tab);

        connection.NoteLockTeardown();

        Assert.Equal(1, docked.LockNotes);
        Assert.Equal(1, detachedHost.LockNotes);
    }

    [Fact]
    public void AHostThatFailsToNoteTheLock_DoesNotStopTheOthers()
    {
        RecordingHost failing = new() { ThrowOnLockNote = true };
        RecordingHost other = new();
        ConnectionViewModel connection = NewConnection(detached: [failing, other]);

        Exception? thrown = Record.Exception(connection.NoteLockTeardown);

        Assert.Null(thrown);
        Assert.Equal(1, other.LockNotes);
    }

    [Fact]
    public async Task LockingWithDisconnectOnLock_NotesThePaneBeforeTheTeardownNotesItsOwnRequest()
    {
        WorkspaceLockService workspaceLock = await CreateEnabledWorkspaceLockAsync(disconnectOnLock: true);
        try
        {
            using SessionCoordinatorPreMountTests.TestHarness harness =
                SessionCoordinatorPreMountTests.TestHarness.Create(workspaceLock: workspaceLock);
            RecordingHost host = new();
            SessionTabViewModel tab = harness.Main.Connection.AddSession("docked-runtime", "Docked", "SSH");
            tab.HostControl = host;

            workspaceLock.Lock();

            Assert.Equal(1, host.LockNotes);
            await WaitUntilAsync(() => tab.IsClosed);
            Assert.Equal("lock", host.Events[0]);
        }
        finally
        {
            CredentialProtectorStateScope.Reset();
        }
    }

    [Fact]
    public async Task LockingWithoutDisconnectOnLock_NotesNothing()
    {
        WorkspaceLockService workspaceLock = await CreateEnabledWorkspaceLockAsync(disconnectOnLock: false);
        try
        {
            using SessionCoordinatorPreMountTests.TestHarness harness =
                SessionCoordinatorPreMountTests.TestHarness.Create(workspaceLock: workspaceLock);
            RecordingHost host = new();
            SessionTabViewModel tab = harness.Main.Connection.AddSession("docked-runtime", "Docked", "SSH");
            tab.HostControl = host;

            workspaceLock.Lock();

            Assert.Equal(0, host.LockNotes);
            Assert.Empty(host.Events);
        }
        finally
        {
            CredentialProtectorStateScope.Reset();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + SessionCoordinatorPreMountTests.TestTimeout;
        while (DateTimeOffset.UtcNow < deadline && !predicate())
        {
            await Task.Delay(20);
        }

        Assert.True(predicate(), "Condition was not met before timeout.");
    }

    private static ConnectionViewModel NewConnection(IReadOnlyList<RecordingHost> detached)
    {
        List<SessionTabViewModel> tabs = [];
        foreach (RecordingHost host in detached)
        {
            SessionTabViewModel tab = new() { ServerId = Guid.NewGuid().ToString("N"), Title = "Detached", ConnectionType = "SSH" };
            tab.HostControl = host;
            tabs.Add(tab);
        }

        IDialogService dialogService = DispatchProxy.Create<IDialogService, NoDialogProxy>();
        ISplitService splitService = DispatchProxy.Create<ISplitService, NoDialogProxy>();
        SessionWindowService windows = new(static (_, _) => { }, () => tabs);
        return new ConnectionViewModel(
            new LocalizationManager(), dialogService, splitService, new PaneCloseArbiter(), windows);
    }

    private static async Task<WorkspaceLockService> CreateEnabledWorkspaceLockAsync(bool disconnectOnLock)
    {
        string root = Path.Combine(Path.GetTempPath(), "heimdall-lock-note-tests", Guid.NewGuid().ToString("N"));
        Heimdall.Core.Configuration.ConfigManager configManager = new(root);
        await configManager.InitializeAsync();
        CredentialProtectorStateScope.Reset(HmacIntegrity.GenerateRawKey());
        VaultLifecycleService lifecycle = new(configManager);
        await lifecycle.EnableAsync(LockTestPassword.ToCharArray(), FastLockParameters);
        WorkspaceLockService workspaceLock = new(lifecycle);
        workspaceLock.Configure(vaultEnabled: true, autoLockIdleMinutes: 0, disconnectOnLock: disconnectOnLock);
        return workspaceLock;
    }

    /// <summary>A pane host that records what it is told, in order.</summary>
    private sealed class RecordingHost : IInlineEditTeardownTarget
    {
        public List<string> Events { get; } = [];

        public int LockNotes { get; private set; }

        public bool ThrowOnLockNote { get; init; }

        public void NoteTeardown(CloseRequest request) => Events.Add("teardown");

        public void ConfirmExitConsent(Guid requestId)
        {
        }

        public void RevokeExitConsent()
        {
        }

        public void NoteLockTeardown()
        {
            if (ThrowOnLockNote)
            {
                throw new InvalidOperationException("boom");
            }

            LockNotes++;
            Events.Add("lock");
        }
    }

    private class NoDialogProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => throw new NotSupportedException(targetMethod?.Name);
    }
}
