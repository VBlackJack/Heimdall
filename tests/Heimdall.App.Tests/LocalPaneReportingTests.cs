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

using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Xml.Linq;
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.App.Views;
using Heimdall.Core.Localization;
using Heimdall.Sftp;
using Microsoft.Win32.SafeHandles;

namespace Heimdall.App.Tests;

/// <summary>
/// What the local pane says, and what it leaves on disk, when a delete, a load, a copy to the
/// clipboard or a paste does not do what was asked.
/// </summary>
public sealed class LocalPaneReportingTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public async Task AFolderDeleteThatFailsPartWay_SaysContentMayBeGone()
    {
        using Pane pane = await Pane.OpenAsync();
        string folder = Directory.CreateDirectory(Path.Combine(pane.Folder, "project")).FullName;
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        File.WriteAllText(Path.Combine(folder, "b.txt"), "b");
        await pane.ViewModel.Refresh();
        pane.Dialogs.Answer = true;

        using (new FileStream(Path.Combine(folder, "b.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await pane.ViewModel.DeleteEntriesAsync([.. pane.ViewModel.Files]);
        }

        string error = Assert.Single(pane.Dialogs.Errors);
        Assert.StartsWith("Could not delete all of \"project\"", error, StringComparison.Ordinal);
        Assert.Contains("may already be deleted", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALinkThatCannotBeDeleted_IsNotSaidToHaveLostContent()
    {
        using Pane pane = await Pane.OpenAsync();
        using SftpTestKit.ScratchFolder linked = new();
        File.WriteAllText(Path.Combine(linked.Path, "keep.txt"), "x");
        string junction = Path.Combine(pane.Folder, "current");
        CreateJunction(junction, linked.Path);
        File.SetAttributes(junction, File.GetAttributes(junction) | FileAttributes.ReadOnly);
        await pane.ViewModel.Refresh();
        pane.Dialogs.Answer = true;

        try
        {
            await pane.ViewModel.DeleteEntriesAsync([.. pane.ViewModel.Files]);

            string error = Assert.Single(pane.Dialogs.Errors);
            Assert.DoesNotContain("may already be deleted", error, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(linked.Path, "keep.txt")));
        }
        finally
        {
            File.SetAttributes(junction, File.GetAttributes(junction) & ~FileAttributes.ReadOnly);
            Directory.Delete(junction);
        }
    }

    [Fact]
    public async Task AFolderThatCannotBeLoaded_IsShownAsAnError_UntilALoadWorks()
    {
        using Pane pane = await Pane.OpenAsync();

        await pane.ViewModel.LoadDirectory(Path.Combine(pane.Folder, "missing"));

        Assert.True(pane.ViewModel.IsErrorStatus);

        await pane.ViewModel.Refresh();

        Assert.False(pane.ViewModel.IsErrorStatus);
    }

    [Fact]
    public void TheStatusBarPoliteness_IsAStyleSetter_SoThatAnErrorCanRaiseIt()
    {
        XDocument markup = XDocument.Load(Path.Combine(
            ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "LocalFileBrowserView.xaml"));
        XElement bar = ViewSource.NamedElement(markup, "StatusBarText");

        // A value written on the element is a local value, which no style trigger can replace.
        Assert.Null(bar.Attribute("AutomationProperties.LiveSetting"));
        XElement style = bar.Descendants(Presentation + "Style").Single();
        Assert.Contains(
            style.Elements(Presentation + "Setter"),
            setter => (string?)setter.Attribute("Property") == "AutomationProperties.LiveSetting"
                && (string?)setter.Attribute("Value") == "Polite");
    }

    [Fact]
    public async Task ACopyTheClipboardRefuses_IsSaid_UntilACopyWorks()
    {
        using Pane pane = await Pane.OpenAsync();

        pane.ViewModel.ReportCopyFilesResult(copied: false);

        Assert.Equal(pane.Localizer["FileBrowserCopyFilesFailed"], pane.ViewModel.StatusText);
        Assert.True(pane.ViewModel.IsErrorStatus);

        pane.ViewModel.ReportCopyFilesResult(copied: true);

        Assert.NotEqual(pane.Localizer["FileBrowserCopyFilesFailed"], pane.ViewModel.StatusText);
        Assert.False(pane.ViewModel.IsErrorStatus);
    }

    [Fact]
    public void TheCopyHandler_ReportsBothOutcomesToThePane()
    {
        string handler = SourceStatements.Method(ViewLogic(), "private void OnCtxCopy(");

        string flat = Flatten(handler);

        SourceStatements.AssertStatementChain(flat, "try{", Flatten("_viewModel.ReportCopyFilesResult(copied: true);"));
        SourceStatements.AssertStatementChain(
            flat,
            Flatten("catch (ExternalException ex)"),
            Flatten("_viewModel.ReportCopyFilesResult(copied: false);"));
    }

    [Fact]
    public async Task ASourceThatCanNoLongerBeReached_IsNamed_AndTheOthersAreCopied()
    {
        using Pane pane = await Pane.OpenAsync();
        using SftpTestKit.ScratchFolder source = new();
        string there = Path.Combine(source.Path, "there.txt");
        File.WriteAllText(there, "x");

        await pane.ViewModel.PasteFilesAsync([there, Path.Combine(source.Path, "gone.txt")]);

        Assert.True(File.Exists(Path.Combine(pane.Folder, "there.txt")));
        string error = Assert.Single(pane.Dialogs.Errors);
        Assert.Contains("gone.txt", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2, true)] // Cut in Explorer.
    [InlineData(5, false)] // Copy in Explorer: copy or link.
    public void TheDropEffectOfTheClipboard_TellsACutFromACopy(int effect, bool move)
    {
        System.Windows.DataObject data = new();
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(effect)));

        Assert.Equal(move, LocalFileBrowserView.RequestsMove(data));
    }

    [Fact]
    public void AClipboardWithNoDropEffect_IsACopy()
    {
        Assert.False(LocalFileBrowserView.RequestsMove(new System.Windows.DataObject()));
        Assert.False(LocalFileBrowserView.RequestsMove(null));
    }

    [Fact]
    public async Task PastingCutFiles_KeepsTheOriginals_AndSaysSo()
    {
        using Pane pane = await Pane.OpenAsync();
        using SftpTestKit.ScratchFolder source = new();
        string file = Path.Combine(source.Path, "a.txt");
        File.WriteAllText(file, "x");

        await pane.ViewModel.PasteFilesAsync([file], moveRequested: true);

        Assert.True(File.Exists(file));
        Assert.True(File.Exists(Path.Combine(pane.Folder, "a.txt")));
        Assert.Equal(pane.Localizer["FileBrowserPasteCutKeptOriginals"], pane.ViewModel.StatusText);
        Assert.False(pane.ViewModel.IsErrorStatus);
    }

    [Fact]
    public void ThePasteHandler_PassesOnThatTheFilesWereCut()
    {
        string handler = SourceStatements.Method(ViewLogic(), "private async void OnCtxPaste(");

        SourceStatements.AssertStatementChain(
            Flatten(handler),
            "try{",
            Flatten("bool moveRequested = RequestsMove(Clipboard.GetDataObject());"));
        SourceStatements.AssertStatementChain(
            Flatten(handler),
            "try{",
            Flatten("await _viewModel.PasteFilesAsync(fileList.Cast<string>().ToList(), moveRequested: moveRequested);"));
    }

    [Fact]
    public void AReplaceThatFailsHalfWay_KeepsThePreviousVersion()
    {
        using SftpTestKit.ScratchFolder source = new();
        using SftpTestKit.ScratchFolder folder = new();
        string incoming = Path.Combine(source.Path, "image.iso");
        File.WriteAllBytes(incoming, new byte[LargeFileLength]);
        string target = Path.Combine(folder.Path, "image.iso");
        File.WriteAllText(target, "previous");

        // A locked range lets the copy start and fails it when it gets there, as a dropped share does.
        using (FileStream held = new(incoming, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            held.Lock(LargeFileLength / 2, LargeFileLength / 2);
            Assert.Throws<IOException>(() => LocalFileCopy.Copy(incoming, target, overwrite: true, CancellationToken.None));
        }

        Assert.Equal("previous", File.ReadAllText(target));
        Assert.Equal([target], Directory.GetFiles(folder.Path));
    }

    [Fact]
    public void AReplace_KeepsTheTargetsOwnPermissions()
    {
        using SftpTestKit.ScratchFolder source = new();
        using SftpTestKit.ScratchFolder folder = new();
        string incoming = Path.Combine(source.Path, "secret.txt");
        File.WriteAllText(incoming, "new");
        string target = Path.Combine(folder.Path, "secret.txt");
        File.WriteAllText(target, "previous");
        FileInfo info = new(target);
        FileSecurity restricted = new();
        restricted.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        restricted.AddAccessRule(new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, AccessControlType.Allow));
        info.SetAccessControl(restricted);

        LocalFileCopy.Copy(incoming, target, overwrite: true, CancellationToken.None);

        Assert.Equal("new", File.ReadAllText(target));
        FileSecurity after = new FileInfo(target).GetAccessControl();
        Assert.True(after.AreAccessRulesProtected);
        Assert.Single(after.GetAccessRules(true, true, typeof(SecurityIdentifier)));
    }

    [Fact]
    public void AReadOnlyTarget_IsStillRefused()
    {
        using SftpTestKit.ScratchFolder source = new();
        using SftpTestKit.ScratchFolder folder = new();
        string incoming = Path.Combine(source.Path, "a.txt");
        File.WriteAllText(incoming, "new");
        string target = Path.Combine(folder.Path, "a.txt");
        File.WriteAllText(target, "previous");
        File.SetAttributes(target, FileAttributes.ReadOnly);

        try
        {
            Assert.Throws<UnauthorizedAccessException>(
                () => LocalFileCopy.Copy(incoming, target, overwrite: true, CancellationToken.None));

            Assert.Equal("previous", File.ReadAllText(target));
            Assert.Equal([target], Directory.GetFiles(folder.Path));
        }
        finally
        {
            File.SetAttributes(target, FileAttributes.Normal);
        }
    }

    [Fact]
    public void ACopy_KeepsTheTimestampAndTheAlternateStreams()
    {
        using SftpTestKit.ScratchFolder source = new();
        using SftpTestKit.ScratchFolder folder = new();
        string incoming = Path.Combine(source.Path, "a.txt");
        File.WriteAllText(incoming, "x");
        File.WriteAllText(incoming + ":Zone.Identifier", "zone");
        DateTime written = new(2020, 5, 4, 3, 2, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(incoming, written);
        string target = Path.Combine(folder.Path, "a.txt");

        LocalFileCopy.Copy(incoming, target, overwrite: false, CancellationToken.None);

        Assert.Equal(written, File.GetLastWriteTimeUtc(target));
        Assert.Equal("zone", File.ReadAllText(target + ":Zone.Identifier"));
    }

    [Fact]
    public void ThePaste_CopiesThroughTheStagedCopy()
    {
        Assert.DoesNotContain("File.Copy(", ViewModelLogic(), StringComparison.Ordinal);
    }

    [Fact]
    public void ACopy_ReachesAPathLongerThanTheClassicLimit()
    {
        using SftpTestKit.ScratchFolder source = new();
        using SftpTestKit.ScratchFolder folder = new();
        string incoming = Path.Combine(source.Path, "a.txt");
        File.WriteAllText(incoming, "x");
        string deep = Directory.CreateDirectory(Path.Combine(folder.Path, new string('d', 120), new string('e', 120))).FullName;
        string target = Path.Combine(deep, "a.txt");

        LocalFileCopy.Copy(incoming, target, overwrite: false, CancellationToken.None);

        Assert.Equal("x", File.ReadAllText(target));
    }

    [Fact]
    public async Task ARunningPaste_IsShownAsBusy_AndASecondOneIsRefused()
    {
        LocalCopyRegistry copies = new();
        using Pane pane = await Pane.OpenAsync(copies);
        using SftpTestKit.ScratchFolder source = new();
        string first = Path.Combine(source.Path, "first.txt");
        string second = Path.Combine(source.Path, "second.txt");
        File.WriteAllText(first, "x");
        File.WriteAllText(second, "x");

        // A collision keeps the paste on its question for as long as the test needs it there.
        File.WriteAllText(Path.Combine(pane.Folder, "first.txt"), "previous");
        HeldConflictQuestion question = HeldConflictQuestion.InstallOn(pane.ViewModel);

        Task running = pane.ViewModel.PasteFilesAsync([first]);
        await question.Asked.WaitAsync(StepTimeout);

        Assert.True(pane.ViewModel.IsPasteRunning);
        Assert.True(pane.ViewModel.IsBusy);
        Assert.True(copies.HasRunning);
        Assert.Equal(pane.Localizer["FileBrowserPasteRunning"], pane.ViewModel.StatusText);

        Task refused = pane.ViewModel.PasteFilesAsync([second]);

        Assert.True(refused.IsCompleted);
        Assert.Equal(pane.Localizer["FileBrowserPasteAlreadyRunning"], pane.ViewModel.StatusText);
        question.GiveUp();
        await running.WaitAsync(StepTimeout);

        Assert.False(File.Exists(Path.Combine(pane.Folder, "second.txt")));
        Assert.False(pane.ViewModel.IsPasteRunning);
        Assert.False(copies.HasRunning);
    }

    [Fact]
    public async Task ACancelledPaste_SaysWhatWasCopied_AndIsNotAnError()
    {
        using Pane pane = await Pane.OpenAsync();
        using SftpTestKit.ScratchFolder source = new();
        string[] files = [.. new[] { "a.txt", "b.txt" }.Select(name => Path.Combine(source.Path, name))];
        foreach (string file in files)
        {
            File.WriteAllText(file, "x");
        }

        // The paste cannot go past its listing until the held context is run.
        HeldContext held = new();
        Task running = held.Start(() => pane.ViewModel.PasteFilesAsync(files));
        pane.ViewModel.CancelPaste();
        held.RunUntilDone(running);
        await running;

        Assert.Empty(Directory.GetFiles(pane.Folder));
        Assert.Empty(pane.Dialogs.Errors);
        Assert.Equal(pane.Localizer.Format("FileBrowserPasteCancelled", 0, 2), pane.ViewModel.StatusText);
        Assert.False(pane.ViewModel.IsErrorStatus);
    }

    [Fact]
    public async Task APasteCancelledWhileCopying_KeepsWhatWasCopied_AndLeavesNoPartialFile()
    {
        using Pane pane = await Pane.OpenAsync();
        using SftpTestKit.ScratchFolder source = new();
        string first = Path.Combine(source.Path, "a.txt");
        string second = Path.Combine(source.Path, "b.iso");
        File.WriteAllText(first, "x");
        File.WriteAllBytes(second, new byte[LargeFileLength]);

        Task running;
        using (HeldFile hold = HeldFile.Hold(second))
        {
            running = pane.ViewModel.PasteFilesAsync([first, second]);
            hold.WaitUntilOpened();
            pane.ViewModel.CancelPaste();
        }

        await running.WaitAsync(StepTimeout);

        Assert.Equal([Path.Combine(pane.Folder, "a.txt")], Directory.GetFiles(pane.Folder));
        Assert.Empty(pane.Dialogs.Errors);
        Assert.Equal(pane.Localizer.Format("FileBrowserPasteCancelled", 1, 2), pane.ViewModel.StatusText);
        Assert.False(pane.ViewModel.IsErrorStatus);
    }

    [Fact]
    public async Task AnExitThatStopsAPasteWithAFailure_ShowsNoDialog()
    {
        LocalCopyRegistry copies = new();
        using Pane pane = await Pane.OpenAsync(copies);
        using SftpTestKit.ScratchFolder source = new();
        string unreadable = Path.Combine(source.Path, "a.txt");
        string second = Path.Combine(source.Path, "b.iso");
        File.WriteAllText(unreadable, "x");
        File.WriteAllBytes(second, new byte[LargeFileLength]);
        using FileStream locked = new(unreadable, FileMode.Open, FileAccess.Read, FileShare.None);

        Task running;
        Task<bool> exit;
        using (HeldFile hold = HeldFile.Hold(second))
        {
            running = pane.ViewModel.PasteFilesAsync([unreadable, second]);
            hold.WaitUntilOpened();
            exit = NewConnections(new Dialogs(), copies).ConfirmCloseForExitAsync(workspaceLocked: true);
        }

        await running.WaitAsync(StepTimeout);
        Assert.True(await exit.WaitAsync(StepTimeout));

        Assert.Empty(pane.Dialogs.Errors);
        Assert.Empty(Directory.GetFiles(pane.Folder));
        Assert.False(pane.ViewModel.IsPasteRunning);
    }

    // A loaded library can be renamed but not deleted, so the swap succeeds and the old one stays.
    [Fact]
    public async Task ReplacingALoadedLibrary_SaysThePreviousVersionWasKept()
    {
        using Pane pane = await Pane.OpenAsync();
        using SftpTestKit.ScratchFolder source = new();
        string incoming = Path.Combine(source.Path, "plugin.dll");
        File.WriteAllText(incoming, "new");
        string target = Path.Combine(pane.Folder, "plugin.dll");
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), target);
        ReplaceAll.InstallOn(pane.ViewModel);

        IntPtr library = NativeLibrary.Load(target);
        try
        {
            await pane.ViewModel.PasteFilesAsync([incoming]).WaitAsync(StepTimeout);

            string kept = Assert.Single(Directory.GetFiles(pane.Folder, "*.bak"));
            Assert.Equal("new", File.ReadAllText(target));
            Assert.Equal(
                pane.Localizer.Format("FileBrowserPasteKeptPreviousOne", 1, Path.GetFileName(kept)),
                Assert.Single(pane.Dialogs.Warnings));
            Assert.Empty(pane.Dialogs.Errors);
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    // The update flow stops the copies first, and stays open when the installer cannot be started.
    [Fact]
    public async Task AnExitThatStopsAPaste_StillSaysHowFarItGot_ForAPaneThatStaysOpen()
    {
        LocalCopyRegistry copies = new();
        using Pane pane = await Pane.OpenAsync(copies);
        using SftpTestKit.ScratchFolder source = new();
        string first = Path.Combine(source.Path, "a.txt");
        string second = Path.Combine(source.Path, "b.iso");
        File.WriteAllText(first, "x");
        File.WriteAllBytes(second, new byte[LargeFileLength]);

        Task running;
        Task stopped;
        using (HeldFile hold = HeldFile.Hold(second))
        {
            running = pane.ViewModel.PasteFilesAsync([first, second]);
            hold.WaitUntilOpened();
            stopped = copies.CancelAllAsync();
        }

        await running.WaitAsync(StepTimeout);
        await stopped.WaitAsync(StepTimeout);

        Assert.Equal(pane.Localizer.Format("FileBrowserPasteCancelled", 1, 2), pane.ViewModel.StatusText);
        Assert.Equal("a.txt", Assert.Single(pane.ViewModel.Files).Name);
        Assert.Empty(pane.Dialogs.Errors);
    }

    [Fact]
    public void AStrandedReplace_KeepsTheStagedCopy()
    {
        using SftpTestKit.ScratchFolder source = new();
        using SftpTestKit.ScratchFolder folder = new();
        string incoming = Path.Combine(source.Path, "a.txt");
        File.WriteAllText(incoming, "new");
        string target = Path.Combine(folder.Path, "a.txt");
        File.WriteAllText(target, "previous");
        string? staged = null;

        Assert.Throws<LocalReplaceStrandedException>(() => LocalFileCopy.Copy(
            incoming,
            target,
            overwrite: true,
            CancellationToken.None,
            (temp, final, _) =>
            {
                staged = temp;
                File.Delete(final);
                throw new LocalReplaceStrandedException(final, null, temp, new IOException("held"));
            }));

        Assert.Equal("new", File.ReadAllText(staged!));
    }

    [Fact]
    public async Task AStrandedReplace_NamesTheTargetAndBothKeptFiles()
    {
        LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
        LocalReplaceStrandedException stranded = new("target.txt", "previous.bak", "staged.part", new IOException("held"));

        string text = LocalFileBrowserViewModel.DescribeStranded(key => localizer[key], stranded);

        Assert.Equal(
            string.Join(
                ' ',
                localizer.Format("FileBrowserPasteReplaceStranded", "target.txt"),
                localizer.Format("FileBrowserPasteReplaceStrandedPrevious", "previous.bak"),
                localizer.Format("FileBrowserPasteReplaceStrandedNew", "staged.part")),
            text);
    }

    // Listed last, after more ordinary failures than the dialog lists: it still comes first, since
    // the sentence is the only place where its two kept files are named.
    [Fact]
    public async Task AStrandedReplaceAfterManyFailures_IsListedFirstAndNamesBothKeptFiles()
    {
        using Pane pane = await Pane.OpenAsync();
        Type reportType = typeof(LocalFileBrowserViewModel)
            .GetNestedType("PasteCopyReport", BindingFlags.NonPublic)!;
        object report = Activator.CreateInstance(reportType, nonPublic: true)!;
        var failures = (List<(string Name, Exception Error)>)reportType.GetProperty("Failures")!.GetValue(report)!;
        for (int index = 1; index <= 6; index++)
        {
            failures.Add(($"{index}.txt", new IOException($"refused {index}")));
        }

        failures.Add(("a.txt", new LocalReplaceStrandedException(
            "target.txt", "previous.bak", "staged.part", new IOException("held"))));
        reportType.GetProperty("TotalFiles")!.SetValue(report, failures.Count);

        string text = (string)typeof(LocalFileBrowserViewModel)
            .GetMethod("BuildPasteIncompleteText", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(pane.ViewModel, [report])!;

        string stranded = string.Join(
            ' ',
            pane.Localizer.Format("FileBrowserPasteReplaceStranded", "target.txt"),
            pane.Localizer.Format("FileBrowserPasteReplaceStrandedPrevious", "previous.bak"),
            pane.Localizer.Format("FileBrowserPasteReplaceStrandedNew", "staged.part"));
        string listed = string.Join(
            Environment.NewLine,
            [$"a.txt: {stranded}", .. Enumerable.Range(1, 4).Select(index => $"{index}.txt: refused {index}")]);
        Assert.Equal(
            pane.Localizer.Format("FileBrowserPasteIncomplete", 0, 7, listed)
                + Environment.NewLine
                + pane.Localizer.Format("FileBrowserPasteIncompleteMore", 2),
            text);
    }

    [Fact]
    public async Task AnExitDuringTheListing_ShowsNoDialog()
    {
        LocalCopyRegistry copies = new();
        using Pane pane = await Pane.OpenAsync(copies);
        using SftpTestKit.ScratchFolder source = new();
        string missing = Path.Combine(source.Path, "gone.txt");

        HeldContext held = new();
        Task running = held.Start(() => pane.ViewModel.PasteFilesAsync([missing]));
        Task stopped = copies.CancelAllAsync();
        held.RunUntilDone(running);
        await running;
        await stopped.WaitAsync(StepTimeout);

        Assert.Empty(pane.Dialogs.Errors);
    }

    [Fact]
    public void AReadOnlyTarget_IsRefusedBeforeTheSourceIsRead()
    {
        using SftpTestKit.ScratchFolder source = new();
        using SftpTestKit.ScratchFolder folder = new();
        string target = Path.Combine(folder.Path, "a.txt");
        File.WriteAllText(target, "previous");
        File.SetAttributes(target, FileAttributes.ReadOnly);

        try
        {
            // A source that is not there: a copy that started would report that instead.
            Assert.Throws<UnauthorizedAccessException>(() => LocalFileCopy.Copy(
                Path.Combine(source.Path, "missing.txt"), target, overwrite: true, CancellationToken.None));
        }
        finally
        {
            File.SetAttributes(target, FileAttributes.Normal);
        }
    }

    [Fact]
    public void ACancelledReplace_ReachesTheCopyItself_AndKeepsThePreviousVersion()
    {
        using SftpTestKit.ScratchFolder source = new();
        using SftpTestKit.ScratchFolder folder = new();
        string incoming = Path.Combine(source.Path, "image.iso");
        File.WriteAllBytes(incoming, new byte[LargeFileLength]);
        string target = Path.Combine(folder.Path, "image.iso");
        File.WriteAllText(target, "previous");
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => LocalFileCopy.Copy(incoming, target, overwrite: true, cancelled.Token));

        Assert.Equal("previous", File.ReadAllText(target));
        Assert.Equal([target], Directory.GetFiles(folder.Path));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Exit_AsksWhileACopyRuns_AndOnlyAYesStopsIt(bool answer, bool stopped)
    {
        LocalCopyRegistry copies = new();
        Dialogs dialogs = new() { Answer = answer };
        using LocalCopyOperation copy = copies.Begin();
        using CancellationTokenRegistration end = copy.Token.Register(copy.Dispose);

        bool allowed = await NewConnections(dialogs, copies).ConfirmCloseForExitAsync();

        Assert.Equal(answer, allowed);
        Assert.Single(dialogs.LabeledCalls);
        Assert.Equal(stopped, copy.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task ExitWhileLocked_AsksNothing_AndStopsTheCopy()
    {
        LocalCopyRegistry copies = new();
        Dialogs dialogs = new();
        using LocalCopyOperation copy = copies.Begin();
        using CancellationTokenRegistration end = copy.Token.Register(copy.Dispose);

        bool allowed = await NewConnections(dialogs, copies).ConfirmCloseForExitAsync(workspaceLocked: true);

        Assert.True(allowed);
        Assert.Empty(dialogs.LabeledCalls);
        Assert.Empty(dialogs.PlainTitles);
        Assert.True(copy.Token.IsCancellationRequested);
        Assert.False(copies.HasRunning);
    }

    [Fact]
    public void TheApplication_SharesOneRegistryBetweenThePanesAndTheExit()
    {
        string services = SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "App.xaml.cs"),
            "private void ConfigureServices(");
        string pane = SourceStatements.Method(ViewLogic(), "public LocalFileBrowserView(string startPath");

        SourceStatements.AssertStatementChain(services, "services.AddSingleton(LocalCopyRegistry.Shared);");
        SourceStatements.AssertStatementChain(
            pane,
            "_viewModel = new LocalFileBrowserViewModel(startPath, localizer, editorPath, LocalCopyRegistry.Shared);");
    }

    [Fact]
    public void ThePane_ShowsARunningPaste_AndOffersToCancelIt()
    {
        XDocument markup = XDocument.Load(Path.Combine(
            ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "LocalFileBrowserView.xaml"));

        Assert.StartsWith(
            "{Binding IsBusy,",
            (string?)ViewSource.NamedElement(markup, "LoadingBar").Attribute("Visibility"),
            StringComparison.Ordinal);
        XElement cancel = ViewSource.NamedElement(markup, "CancelPasteButton");
        Assert.Equal("OnCancelPasteClick", (string?)cancel.Attribute("Click"));
        Assert.StartsWith("{Binding IsPasteRunning,", (string?)cancel.Attribute("Visibility"), StringComparison.Ordinal);
    }

    private static ConnectionViewModel NewConnections(Dialogs dialogs, LocalCopyRegistry copies) =>
        new(
            new LocalizationManager(),
            dialogs,
            new ConnectionViewModelCloseTests.TrackingSplitService(),
            new PaneCloseArbiter(),
            new SessionWindowService(static (_, _) => { }, static () => []),
            copies);

    private const int LargeFileLength = 8 * 1024 * 1024;

    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

    private static string Flatten(string text) => string.Concat(text.Where(character => !char.IsWhiteSpace(character)));

    private static string ViewLogic() => ViewSource.WithoutCommentsAndLiterals(File.ReadAllText(Path.Combine(
        ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "LocalFileBrowserView.xaml.cs")));

    private static string ViewModelLogic() => ViewSource.WithoutCommentsAndLiterals(File.ReadAllText(Path.Combine(
        ViewSource.RepoRoot(), "src", "Heimdall.App", "ViewModels", "LocalFileBrowserViewModel.cs")));

    private static void CreateJunction(string link, string target)
    {
        ProcessStartInfo start = new(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in new[] { "/c", "mklink", "/J", link, target })
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    /// <summary>A conflict question that is not answered until the test says so.</summary>
    private sealed class HeldConflictQuestion : IFileConflictDialogPresenter
    {
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<FileConflictDialogResult?> _answer =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Asked => _asked.Task;

        // The pane creates its presenter on first use and takes none from outside.
        public static HeldConflictQuestion InstallOn(LocalFileBrowserViewModel viewModel)
        {
            HeldConflictQuestion question = new();
            typeof(LocalFileBrowserViewModel)
                .GetField("_fileConflictDialogPresenter", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(viewModel, question);
            return question;
        }

        public Task<FileConflictDialogResult?> ShowAsync(FileConflictDialogViewModel viewModel)
        {
            _asked.TrySetResult();
            return _answer.Task;
        }

        public void GiveUp() => _answer.TrySetResult(null);
    }

    /// <summary>Answers every conflict question with Replace.</summary>
    private sealed class ReplaceAll : IFileConflictDialogPresenter
    {
        public static void InstallOn(LocalFileBrowserViewModel viewModel) =>
            typeof(LocalFileBrowserViewModel)
                .GetField("_fileConflictDialogPresenter", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(viewModel, new ReplaceAll());

        public Task<FileConflictDialogResult?> ShowAsync(FileConflictDialogViewModel viewModel) =>
            Task.FromResult<FileConflictDialogResult?>(new([new(0, FileConflictResolutionChoice.Replace)]));
    }

    /// <summary>Keeps the continuations of what it starts until the test runs them.</summary>
    private sealed class HeldContext : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _posted = [];

        public override void Post(SendOrPostCallback d, object? state) => _posted.Add((d, state));

        public Task Start(Func<Task> action)
        {
            SynchronizationContext? previous = Current;
            SetSynchronizationContext(this);
            try
            {
                return action();
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }

        public void RunUntilDone(Task task)
        {
            SynchronizationContext? previous = Current;
            SetSynchronizationContext(this);
            try
            {
                Stopwatch elapsed = Stopwatch.StartNew();
                while (!task.IsCompleted)
                {
                    Assert.True(elapsed.Elapsed < StepTimeout, "The held work did not finish.");
                    if (_posted.TryTake(out (SendOrPostCallback Callback, object? State) work, PollInterval))
                    {
                        work.Callback(work.State);
                    }
                }
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }
    }

    /// <summary>
    /// A batch opportunistic lock on a file: whoever opens it for its content waits until this is
    /// disposed, so a test can act while a copy is inside that file.
    /// </summary>
    private sealed class HeldFile : IDisposable
    {
        private const uint RequestBatchOplock = 0x00090008;
        private const int ErrorIoPending = 997;

        private readonly SafeFileHandle _file;
        private readonly ManualResetEvent _opened = new(false);
        private readonly IntPtr _overlapped;

        private HeldFile(string path)
        {
            _file = File.OpenHandle(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                FileOptions.Asynchronous);
            _overlapped = Marshal.AllocHGlobal(Marshal.SizeOf<NativeOverlapped>());
            // The low bit keeps the completion off the thread pool's port, which would take this
            // structure for one of its own and bring the test host down.
            Marshal.StructureToPtr(
                new NativeOverlapped { EventHandle = _opened.SafeWaitHandle.DangerousGetHandle() | 1 },
                _overlapped,
                fDeleteOld: false);
        }

        public static HeldFile Hold(string path)
        {
            HeldFile hold = new(path);
            bool completed = DeviceIoControl(
                hold._file, RequestBatchOplock, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, hold._overlapped);
            Assert.False(completed);
            Assert.Equal(ErrorIoPending, Marshal.GetLastWin32Error());
            return hold;
        }

        public void WaitUntilOpened() => Assert.True(_opened.WaitOne(StepTimeout), "Nothing opened the held file.");

        public void Dispose()
        {
            // Closing the handle gives the lock up and completes the pending request.
            _file.Dispose();
            Assert.True(_opened.WaitOne(StepTimeout));
            Marshal.FreeHGlobal(_overlapped);
            _opened.Dispose();
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(
            SafeFileHandle device,
            uint controlCode,
            IntPtr input,
            int inputSize,
            IntPtr output,
            int outputSize,
            out int returned,
            IntPtr overlapped);
    }

    private sealed class Dialogs : LabeledConfirmDialogServiceBase, IDialogService
    {
        public List<string> Errors { get; } = [];

        public Task<bool> ShowConfirmAsync(
            string title,
            string message,
            string severity,
            string confirmLabel,
            string declineLabel)
            => Record(new LabeledConfirmCall(title, message, severity, confirmLabel, declineLabel, Topmost: false));

        public new void ShowError(string title, string message) => Errors.Add(message);

        public List<string> Warnings { get; } = [];

        public new void ShowWarning(string title, string message) => Warnings.Add(message);
    }

    private sealed class Pane : IDisposable
    {
        private readonly SftpTestKit.ScratchFolder _scratch = new();

        private Pane(LocalizationManager localizer, LocalCopyRegistry? copies)
        {
            Localizer = localizer;
            ViewModel = new LocalFileBrowserViewModel(_scratch.Path, localizer, copies: copies);
            ViewModel.SetDialogService(Dialogs);
        }

        public string Folder => _scratch.Path;

        public LocalizationManager Localizer { get; }

        public LocalFileBrowserViewModel ViewModel { get; }

        public Dialogs Dialogs { get; } = new();

        public static async Task<Pane> OpenAsync(LocalCopyRegistry? copies = null)
        {
            Pane pane = new(await SftpTestKit.LoadLocalizerAsync(), copies);
            await pane.ViewModel.LoadDirectory(pane.Folder);
            return pane;
        }

        public void Dispose() => _scratch.Dispose();
    }
}
