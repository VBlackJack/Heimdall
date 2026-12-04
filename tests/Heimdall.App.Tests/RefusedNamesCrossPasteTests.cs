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
using Heimdall.Sftp;

namespace Heimdall.App.Tests;

/// <summary>
/// A cross-server paste must count the remote names a listing refused, say how many were left out, and
/// never delete a cut source root whose plan refused any name: those entries were never copied.
/// </summary>
public sealed class RefusedNamesCrossPasteTests
{
    private const string SourceEndpoint = "host=a;port=22;user=alice";
    private const string TargetEndpoint = "host=b;port=22;user=bob";

    private static RemoteListing Listing(int refused, params SftpFileInfo[] entries) => new(entries, refused);

    private static Func<string, CancellationToken, Task<RemoteListing>> Lister(
        Dictionary<string, RemoteListing> tree)
        => (path, _) => Task.FromResult(tree[path]);

    [Fact]
    public async Task Planner_NestedRefusals_AreSummed_AndTheOperationsAreUnchanged()
    {
        Dictionary<string, RemoteListing> tree = new(StringComparer.Ordinal)
        {
            ["/src/proj"] = Listing(1, SftpTestKit.File("/src/proj/ok.txt"), SftpTestKit.Directory("/src/proj/sub")),
            ["/src/proj/sub"] = Listing(2, SftpTestKit.File("/src/proj/sub/deep.txt")),
        };

        RemoteTransferPlan plan = await RemoteTransferTreePlanner.PlanWithRefusalsAsync(
            [SftpTestKit.Directory("/src/proj")],
            "/dst",
            Lister(tree));

        Assert.Equal(3, plan.RefusedRemoteNameCount);
        Assert.Equal(
            [
                new RemoteTransferOp(RemoteTransferOpKind.MakeDirectory, "/src/proj", "/dst/proj"),
                new RemoteTransferOp(RemoteTransferOpKind.TransferFile, "/src/proj/ok.txt", "/dst/proj/ok.txt"),
                new RemoteTransferOp(RemoteTransferOpKind.MakeDirectory, "/src/proj/sub", "/dst/proj/sub"),
                new RemoteTransferOp(RemoteTransferOpKind.TransferFile, "/src/proj/sub/deep.txt", "/dst/proj/sub/deep.txt"),
            ],
            plan.Ops);
    }

    [Fact]
    public async Task Planner_LegacyPlanAsync_ReportsNoRefusal_AndTheSameOperations()
    {
        Dictionary<string, RemoteListing> tree = new(StringComparer.Ordinal)
        {
            ["/src/proj"] = Listing(5, SftpTestKit.File("/src/proj/ok.txt")),
        };

        RemoteTransferPlan plan = await RemoteTransferTreePlanner.PlanAsync(
            [SftpTestKit.Directory("/src/proj")],
            "/dst",
            (path, _) => Task.FromResult(tree[path].Entries));

        Assert.Equal(0, plan.RefusedRemoteNameCount);
        Assert.Equal(
            [
                new RemoteTransferOp(RemoteTransferOpKind.MakeDirectory, "/src/proj", "/dst/proj"),
                new RemoteTransferOp(RemoteTransferOpKind.TransferFile, "/src/proj/ok.txt", "/dst/proj/ok.txt"),
            ],
            plan.Ops);
    }

    [Theory]
    [InlineData(1, "WarnRemoteNamesRefusedOne")]
    [InlineData(3, "WarnRemoteNamesRefused")]
    public async Task Copy_RefusedNames_AreCounted_WithTheRightSentence(int refused, string key)
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        RefusingRemoteBrowser source = SourceWithRefusals("/src/proj", refused);
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, _) = Arrange(
            target, source, SftpClipboardMode.Copy, localizer, SftpTestKit.Directory("/src/proj"));

        await viewModel.PasteClipboardAsync();

        Assert.Equal(localizer.Format(key, refused), viewModel.StatusText);
        Assert.Equal(["/dst/proj/ok.txt"], target.PublishedFiles);
        Assert.False(viewModel.IsErrorStatus);
    }

    [Fact]
    public async Task Cut_WithARefusedName_KeepsTheSourceRoot_AndTheClipboard()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        RefusingRemoteBrowser source = SourceWithRefusals("/src/proj", 2);
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, RemoteClipboardService clipboard) = Arrange(
            target, source, SftpClipboardMode.Cut, localizer, SftpTestKit.Directory("/src/proj"));

        await viewModel.PasteClipboardAsync();

        Assert.Empty(source.Inner.Deletes);
        SftpClipboardContent remaining = Assert.IsType<SftpClipboardContent>(clipboard.Current);
        Assert.Equal("/src/proj", Assert.Single(remaining.Entries).FullPath);
        Assert.Equal(["/dst/proj/ok.txt"], target.PublishedFiles);
        Assert.Equal(
            localizer.Format("WarnRemoteNamesRefused", 2) + Environment.NewLine
                + localizer.Format("SftpCutSourceKeptForRefused", 2),
            viewModel.StatusText);
    }

    [Theory]
    [InlineData(1, "WarnRemoteNamesRefusedOne", "SftpCutSourceKeptForRefusedOne")]
    [InlineData(3, "WarnRemoteNamesRefused", "SftpCutSourceKeptForRefused")]
    public async Task Cut_KeepingARootForRefusedNames_SaysSo_InTheRightNumber(int refused, string countKey, string keptKey)
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        RefusingRemoteBrowser source = SourceWithRefusals("/src/proj", refused);
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, _) = Arrange(
            target, source, SftpClipboardMode.Cut, localizer, SftpTestKit.Directory("/src/proj"));

        await viewModel.PasteClipboardAsync();

        Assert.Equal(
            localizer.Format(countKey, refused) + Environment.NewLine + localizer.Format(keptKey, refused),
            viewModel.StatusText);
    }

    [Fact]
    public async Task Paste_WhenALaterRootFails_StillReportsTheNamesAnEarlierRootRefused_AndKeepsItsSource()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        ScriptedRemoteBrowser scripted = new()
        {
            ListingFailure = path => path == "/src/b" ? new IOException("listing failed") : null,
        };
        scripted.AddDirectory("/src/a", SftpTestKit.File("/src/a/ok.txt", 1));
        scripted.AddDirectory("/src/b", SftpTestKit.File("/src/b/ok.txt", 1));
        RefusingRemoteBrowser source = new(scripted);
        source.SetRefused("/src/a", 2);
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, RemoteClipboardService clipboard) = Arrange(
            target,
            source,
            SftpClipboardMode.Cut,
            localizer,
            SftpTestKit.Directory("/src/a"),
            SftpTestKit.Directory("/src/b"));

        await viewModel.PasteClipboardAsync();

        Assert.True(viewModel.IsErrorStatus);
        Assert.EndsWith(Environment.NewLine + localizer.Format("WarnRemoteNamesRefused", 2), viewModel.StatusText);
        Assert.Equal(["/dst/a/ok.txt"], target.PublishedFiles);
        Assert.Empty(scripted.Deletes);
        Assert.Equal(2, Assert.IsType<SftpClipboardContent>(clipboard.Current).Entries.Count);
    }

    [Fact]
    public async Task Cut_WithNoRefusedName_FromACountingSource_DeletesTheRoot_AndClearsTheClipboard()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        ScriptedRemoteBrowser scripted = new();
        scripted.AddDirectory("/src/proj", SftpTestKit.Directory("/src/proj/sub"));
        scripted.AddDirectory("/src/proj/sub", SftpTestKit.File("/src/proj/sub/ok.txt", 1));
        RefusingRemoteBrowser source = new(scripted);
        source.SetRefused("/src/proj", 0);
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, RemoteClipboardService clipboard) = Arrange(
            target, source, SftpClipboardMode.Cut, localizer, SftpTestKit.Directory("/src/proj"));

        await viewModel.PasteClipboardAsync();

        Assert.Equal(["/src/proj"], scripted.Deletes);
        Assert.Null(clipboard.Current);
        Assert.Equal(localizer["SftpStatusPasteComplete"], viewModel.StatusText);
    }

    [Fact]
    public async Task Cut_OfSeveralRoots_GatesEachRootOnItsOwnRefusals_AndSumsTheTotal()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        ScriptedRemoteBrowser scripted = new();
        scripted.AddDirectory("/src/a", SftpTestKit.File("/src/a/ok.txt", 1));
        scripted.AddDirectory("/src/b", SftpTestKit.Directory("/src/b/n"));
        scripted.AddDirectory("/src/b/n", SftpTestKit.File("/src/b/n/ok.txt", 1));
        scripted.AddDirectory("/src/c", SftpTestKit.File("/src/c/ok.txt", 1));
        RefusingRemoteBrowser source = new(scripted);
        source.SetRefused("/src/a", 1);
        source.SetRefused("/src/b/n", 2);
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, RemoteClipboardService clipboard) = Arrange(
            target,
            source,
            SftpClipboardMode.Cut,
            localizer,
            SftpTestKit.Directory("/src/a"),
            SftpTestKit.Directory("/src/b"),
            SftpTestKit.Directory("/src/c"));

        await viewModel.PasteClipboardAsync();

        Assert.Equal(["/src/c"], scripted.Deletes);
        Assert.Equal(
            localizer.Format("WarnRemoteNamesRefused", 3) + Environment.NewLine
                + localizer.Format("SftpCutSourceKeptForRefused", 3),
            viewModel.StatusText);
        SftpClipboardContent remaining = Assert.IsType<SftpClipboardContent>(clipboard.Current);
        Assert.Equal(
            ["/src/a", "/src/b"],
            remaining.Entries.Select(entry => entry.FullPath).Order(StringComparer.Ordinal).ToList());
    }

    [Fact]
    public async Task Cut_FromASourceThatCannotCount_SaysNothingAboutRefusals_AndDeletesTheRoot()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        ScriptedRemoteBrowser source = new();
        source.AddDirectory("/src/proj", SftpTestKit.File("/src/proj/ok.txt", 1));
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, RemoteClipboardService clipboard) = Arrange(
            target, source, SftpClipboardMode.Cut, localizer, SftpTestKit.Directory("/src/proj"));

        await viewModel.PasteClipboardAsync();

        Assert.Equal(["/src/proj"], source.Deletes);
        Assert.Null(clipboard.Current);
        Assert.Equal(localizer["SftpStatusPasteComplete"], viewModel.StatusText);
        Assert.False(viewModel.IsErrorStatus);
    }

    [Fact]
    public async Task Cut_WhenTheCountingListingFindsTheSourceSessionGone_ReportsItAndDeletesNothing()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        ScriptedRemoteBrowser scripted = new()
        {
            ListingFailure = path => path == "/src/proj" ? new ObjectDisposedException("session") : null,
        };
        RefusingRemoteBrowser source = new(scripted);
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, RemoteClipboardService clipboard) = Arrange(
            target, source, SftpClipboardMode.Cut, localizer, SftpTestKit.Directory("/src/proj"));

        await viewModel.PasteClipboardAsync();

        Assert.Equal(localizer["SftpErrorSourceSessionUnavailable"], viewModel.StatusText);
        Assert.True(viewModel.IsErrorStatus);
        Assert.Empty(scripted.Deletes);
        Assert.NotNull(clipboard.Current);
    }

    [Fact]
    public async Task Cut_WhenTheSourceSessionDropsOnALaterRoot_StillReportsTheRefusedNames_AndKeepsTheEarlierRoot()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        ScriptedRemoteBrowser scripted = new()
        {
            ListingFailure = path => path == "/src/b" ? new ObjectDisposedException("session") : null,
        };
        scripted.AddDirectory("/src/a", SftpTestKit.File("/src/a/ok.txt", 1));
        RefusingRemoteBrowser source = new(scripted);
        source.SetRefused("/src/a", 2);
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, RemoteClipboardService clipboard) = Arrange(
            target,
            source,
            SftpClipboardMode.Cut,
            localizer,
            SftpTestKit.Directory("/src/a"),
            SftpTestKit.Directory("/src/b"));

        await viewModel.PasteClipboardAsync();

        Assert.True(viewModel.IsErrorStatus);
        Assert.Equal(
            localizer["SftpErrorSourceSessionUnavailable"] + Environment.NewLine
                + localizer.Format("WarnRemoteNamesRefused", 2),
            viewModel.StatusText);
        Assert.Empty(scripted.Deletes);
        Assert.Equal(2, Assert.IsType<SftpClipboardContent>(clipboard.Current).Entries.Count);
    }

    [Fact]
    public async Task Cut_WhenALaterRootIsCancelled_StillReportsTheRefusedNames_AndKeepsTheEarlierRoot()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        ScriptedRemoteBrowser scripted = new()
        {
            ListingFailure = path => path == "/src/b" ? new OperationCanceledException() : null,
        };
        scripted.AddDirectory("/src/a", SftpTestKit.File("/src/a/ok.txt", 1));
        RefusingRemoteBrowser source = new(scripted);
        source.SetRefused("/src/a", 2);
        NoClobberTargetBrowser target = new();
        (EmbeddedSftpViewModel viewModel, RemoteClipboardService clipboard) = Arrange(
            target,
            source,
            SftpClipboardMode.Cut,
            localizer,
            SftpTestKit.Directory("/src/a"),
            SftpTestKit.Directory("/src/b"));

        await viewModel.PasteClipboardAsync();

        Assert.False(viewModel.IsErrorStatus);
        Assert.Equal(
            localizer["SftpStatusTransferCancelled"] + Environment.NewLine
                + localizer.Format("WarnRemoteNamesRefused", 2),
            viewModel.StatusText);
        Assert.Empty(scripted.Deletes);
        Assert.Equal(2, Assert.IsType<SftpClipboardContent>(clipboard.Current).Entries.Count);
    }

    [Fact]
    public void TheCrossPasteLogLines_CarryNoPathNameOrMessage()
    {
        string source = File.ReadAllText(Path.Combine(
            FindRepoRoot(), "src", "Heimdall.App", "ViewModels", "EmbeddedSftpViewModel.Clipboard.cs"));

        // The lines in scope must exist: a pattern that matches nothing proves nothing.
        Assert.True(source.Split("during cross-endpoint paste").Length >= 3, "the cross-paste log lines were not reached");
        Assert.True(source.Split("cross-endpoint cut left").Length >= 2, "the cut log line was not reached");
        Assert.True(source.Split("failed to delete staging file").Length >= 2, "the staging log line was not reached");

        Assert.DoesNotMatch(
            @"FileLogger\.Warn\(\s*\$""(?:EmbeddedSFTP skipped unsupported remote entry '\{path\}' during cross-endpoint|EmbeddedSFTP cross-endpoint cut left source '\{sourcePath\}'|\[CrossServerPaste\] failed to delete staging file '\{path\}')",
            source);
        Assert.True(source.Split("unsupported remote entries during").Length >= 4, "the same-endpoint and duplicate log lines were not reached");
        Assert.DoesNotMatch(
            @"FileLogger\.Warn\(\s*\$""EmbeddedSFTP skipped unsupported remote entry '\{path\}' during (?:same-endpoint paste|duplicate)",
            source);
        Assert.DoesNotMatch(
            @"FileLogger\.Warn\(\s*\$""\[CrossServerPaste\][^""\r\n]*\.Message",
            source);
    }

    private static RefusingRemoteBrowser SourceWithRefusals(string directory, int refused)
    {
        ScriptedRemoteBrowser scripted = new();
        scripted.AddDirectory(directory, SftpTestKit.File(directory + "/ok.txt", 1));
        RefusingRemoteBrowser browser = new(scripted);
        browser.SetRefused(directory, refused);
        return browser;
    }

    private static (EmbeddedSftpViewModel ViewModel, RemoteClipboardService Clipboard) Arrange(
        NoClobberTargetBrowser target,
        IRemoteBrowser source,
        SftpClipboardMode mode,
        LocalizationManager localizer,
        params SftpFileInfo[] entries)
    {
        RemoteClipboardService clipboard = new();
        EmbeddedSftpViewModel viewModel = new(new FakeUiDispatcher(), clipboard)
        {
            CurrentPath = "/dst",
            IsConnected = true,
            UnfilteredEntries = [],
        };
        SetField(viewModel, "_browser", target);
        SetField(viewModel, "_localizer", localizer);
        MethodInfo? setKey = typeof(EmbeddedSftpViewModel).GetMethod(
            "SetEndpointKey",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(setKey);
        setKey!.Invoke(viewModel, [TargetEndpoint]);
        clipboard.Set(new SftpClipboardContent(entries, "/src", mode, SourceEndpoint, source));
        return (viewModel, clipboard);
    }

    private static void SetField(EmbeddedSftpViewModel viewModel, string name, object value)
    {
        FieldInfo? field = typeof(EmbeddedSftpViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field!.SetValue(viewModel, value);
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Heimdall.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
