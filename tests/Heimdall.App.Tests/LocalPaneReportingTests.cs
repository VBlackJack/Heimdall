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

using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Xml.Linq;
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels;
using Heimdall.App.Views;
using Heimdall.Core.Localization;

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
        string handler = ViewSource.HandlerBody(ViewLogic(), "private void OnCtxCopy(");

        Assert.Contains("_viewModel.ReportCopyFilesResult(copied: true)", handler, StringComparison.Ordinal);
        Assert.Contains("_viewModel.ReportCopyFilesResult(copied: false)", handler, StringComparison.Ordinal);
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
        string handler = ViewSource.HandlerBody(ViewLogic(), "private async void OnCtxPaste(");

        Assert.Contains("RequestsMove(Clipboard.GetDataObject())", handler, StringComparison.Ordinal);
        Assert.Contains("moveRequested: moveRequested", handler, StringComparison.Ordinal);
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
            Assert.Throws<IOException>(() => LocalFileCopy.Copy(incoming, target, overwrite: true));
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

        LocalFileCopy.Copy(incoming, target, overwrite: true);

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
                () => LocalFileCopy.Copy(incoming, target, overwrite: true));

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

        LocalFileCopy.Copy(incoming, target, overwrite: false);

        Assert.Equal(written, File.GetLastWriteTimeUtc(target));
        Assert.Equal("zone", File.ReadAllText(target + ":Zone.Identifier"));
    }

    [Fact]
    public void ThePaste_CopiesThroughTheStagedCopy()
    {
        string code = ViewModelLogic();

        Assert.DoesNotContain("File.Copy(", code, StringComparison.Ordinal);
        Assert.Contains("LocalFileCopy.Copy(", code, StringComparison.Ordinal);
    }

    private const int LargeFileLength = 8 * 1024 * 1024;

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
    }

    private sealed class Pane : IDisposable
    {
        private readonly SftpTestKit.ScratchFolder _scratch = new();

        private Pane(LocalizationManager localizer)
        {
            Localizer = localizer;
            ViewModel = new LocalFileBrowserViewModel(_scratch.Path, localizer);
            ViewModel.SetDialogService(Dialogs);
        }

        public string Folder => _scratch.Path;

        public LocalizationManager Localizer { get; }

        public LocalFileBrowserViewModel ViewModel { get; }

        public Dialogs Dialogs { get; } = new();

        public static async Task<Pane> OpenAsync()
        {
            Pane pane = new(await SftpTestKit.LoadLocalizerAsync());
            await pane.ViewModel.LoadDirectory(pane.Folder);
            return pane;
        }

        public void Dispose() => _scratch.Dispose();
    }
}
