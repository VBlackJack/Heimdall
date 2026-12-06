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
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Localization;
using Heimdall.Core.Utilities;
using static Heimdall.App.Tests.RecoveredEditsTestSupport;

namespace Heimdall.App.Tests;

/// <summary>
/// When the dialog of the kept edits can be opened, and how a lock of the workspace reaches it.
/// </summary>
/// <remarks>
/// A real store in a temporary data root; the dialog service, the picker, the lock state and the
/// dispatcher are doubles. The availability is decided from the store's in-memory count and the lock
/// state, so the tests that prove "never the disk" write through one store instance and ask
/// another.
/// </remarks>
[Collection(DialogVerifierFileLoggerCollection.Name)]
public sealed class RecoveredEditsServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-recovered-service-" + Guid.NewGuid().ToString("N"));

    private readonly LocalizationManager _localizer = LoadEnglish();
    private readonly RecoveredEditStore _store;
    private readonly RecordingDialogs _dialogs = new();
    private readonly FakeFileDialogs _files = new();
    private bool _locked;

    public RecoveredEditsServiceTests()
    {
        Directory.CreateDirectory(_root);
        _store = new RecoveredEditStore(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a temporary folder the next run cleans up.
        }
    }

    [Fact]
    public void CanOpen_IsFalseWithNothingKept_AndTrueOnceSomethingIs()
    {
        RecoveredEditsService service = NewService();
        Assert.False(service.CanOpen());

        Assert.True(_store.TryWrite(Request("text"), out _));

        Assert.True(service.CanOpen());
    }

    [Fact]
    public void CanOpen_IsFalseWhileTheWorkspaceIsLocked()
    {
        Assert.True(_store.TryWrite(Request("text"), out _));
        RecoveredEditsService service = NewService();
        Assert.True(service.CanOpen());

        _locked = true;

        Assert.False(service.CanOpen());
    }

    [Fact]
    public void CanOpen_ReadsTheCountInMemory_NeverTheDisk()
    {
        // Another instance kept an entry: this one has not counted it, and deciding must not look.
        RecoveredEditStore other = new(_root);
        Assert.True(other.TryWrite(Request("text"), out _));
        RecoveredEditsService service = NewService();

        Assert.False(service.CanOpen());

        _ = _store.List(DateTimeOffset.UtcNow);
        Assert.True(service.CanOpen());
    }

    [Fact]
    public async Task OpenAsync_WhileLocked_ShowsNothing()
    {
        Assert.True(_store.TryWrite(Request("text"), out _));
        RecoveredEditsService service = NewService();
        _locked = true;

        await service.OpenAsync();

        Assert.Empty(_dialogs.OpenedRecoveredEdits);
    }

    [Fact]
    public async Task OpenAsync_ShowsTheDialogOverTheStore()
    {
        Assert.True(_store.TryWrite(Request("text", "shown.conf"), out string id));
        RecoveredEditsService service = NewService();

        await service.OpenAsync();

        RecoveredEditsDialogViewModel opened = Assert.Single(_dialogs.OpenedRecoveredEdits);
        Assert.Equal(id, Assert.Single(opened.Items).Id);
        Assert.False(service.IsOpen);
    }

    [Fact]
    public async Task OpenAsync_WhileTheDialogIsOpen_DoesNotOpenASecond()
    {
        Assert.True(_store.TryWrite(Request("text"), out _));
        RecoveredEditsService service = NewService();
        TaskCompletionSource open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _dialogs.RecoveredEditsBehavior = _ => open.Task;

        Task first = service.OpenAsync();
        Assert.True(service.IsOpen);
        Assert.False(service.CanOpen());
        await service.OpenAsync();
        open.SetResult();
        await first;

        Assert.Single(_dialogs.OpenedRecoveredEdits);
        Assert.False(service.IsOpen);
        Assert.True(service.CanOpen());
    }

    [Fact]
    public async Task TheDialogClosesOnALock_AndOnlyOnALock()
    {
        Assert.True(_store.TryWrite(Request("text"), out _));
        RecoveredEditsService service = NewService();
        TaskCompletionSource open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int closeRequests = 0;
        _dialogs.RecoveredEditsBehavior = vm =>
        {
            vm.CloseRequested += (_, _) => closeRequests++;
            return open.Task;
        };

        Task running = service.OpenAsync();
        _locked = false;
        service.OnWorkspaceLockStateChanged();
        Assert.Equal(0, closeRequests);

        _locked = true;
        service.OnWorkspaceLockStateChanged();
        Assert.Equal(1, closeRequests);
        Assert.Equal(string.Empty, _dialogs.OpenedRecoveredEdits[0].PreviewText);

        open.SetResult();
        await running;
        Assert.False(service.IsOpen);
    }

    [Fact]
    public async Task AfterTheDialogReturned_ALockReachesNothing()
    {
        Assert.True(_store.TryWrite(Request("text"), out _));
        RecoveredEditsService service = NewService();
        await service.OpenAsync();
        _locked = true;

        service.OnWorkspaceLockStateChanged();

        Assert.False(service.IsOpen);
        _locked = false;
        Assert.True(service.CanOpen());
    }

    [Fact]
    public void TheLockHandler_RunsThroughTheDispatcher_OnlyWhenTheWorkspaceIsLocked()
    {
        FakeUiDispatcher dispatcher = new(checkAccess: false);
        RecoveredEditsService service = NewService(dispatcher);

        service.OnWorkspaceLockStateChanged();
        Assert.Equal(0, dispatcher.InvokeCalls);

        _locked = true;
        service.OnWorkspaceLockStateChanged();
        Assert.Equal(1, dispatcher.InvokeCalls);
    }

    [Fact]
    public async Task ADialogThatFails_DoesNotLeaveTheServiceOpen_OrThrow()
    {
        Assert.True(_store.TryWrite(Request("text"), out _));
        RecoveredEditsService service = NewService();
        _dialogs.RecoveredEditsBehavior = _ => throw new InvalidOperationException("boom");

        await service.OpenAsync();

        Assert.False(service.IsOpen);
    }

    [Fact]
    public void TheDialogServiceOverridesTheDefaultMember_SoTheWindowIsReallyShown()
    {
        MethodInfo declared = typeof(IDialogService).GetMethod(nameof(IDialogService.ShowRecoveredEditsDialogAsync))!;
        Assert.False(declared.IsAbstract, "a default interface member, so existing fakes keep compiling");

        MethodInfo? implemented = typeof(WpfDialogService).GetMethod(
            nameof(IDialogService.ShowRecoveredEditsDialogAsync),
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

        Assert.NotNull(implemented);
        Assert.Equal(typeof(WpfDialogService), implemented!.DeclaringType);
    }

    private RecoveredEditsService NewService(FakeUiDispatcher? dispatcher = null)
        => new(_store, _files, _dialogs, _localizer, dispatcher ?? new FakeUiDispatcher(), () => _locked);
}
