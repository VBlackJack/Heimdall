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
using Heimdall.App.ViewModels;
using Heimdall.Core.Configuration;
using Heimdall.Core.Localization;
using Heimdall.Core.Models;
using Heimdall.Core.StateMachine;
using Heimdall.Ssh;

namespace Heimdall.App.Tests;

/// <summary>
/// The split service tells a pane host which request is about to dispose it, before it does. A
/// host that holds unsaved work needs that to tell a close the user was asked about from a
/// teardown nobody asked them about.
/// </summary>
public sealed class SplitServiceTeardownNoticeTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "heimdall-teardown-notice-" + Guid.NewGuid().ToString("N"));

    private readonly EmbeddedSessionManager _manager = new(
        null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, AlwaysAvailableToolAvailability.Instance);

    private readonly TunnelManager _tunnels = new();

    public SplitServiceTeardownNoticeTests()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "config"));
    }

    public void Dispose()
    {
        _manager.Dispose();
        _tunnels.Dispose();
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a temporary folder the next run cleans up.
        }
    }

    [Fact]
    public void ClosingAPane_NotesTheRequestOnTheHost_BeforeTheHostIsDisposed()
    {
        SplitService split = NewSplitService();
        RecordingHost host = new();
        (SessionTabViewModel tab, SessionPaneModel pane) = NewTab(host);
        CloseRequest request = CloseRequest.Interactive(DisconnectReason.TabClose);

        PaneCloseResult result = split.ClosePane(tab, pane.PaneId, request);

        Assert.True(result.IsClosed);
        Assert.Equal(["note", "dispose"], host.Events);
        Assert.Same(request, host.NotedRequest);
    }

    [Fact]
    public void ClosingAWholeSession_NotesTheRequestOnEveryHost_BeforeTheyAreDisposed()
    {
        SplitService split = NewSplitService();
        RecordingHost first = new();
        RecordingHost second = new();
        SessionPaneModel firstPane = new() { PaneId = "first", HostControl = first };
        SessionPaneModel secondPane = new() { PaneId = "second", HostControl = second };
        SessionTabViewModel tab = new()
        {
            RootContent = new SplitContainerModel
            {
                First = firstPane,
                Second = secondPane,
                Orientation = SplitOrientation.Horizontal,
            },
        };
        CloseRequest request = CloseRequest.Interactive(DisconnectReason.TabClose);

        PaneCloseResult result = split.CloseAllPanes(tab, request);

        Assert.True(result.IsClosed);
        Assert.Equal(["note", "dispose"], first.Events);
        Assert.Equal(["note", "dispose"], second.Events);
        Assert.Same(request, first.NotedRequest);
        Assert.Same(request, second.NotedRequest);
    }

    [Fact]
    public async Task AReconnectOfAPane_NotesASilentReconnectRequest_BeforeTheHostIsDisposed()
    {
        SplitService split = NewSplitService();
        RecordingHost host = new();
        (SessionTabViewModel tab, SessionPaneModel pane) = NewTab(host);
        pane.OriginalServerId = "a-profile-that-is-gone";

        await split.ReconnectPaneAsync(tab, pane.PaneId);

        Assert.Equal(["note", "dispose"], host.Events);
        CloseRequest noted = Assert.IsType<CloseRequest>(host.NotedRequest);
        Assert.Equal(DisconnectReason.ReconnectInitiated, noted.Reason);
        Assert.False(noted.IsInteractive);
    }

    [Fact]
    public void AHostThatCannotBeTold_DoesNotStopTheTeardown()
    {
        SplitService split = NewSplitService();
        RecordingHost host = new() { NoteThrows = true };
        (SessionTabViewModel tab, SessionPaneModel pane) = NewTab(host);

        PaneCloseResult result = split.ClosePane(tab, pane.PaneId, CloseRequest.Interactive(DisconnectReason.TabClose));

        Assert.True(result.IsClosed);
        Assert.Contains("dispose", host.Events);
    }

    private SplitService NewSplitService()
        => new(
            new ConfigManager(_tempDir),
            new LocalizationManager(),
            new ConnectionStateMachine(),
            _tunnels,
            _manager,
            null!,
            new ToolRegistry(),
            null!,
            new PaneCloseArbiter(),
            AlwaysAvailableToolAvailability.Instance);

    private static (SessionTabViewModel Tab, SessionPaneModel Pane) NewTab(RecordingHost host)
    {
        SessionPaneModel pane = new() { PaneId = "pane-under-test", HostControl = host };
        SessionPaneModel sibling = new() { PaneId = "sibling", ConnectionType = "TOOL:NOTES" };
        SessionTabViewModel tab = new()
        {
            RootContent = new SplitContainerModel
            {
                First = pane,
                Second = sibling,
                Orientation = SplitOrientation.Horizontal,
            },
        };
        return (tab, pane);
    }

    private sealed class RecordingHost : IDisposable, IInlineEditTeardownTarget
    {
        public List<string> Events { get; } = [];

        public CloseRequest? NotedRequest { get; private set; }

        public bool NoteThrows { get; init; }

        public void Dispose() => Events.Add("dispose");

        void IInlineEditTeardownTarget.NoteTeardown(CloseRequest request)
        {
            if (NoteThrows)
            {
                throw new InvalidOperationException("boom");
            }

            Events.Add("note");
            NotedRequest = request;
        }

        void IInlineEditTeardownTarget.ConfirmExitConsent(Guid requestId)
        {
        }

        void IInlineEditTeardownTarget.RevokeExitConsent()
        {
        }
    }
}
