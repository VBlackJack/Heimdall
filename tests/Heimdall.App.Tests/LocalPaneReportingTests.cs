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
