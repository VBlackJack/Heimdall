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
using System.Security.AccessControl;
using System.Security.Principal;
using Heimdall.App.Services;
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>Panes on the same server add to one list of bookmarks, and an unreadable file is kept.</summary>
public sealed class EmbeddedSftpBookmarkSharingTests
{
    private const string Endpoint = "host:22:alice";

    [Fact]
    public void TwoPanesOnOneServer_DoNotEraseEachOthersBookmarks()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        SftpBrowserStateStore store = new(scratch.Path);
        EmbeddedSftpViewModel first = Pane(store);
        EmbeddedSftpViewModel second = Pane(store);

        first.CurrentPath = "/one";
        first.AddBookmark();
        second.CurrentPath = "/two";
        second.AddBookmark();

        Assert.Equal(["/one", "/two"], store.LoadBookmarks(Endpoint));
        Assert.Equal(["/one", "/two"], second.Bookmarks);

        first.RemoveBookmark("/one");

        Assert.Equal(["/two"], store.LoadBookmarks(Endpoint));
        Assert.Equal(["/two"], first.Bookmarks);
    }

    [Fact]
    public void AFileThatCannotBeRead_IsNotWrittenOver()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        SftpBrowserStateStore store = new(scratch.Path);
        store.SaveBookmarks("other:22:alice", ["/kept"]);
        string path = Directory.GetFiles(scratch.Path).Single();

        // Reading denied but not replacing: the read fails and a write would succeed.
        FileInfo file = new(path);
        FileSystemAccessRule deny = new(
            WindowsIdentity.GetCurrent().User!,
            FileSystemRights.ReadData,
            AccessControlType.Deny);
        FileSecurity security = file.GetAccessControl();
        security.AddAccessRule(deny);
        file.SetAccessControl(security);
        try
        {
            EmbeddedSftpViewModel pane = Pane(store);
            pane.CurrentPath = "/one";
            pane.AddBookmark();
            store.SaveLastDownloadFolder(scratch.Path);
            store.SaveBookmarks(Endpoint, ["/one"]);

            Assert.Empty(pane.Bookmarks);
            Assert.True(pane.IsErrorStatus);
        }
        finally
        {
            // A write that went through replaced the file, and its access rules with it.
            security = file.GetAccessControl();
            security.RemoveAccessRule(deny);
            file.SetAccessControl(security);
        }

        Assert.Equal(["/kept"], new SftpBrowserStateStore(scratch.Path).LoadBookmarks("other:22:alice"));
    }

    [Fact]
    public async Task ABookmarkTheFileCannotTake_IsNotAnnouncedNorShown()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        using SftpTestKit.ScratchFolder scratch = new();
        SftpBrowserStateStore store = new(scratch.Path);
        EmbeddedSftpViewModel pane = Pane(store, localizer);
        BlockWrites(scratch);

        pane.CurrentPath = "/one";
        pane.AddBookmark();

        Assert.Empty(pane.Bookmarks);
        Assert.True(pane.IsErrorStatus);
        Assert.Equal(localizer["SftpBookmarkNotSaved"], pane.StatusText);
    }

    [Fact]
    public async Task ARemovalTheFileCannotTake_IsNotAnnouncedAndTheBookmarkStays()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        using SftpTestKit.ScratchFolder scratch = new();
        SftpBrowserStateStore store = new(scratch.Path);
        EmbeddedSftpViewModel pane = Pane(store, localizer);
        pane.CurrentPath = "/one";
        pane.AddBookmark();
        BlockWrites(scratch);

        pane.RemoveBookmark("/one");

        Assert.Equal(["/one"], pane.Bookmarks);
        Assert.Equal(localizer["SftpBookmarkNotSaved"], pane.StatusText);
    }

    [Fact]
    public void AReadThatFailsWhenTheMenuOpens_KeepsTheListOfThePane()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        SftpBrowserStateStore store = new(scratch.Path);
        EmbeddedSftpViewModel pane = Pane(store);
        pane.CurrentPath = "/one";
        pane.AddBookmark();
        string path = Directory.GetFiles(scratch.Path).Single();

        using (DenyReading(path))
        {
            pane.LoadBookmarksFromStore();
        }

        Assert.Equal(["/one"], pane.Bookmarks);
    }

    [Fact]
    public async Task AddingABookmarkThatIsAlreadyThere_SaysNothing()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        using SftpTestKit.ScratchFolder scratch = new();
        EmbeddedSftpViewModel pane = Pane(new SftpBrowserStateStore(scratch.Path), localizer);
        pane.CurrentPath = "/one";
        pane.AddBookmark();
        pane.UpdateStatus("before");

        pane.AddBookmark();

        Assert.Equal("before", pane.StatusText);
        Assert.Equal(["/one"], pane.Bookmarks);
    }

    // The store writes beside the file first; a folder holding that name makes every write fail.
    private static void BlockWrites(SftpTestKit.ScratchFolder scratch)
        => Directory.CreateDirectory(Path.Combine(scratch.Path, "sftp-browser-state.json.tmp"));

    private static IDisposable DenyReading(string path)
    {
        FileInfo file = new(path);
        FileSystemAccessRule deny = new(
            WindowsIdentity.GetCurrent().User!,
            FileSystemRights.ReadData,
            AccessControlType.Deny);
        FileSecurity security = file.GetAccessControl();
        security.AddAccessRule(deny);
        file.SetAccessControl(security);
        return new Restore(() =>
        {
            FileSecurity current = file.GetAccessControl();
            current.RemoveAccessRule(deny);
            file.SetAccessControl(current);
        });
    }

    private sealed class Restore(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    private static EmbeddedSftpViewModel Pane(ISftpBrowserStateStore store, LocalizationManager localizer)
    {
        EmbeddedSftpViewModel pane = SftpTestKit.CreateViewModel(localizer: localizer);
        Attach(pane, store);
        return pane;
    }

    private static EmbeddedSftpViewModel Pane(ISftpBrowserStateStore store)
    {
        EmbeddedSftpViewModel pane = SftpTestKit.CreateViewModel();
        Attach(pane, store);
        return pane;
    }

    private static void Attach(EmbeddedSftpViewModel pane, ISftpBrowserStateStore store)
    {
        pane.AttachStateStore(store);
        typeof(EmbeddedSftpViewModel)
            .GetField("_endpointKey", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(pane, Endpoint);
    }
}
