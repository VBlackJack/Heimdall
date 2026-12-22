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

            Assert.Equal(["/one"], pane.Bookmarks);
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

    private static EmbeddedSftpViewModel Pane(ISftpBrowserStateStore store)
    {
        EmbeddedSftpViewModel pane = SftpTestKit.CreateViewModel();
        pane.AttachStateStore(store);
        typeof(EmbeddedSftpViewModel)
            .GetField("_endpointKey", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(pane, Endpoint);
        return pane;
    }
}
