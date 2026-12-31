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
using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels;
using Heimdall.Core.Localization;

namespace Heimdall.App.Tests;

/// <summary>
/// The local pane of an SFTP tab: what it asks before it destroys, and what it says about a paste or
/// a typed path that did not do what was asked.
/// </summary>
public sealed class LocalFileBrowserPaneActionTests
{
    private const string PasteMember = "public async Task PasteFilesAsync(";

    [Fact]
    public async Task DeletingSeveralEntries_AsksOnceWithNamedButtons_AndDecliningKeepsThemAll()
    {
        using Pane pane = await Pane.OpenAsync("a.txt", "b.txt", "c.txt");

        await pane.ViewModel.DeleteEntriesAsync([.. pane.ViewModel.Files]);

        Assert.Equal(0, pane.Dialogs.PlainCallCount);
        LabeledConfirmCall call = Assert.Single(pane.Dialogs.LabeledCalls);
        Assert.Equal(pane.Localizer["BtnDelete"], call.ConfirmLabel);
        Assert.Equal(pane.Localizer["BtnCancel"], call.DeclineLabel);
        Assert.Contains("3 items", call.Message, StringComparison.Ordinal);
        Assert.Equal(3, Directory.GetFiles(pane.Folder).Length);
    }

    [Fact]
    public async Task DeletingOneEntry_NamesIt_AndAcceptingDeletesIt()
    {
        using Pane pane = await Pane.OpenAsync("a.txt");
        pane.Dialogs.Answer = true;
        pane.Dialogs.PlainAnswer = false;

        await pane.ViewModel.DeleteEntriesAsync([.. pane.ViewModel.Files]);

        LabeledConfirmCall call = Assert.Single(pane.Dialogs.LabeledCalls);
        Assert.Contains("a.txt", call.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(pane.Folder));
    }

    [Fact]
    public async Task RenamingOntoAFile_AsksToReplace_AndDecliningKeepsBoth()
    {
        using Pane pane = await Pane.OpenAsync("a.txt", "b.txt");
        pane.Dialogs.PlainAnswer = false;
        pane.Dialogs.Input = "b.txt";

        await pane.ViewModel.RenameEntryAsync(pane.ViewModel.Files.Single(entry => entry.Name == "a.txt"));

        LabeledConfirmCall call = Assert.Single(pane.Dialogs.LabeledCalls);
        Assert.Equal(pane.Localizer["DialogFileConflictActionReplace"], call.ConfirmLabel);
        Assert.Equal(pane.Localizer["BtnCancel"], call.DeclineLabel);
        Assert.Equal(2, Directory.GetFiles(pane.Folder).Length);
    }

    [Fact]
    public async Task AFileThatCannotBeCopied_DoesNotStopTheOthers_AndTheCountIsSaid()
    {
        using Pane pane = await Pane.OpenAsync();
        using SftpTestKit.ScratchFolder source = new();
        string tree = Directory.CreateDirectory(Path.Combine(source.Path, "proj")).FullName;
        File.WriteAllText(Path.Combine(tree, "a.txt"), "a");
        File.WriteAllText(Path.Combine(tree, "b.txt"), "b");
        File.WriteAllText(Path.Combine(tree, "c.txt"), "c");

        using (new FileStream(Path.Combine(tree, "b.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await pane.ViewModel.PasteFilesAsync([tree]);
        }

        Assert.True(File.Exists(Path.Combine(pane.Folder, "proj", "c.txt")));
        string error = Assert.Single(pane.Dialogs.Errors);
        Assert.Contains("2 of 3", error, StringComparison.Ordinal);
        Assert.Contains("b.txt", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFolderThatCannotBeCreated_SkipsItsContent_AndIsReportedOnce()
    {
        using Pane pane = await Pane.OpenAsync("not-a-folder");
        using SftpTestKit.ScratchFolder source = new();
        string tree = Directory.CreateDirectory(Path.Combine(source.Path, "proj")).FullName;
        File.WriteAllText(Path.Combine(tree, "a.txt"), "a");
        Directory.CreateDirectory(Path.Combine(tree, "sub"));
        File.WriteAllText(Path.Combine(tree, "sub", "b.txt"), "b");

        await pane.ViewModel.PasteFilesAsync([tree], Path.Combine(pane.Folder, "not-a-folder"));

        string error = Assert.Single(pane.Dialogs.Errors);
        Assert.Contains("0 of 2", error, StringComparison.Ordinal);
        Assert.DoesNotContain("a.txt", error, StringComparison.Ordinal);
        Assert.DoesNotContain("b.txt", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(unchecked((int)0x80070070), true)] // Disk full.
    [InlineData(unchecked((int)0x80070040), true)] // Network name no longer available.
    [InlineData(unchecked((int)0x80070020), false)] // File in use: the next one may well copy.
    [InlineData(unchecked((int)0x80070015), true)] // Device not ready.
    [InlineData(unchecked((int)0x80070033), true)] // Remote computer not available.
    [InlineData(unchecked((int)0x80070037), true)] // Network resource no longer available.
    [InlineData(unchecked((int)0x80070079), true)] // Semaphore timeout, how a share stops answering.
    public void OnlyAFullDiskOrALostDrive_EndsAPaste(int hresult, bool stops)
        => Assert.Equal(stops, LocalFileBrowserViewModel.IsPasteStoppingError(new IOException("refused", hresult)));

    [Fact]
    public async Task PastingOntoADriveThatIsGone_StopsAtTheFirstFailure_AndSaysSo()
    {
        using Pane pane = await Pane.OpenAsync();
        using SftpTestKit.ScratchFolder source = new();
        string[] files = [.. new[] { "a.txt", "b.txt", "c.txt" }.Select(name => Path.Combine(source.Path, name))];
        foreach (string file in files)
        {
            File.WriteAllText(file, "x");
        }

        // A drive letter nothing is mounted on answers as a pulled stick does: path not found.
        await pane.ViewModel.PasteFilesAsync(files, Path.Combine(UnusedDriveRoot(), "drop"));

        string error = Assert.Single(pane.Dialogs.Errors);
        Assert.Contains("0 of 3", error, StringComparison.Ordinal);
        Assert.DoesNotContain("b.txt", error, StringComparison.Ordinal);
        Assert.Contains(pane.Localizer["FileBrowserPasteStopped"], error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PastingIntoAFolderThatIsGone_OnADriveThatIsThere_TriesEveryFile()
    {
        using Pane pane = await Pane.OpenAsync();
        using SftpTestKit.ScratchFolder source = new();
        string[] files = [.. new[] { "a.txt", "b.txt" }.Select(name => Path.Combine(source.Path, name))];
        foreach (string file in files)
        {
            File.WriteAllText(file, "x");
        }

        await pane.ViewModel.PasteFilesAsync(files, Path.Combine(pane.Folder, "missing"));

        string error = Assert.Single(pane.Dialogs.Errors);
        Assert.Contains("b.txt", error, StringComparison.Ordinal);
        Assert.DoesNotContain(pane.Localizer["FileBrowserPasteStopped"], error, StringComparison.Ordinal);
    }

    [Fact]
    public void APathNotFoundOnASourceDriveThatIsGone_EndsAPaste()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        string there = Path.Combine(scratch.Path, "a.txt");
        string gone = Path.Combine(UnusedDriveRoot(), "a.txt");
        DirectoryNotFoundException notFound = new();

        Assert.True(LocalFileBrowserViewModel.IsDriveGone(notFound, gone, there));
        Assert.False(LocalFileBrowserViewModel.IsDriveGone(notFound, there, there));
        Assert.False(LocalFileBrowserViewModel.IsDriveGone(new IOException(), gone, there));
    }

    // French takes the singular for 0 and 1 and Spanish for 1, and the noun agrees with the number
    // copied, which the total says nothing about: the sentence must not depend on either.
    [Theory]
    [InlineData("fr", "Fichiers copi\u00e9s : 1 sur 2.")]
    [InlineData("es", "Archivos copiados: 1 de 2.")]
    public async Task ThePasteSummary_DoesNotAgreeANounWithTheCopiedCount(string locale, string expected)
    {
        using Pane pane = await Pane.OpenAsync(locale, []);
        using SftpTestKit.ScratchFolder source = new();
        string[] files = [.. new[] { "a.txt", "b.txt" }.Select(name => Path.Combine(source.Path, name))];
        foreach (string file in files)
        {
            File.WriteAllText(file, "x");
        }

        using (new FileStream(files[1], FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await pane.ViewModel.PasteFilesAsync(files);
        }

        Assert.StartsWith(expected, Assert.Single(pane.Dialogs.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALinkInsideAPastedFolder_IsSaidAfterThePaste()
    {
        using Pane pane = await Pane.OpenAsync();
        using SftpTestKit.ScratchFolder source = new();
        using SftpTestKit.ScratchFolder linked = new();
        string tree = Directory.CreateDirectory(Path.Combine(source.Path, "proj")).FullName;
        File.WriteAllText(Path.Combine(tree, "a.txt"), "a");
        string junction = Path.Combine(tree, "current");
        CreateJunction(junction, linked.Path);

        try
        {
            await pane.ViewModel.PasteFilesAsync([tree]);
        }
        finally
        {
            Directory.Delete(junction);
        }

        Assert.True(File.Exists(Path.Combine(pane.Folder, "proj", "a.txt")));
        Assert.StartsWith("1 link ", pane.ViewModel.StatusText, StringComparison.Ordinal);
        Assert.True(pane.ViewModel.IsErrorStatus);
    }

    [Fact]
    public void PastingAFolderBesideItself_MakesASecondFolder()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        string source = Directory.CreateDirectory(Path.Combine(scratch.Path, "app-1.2")).FullName;
        File.WriteAllText(Path.Combine(source, "a.txt"), "a");

        LocalPastePlan plan = LocalFileBrowserViewModel.PlanPasteRoots([source], scratch.Path, File.GetAttributes);

        IReadOnlyList<LocalPasteOp> operations = Assert.Single(plan.Roots).Operations;
        string copy = Path.Combine(scratch.Path, "app-1.2 (copy)");
        Assert.Equal([copy, Path.Combine(copy, "a.txt")], operations.Select(op => op.TargetPath));
    }

    [Fact]
    public void PastingAFolderBesideItself_TakesTheNextFreeName()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        using SftpTestKit.ScratchFolder elsewhere = new();
        string source = Directory.CreateDirectory(Path.Combine(scratch.Path, "cfg")).FullName;
        File.WriteAllText(Path.Combine(scratch.Path, "cfg (copy)"), "taken by a file");
        string other = Directory.CreateDirectory(Path.Combine(elsewhere.Path, "cfg (copy 2)")).FullName;

        LocalPastePlan plan = LocalFileBrowserViewModel.PlanPasteRoots([source, other], scratch.Path, File.GetAttributes);

        Assert.Equal(
            [Path.Combine(scratch.Path, "cfg (copy 3)"), Path.Combine(scratch.Path, "cfg (copy 2)")],
            plan.Roots.Select(root => root.Operations[0].TargetPath));
    }

    [Theory]
    [InlineData(
        "FileConflictPlanner.Analyze(",
        "IReadOnlyList<FileConflictAnalysisItem> analysis = await Task.Run(() => AnalyzeTargets(operations));")]
    [InlineData(
        "FileConflictPlanner.Resolve(",
        "IReadOnlyList<FileConflictResolvedItem> resolvedOperations = await Task.Run(() => ResolveTargets(analysis, decisions));")]
    public void TheConflictProbes_RunOffTheCallingThread(string plannerCall, string statement)
    {
        string code = ViewSource.WithoutCommentsAndLiterals(File.ReadAllText(Path.Combine(
            ViewSource.RepoRoot(), "src", "Heimdall.App", "ViewModels", "LocalFileBrowserViewModel.cs")));
        string paste = ViewSource.HandlerBody(code, PasteMember);

        // The planner probes every target; the paste reaches it only through a helper run on a pool thread.
        Assert.DoesNotContain(plannerCall, paste, StringComparison.Ordinal);
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(paste, statement),
            $"The paste does not run this statement: {statement}");
    }

    [Fact]
    public async Task ATypedFolderThatDoesNotExist_IsReported_AndTheBarIsRefreshed()
    {
        using Pane pane = await Pane.OpenAsync();
        List<string?> changed = [];
        pane.ViewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        await pane.ViewModel.NavigateToPath(Path.Combine(pane.Folder, "missing"));

        Assert.Equal(pane.Localizer["FileBrowserLoadError"], pane.ViewModel.StatusText);
        Assert.True(pane.ViewModel.IsErrorStatus);
        Assert.Equal(pane.Folder, pane.ViewModel.CurrentPath);
        Assert.Contains(nameof(LocalFileBrowserViewModel.CurrentPath), changed);
    }

    private static string UnusedDriveRoot()
    {
        HashSet<char> used = [.. DriveInfo.GetDrives().Select(drive => char.ToUpperInvariant(drive.Name[0]))];
        return $"{"ZYXWVUTSRQ".First(letter => !used.Contains(letter))}:\\";
    }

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
        public string? Input { get; set; }

        public List<string> Errors { get; } = [];

        public Task<bool> ShowConfirmAsync(
            string title,
            string message,
            string severity,
            string confirmLabel,
            string declineLabel)
            => Record(new LabeledConfirmCall(title, message, severity, confirmLabel, declineLabel, Topmost: false));

        public new Task<string?> ShowInputAsync(string title, string prompt, string? defaultValue = null)
            => Task.FromResult(Input);

        public new void ShowError(string title, string message) => Errors.Add(message);
    }

    private sealed class Pane : IDisposable
    {
        private readonly SftpTestKit.ScratchFolder _scratch;

        private Pane(SftpTestKit.ScratchFolder scratch, LocalizationManager localizer)
        {
            _scratch = scratch;
            Localizer = localizer;
            ViewModel = new LocalFileBrowserViewModel(scratch.Path, localizer);
            ViewModel.SetDialogService(Dialogs);
        }

        public string Folder => _scratch.Path;

        public LocalizationManager Localizer { get; }

        public LocalFileBrowserViewModel ViewModel { get; }

        public Dialogs Dialogs { get; } = new();

        public static Task<Pane> OpenAsync(params string[] files) => OpenAsync("en", files);

        public static async Task<Pane> OpenAsync(string locale, string[] files)
        {
            SftpTestKit.ScratchFolder scratch = new();
            foreach (string file in files)
            {
                File.WriteAllText(Path.Combine(scratch.Path, file), "x");
            }

            Pane pane = new(scratch, await SftpTestKit.LoadLocalizerAsync(locale));
            await pane.ViewModel.LoadDirectory(scratch.Path);
            return pane;
        }

        public void Dispose() => _scratch.Dispose();
    }
}
