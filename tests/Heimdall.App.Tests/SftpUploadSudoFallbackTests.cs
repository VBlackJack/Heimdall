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
using Heimdall.Sftp;
using Heimdall.Ssh;
using Renci.SshNet.Common;
using ConsentDialog = Heimdall.App.Tests.EmbeddedSftpSudoConsentTests.ConsentDialog;

namespace Heimdall.App.Tests;

/// <summary>
/// An upload into a place only root can list or create in offers root, like the upload of a file
/// into a readable folder does.
/// </summary>
public sealed class SftpUploadSudoFallbackTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(SftpSudoFallbackMode.Ask, 1, "SftpSudoNoteDeclined")]
    [InlineData(SftpSudoFallbackMode.Never, 0, "SftpSudoNoteNever")]
    public async Task APrivateDestination_AsksTheUploadQuestion_AndSaysWhyRootWasNotRun(
        SftpSudoFallbackMode mode,
        int expectedQuestions,
        string noteKey)
    {
        using SftpTestKit.ScratchFolder scratch = new();
        string file = await WriteAsync(scratch.Path, "one.txt");
        Harness harness = await Harness.CreateAsync(mode, answer: false);
        harness.Browser.ListingFailure = path => path == "/root" ? Denied() : null;

        await harness.ViewModel.UploadEntriesAsync([file], "/root").WaitAsync(Patience);

        Assert.Equal(expectedQuestions, harness.Dialog.Questions.Count);
        Assert.All(
            harness.Dialog.Questions,
            question => Assert.Equal(harness.Localizer["SftpConfirmSudoUploadTitle"], question.Title));
        Assert.Contains(harness.Localizer[noteKey], harness.ViewModel.StatusText, StringComparison.Ordinal);
        Assert.Empty(harness.Browser.Uploads);
    }

    [Fact]
    public async Task APlannedSubfolderMissingFromItsListedParent_NeverAsksForRoot()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        string folder = Path.Combine(scratch.Path, "proj");
        Directory.CreateDirectory(folder);
        await WriteAsync(folder, "one.txt");
        Harness harness = await Harness.CreateAsync(SftpSudoFallbackMode.Ask, answer: false);
        // Under a private folder, asking about a path that does not exist is refused too.
        harness.Browser.ListingFailure = path => path == "/remote/proj" ? Denied() : null;

        await harness.ViewModel.UploadEntriesAsync([folder], "/remote").WaitAsync(Patience);

        Assert.Contains("/remote/proj", harness.Browser.Listings);
        Assert.Empty(harness.Dialog.Questions);
        Assert.Equal("/remote/proj/one.txt", Assert.Single(harness.Browser.Uploads).Remote);
    }

    [Fact]
    public async Task ASubfolderTheServerKnowsUnderAnotherUnicodeForm_IsStillListedAndMerged()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        // The local name is composed (one code point); the server listing returns it decomposed.
        const string composed = "caf\u00e9";
        const string decomposed = "cafe\u0301";
        string folder = Path.Combine(scratch.Path, composed);
        Directory.CreateDirectory(folder);
        await WriteAsync(folder, "one.txt");
        Harness harness = await Harness.CreateAsync(SftpSudoFallbackMode.Ask, answer: false);
        harness.Browser.AddDirectory("/remote", SftpTestKit.Directory("/remote/" + decomposed));
        harness.Browser.AddDirectory("/remote/" + composed, SftpTestKit.File("/remote/" + composed + "/old.txt", 1));
        harness.Browser.MkdirHandler = (_, _) => throw new IOException("exists");

        await harness.ViewModel.UploadEntriesAsync([folder], "/remote").WaitAsync(Patience);

        Assert.Equal("/remote/" + composed + "/one.txt", Assert.Single(harness.Browser.Uploads).Remote);
    }

    [Theory]
    [InlineData(SftpSudoFallbackMode.Automatic, 0)]
    [InlineData(SftpSudoFallbackMode.Ask, 1)]
    public async Task AFolderRefusedByTheServer_IsCreatedAsRoot_AndTheBatchGoesOnToItsFiles(
        SftpSudoFallbackMode mode,
        int expectedQuestions)
    {
        using SftpTestKit.ScratchFolder scratch = new();
        string folder = await ProjectAsync(scratch);
        Harness harness = await Harness.CreateAsync(mode, answer: true);
        harness.Browser.MkdirHandler = (_, _) => throw Denied();

        await harness.ViewModel.UploadEntriesAsync([folder], "/etc").WaitAsync(Patience);

        Assert.Contains("/etc/proj", Assert.Single(harness.MkdirCommands), StringComparison.Ordinal);
        Assert.Equal("/etc/proj/one.txt", Assert.Single(harness.Browser.Uploads).Remote);
        Assert.Equal(expectedQuestions, harness.Dialog.Questions.Count);
        Assert.All(
            harness.Dialog.Questions,
            question => Assert.Equal(harness.Localizer["SftpConfirmSudoUploadTitle"], question.Title));
    }

    [Fact]
    public async Task ADeclinedFolder_RunsNothingAsRoot_AndSaysWhy()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        string folder = await ProjectAsync(scratch);
        Harness harness = await Harness.CreateAsync(SftpSudoFallbackMode.Ask, answer: false);
        harness.Browser.MkdirHandler = (_, _) => throw Denied();

        await harness.ViewModel.UploadEntriesAsync([folder], "/etc").WaitAsync(Patience);

        Assert.Empty(harness.MkdirCommands);
        Assert.Empty(harness.Browser.Uploads);
        Assert.Contains(
            harness.Localizer["SftpSudoNoteDeclined"], harness.ViewModel.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMergeIntoAFolderTheListingShows_NeverAsks()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        string folder = await ProjectAsync(scratch);
        Harness harness = await Harness.CreateAsync(SftpSudoFallbackMode.Ask, answer: true);
        harness.Browser.AddDirectory("/etc", SftpTestKit.Directory("/etc/proj"));
        harness.Browser.MkdirHandler = (_, _) => throw Denied();

        await harness.ViewModel.UploadEntriesAsync([folder], "/etc").WaitAsync(Patience);

        Assert.Empty(harness.Dialog.Questions);
        Assert.Empty(harness.MkdirCommands);
        Assert.Equal("/etc/proj/one.txt", Assert.Single(harness.Browser.Uploads).Remote);
    }

    [Fact]
    public async Task ANameTakenMeanwhile_IsReportedAsTaken()
    {
        using SftpTestKit.ScratchFolder scratch = new();
        string folder = await ProjectAsync(scratch);
        Harness harness = await Harness.CreateAsync(SftpSudoFallbackMode.Automatic, answer: true);
        harness.Browser.MkdirHandler = (_, _) => throw Denied();
        harness.MkdirOutcome = () => throw new SudoDestinationExistsException();

        await harness.ViewModel.UploadEntriesAsync([folder], "/etc").WaitAsync(Patience);

        Assert.Contains(
            harness.Localizer.Format("SftpErrorMkdirExists", "/etc/proj"),
            harness.ViewModel.StatusText,
            StringComparison.Ordinal);
    }

    private static async Task<string> ProjectAsync(SftpTestKit.ScratchFolder scratch)
    {
        string folder = Path.Combine(scratch.Path, "proj");
        Directory.CreateDirectory(folder);
        await WriteAsync(folder, "one.txt");
        return folder;
    }

    private static SftpPermissionDeniedException Denied() => new("denied");

    private static async Task<string> WriteAsync(string folder, string name)
    {
        string path = Path.Combine(folder, name);
        await File.WriteAllTextAsync(path, "x");
        return path;
    }

    private sealed class Harness
    {
        public required EmbeddedSftpViewModel ViewModel { get; init; }

        public required ScriptedRemoteBrowser Browser { get; init; }

        public required ConsentDialog Dialog { get; init; }

        public required LocalizationManager Localizer { get; init; }

        public List<string> MkdirCommands { get; } = [];

        /// <summary>What the sudo channel does for a folder creation, after the command is recorded.</summary>
        public Func<Task>? MkdirOutcome { get; set; }

        public static async Task<Harness> CreateAsync(SftpSudoFallbackMode mode, bool answer)
        {
            LocalizationManager localizer = await SftpTestKit.LoadLocalizerAsync();
            ScriptedRemoteBrowser browser = new();
            IDialogService service = ConsentDialog.Create(out ConsentDialog dialog);
            dialog.Answer = answer;
            EmbeddedSftpViewModel viewModel = SftpTestKit.CreateViewModel(
                browser,
                localizer: localizer,
                dialogService: service);
            Harness harness = new()
            {
                ViewModel = viewModel,
                Browser = browser,
                Dialog = dialog,
                Localizer = localizer,
            };

            viewModel.CurrentPath = "/remote";
            SetField(viewModel, "_sshParams", new SshConnectionParams { Host = "example.test", Username = "tester" });
            viewModel.SetSudoFallbackModeProvider(() => mode);
            SetField(
                viewModel,
                "_sudoMkdirCommandExecutor",
                new Func<string, CancellationToken, Task>((command, _) =>
                {
                    harness.MkdirCommands.Add(command);
                    return harness.MkdirOutcome?.Invoke() ?? Task.CompletedTask;
                }));
            return harness;
        }

        private static void SetField(EmbeddedSftpViewModel viewModel, string name, object value)
        {
            FieldInfo? field = typeof(EmbeddedSftpViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            field!.SetValue(viewModel, value);
        }
    }
}
