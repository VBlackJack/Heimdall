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
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels.Dialogs;
using Heimdall.Core.Configuration;
using Heimdall.Ssh;
using Microsoft.Extensions.DependencyInjection;

namespace Heimdall.App.Tests;

/// <summary>
/// The authorized_keys dialog names the file a last-key warning is about, and writes the files it
/// could not inspect on a line of their own.
/// </summary>
public sealed class SshAuthorizedKeysDialogTextTests
{
    private const string Fingerprint = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    [Fact]
    public async Task TheLastKeyOfTheSecondaryFile_IsWarnedAboutByTheNameOfThatFile()
    {
        var (viewModel, dialog) = await CreateAsync();
        var lone = Entry(AuthorizedKeysFileResolver.DefaultSecondaryPath);
        viewModel.Entries.Add(Entry(AuthorizedKeysFileResolver.DefaultPrimaryPath));
        viewModel.Entries.Add(Entry(AuthorizedKeysFileResolver.DefaultPrimaryPath));
        viewModel.Entries.Add(lone);
        viewModel.SelectedEntry = lone;

        await viewModel.RemoveSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, dialog.ConfirmCallCount);
        Assert.Contains(Fingerprint, dialog.LastConfirmMessage, StringComparison.Ordinal);
        Assert.Contains("authorized_keys2", dialog.LastConfirmMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheLastKeyOfThePrimaryFile_IsWarnedAboutByTheNameOfThatFile()
    {
        var (viewModel, dialog) = await CreateAsync();
        var lone = Entry(AuthorizedKeysFileResolver.DefaultPrimaryPath);
        viewModel.Entries.Add(lone);
        viewModel.Entries.Add(Entry(AuthorizedKeysFileResolver.DefaultSecondaryPath));
        viewModel.Entries.Add(Entry(AuthorizedKeysFileResolver.DefaultSecondaryPath));
        viewModel.SelectedEntry = lone;

        await viewModel.RemoveSelectedCommand.ExecuteAsync(null);

        Assert.Contains(lone.DisplayFilePath, dialog.LastConfirmMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("authorized_keys2", dialog.LastConfirmMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheWarning_NeverShowsTheExpandedRemotePath()
    {
        var (viewModel, dialog) = await CreateAsync();
        var lone = Entry("keys/alice-expanded") with { SourceFileDisplay = "keys/%u-keys" };
        viewModel.Entries.Add(lone);
        viewModel.SelectedEntry = lone;

        await viewModel.RemoveSelectedCommand.ExecuteAsync(null);

        Assert.Contains("keys/%u-keys", dialog.LastConfirmMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("alice", dialog.LastConfirmMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void TheFilesNotInspected_AreWrittenOnTheirOwnLine()
    {
        string source = File.ReadAllText(Path.Combine(
            ViewSource.RepoRoot(), "src", "Heimdall.App", "ViewModels", "Dialogs", "SshAuthorizedKeysDialogViewModel.cs"));
        string logic = ViewSource.HandlerBody(
            ViewSource.WithoutCommentsAndLiterals(source),
            "private string BuildInspectedFilesText(");

        string block = SourceStatements.AssertStatementChain(
            logic,
            "if (result.NotInspected.Count > 0)",
            "text += Environment.NewLine + _localizer.Format(");

        Assert.NotEmpty(block);
    }

    [Fact]
    public void TheLastKeyWarning_NamesTheFileUnlessTheServerReadsEveryFile()
    {
        string logic = ViewSource.HandlerBody(
            ViewSource.WithoutCommentsAndLiterals(ViewModelSource()),
            "private async Task RemoveSelectedAsync(");

        string statement = SourceStatements.AssertStatementChain(logic, "string confirmMessage = isLastKey")
            .Split(';')[0] + ";";

        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(logic, statement),
            "The confirmation message is not a step of the method body.");
        Assert.Equal(
            "string confirmMessage = isLastKey ? (_filesSource == AuthorizedKeysFileSource.Effective ? _localizer.Format( , targetEntry.Fingerprint) : _localizer.Format( , targetEntry.Fingerprint, targetEntry.DisplayFilePath)) : _localizer.Format( , targetEntry.Fingerprint);",
            System.Text.RegularExpressions.Regex.Replace(statement, @"\s+", " "));
    }

    [Fact]
    public void TheSingleHostDialog_MapsAControlCharacterTargetToItsOwnMessage()
    {
        string method = ViewSource.HandlerBody(ViewModelSource(), "private string FormatError(");

        string arm = Assert.Single(
            method.Split('\n'),
            line => line.Contains("InvalidTargetControlCharacter", StringComparison.Ordinal)).Trim();

        Assert.Equal(
            "SshAuthorizedKeysErrorCode.InvalidTargetControlCharacter => _localizer[\"SshAuthKeysErrLineHasControlChar\"],",
            arm);
    }

    private static string ViewModelSource() => File.ReadAllText(Path.Combine(
        ViewSource.RepoRoot(), "src", "Heimdall.App", "ViewModels", "Dialogs", "SshAuthorizedKeysDialogViewModel.cs"));

    private static AuthorizedKeyEntry Entry(string sourceFile) =>
        new(1, string.Empty, "ssh-ed25519", "AAAAC3NzaC1lZDI1NTE5AAAAIA", Fingerprint, "ops@host", "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIA ops@host")
        {
            SourceFile = sourceFile
        };

    private static async Task<(SshAuthorizedKeysDialogViewModel ViewModel, SessionCoordinatorPreMountTests.FakeDialogService Dialog)> CreateAsync()
    {
        var localizer = await CommandLibraryTestHelpers.CreateAppLocalizerAsync();
        var dialog = new SessionCoordinatorPreMountTests.FakeDialogService { ConfirmResult = false };
        var services = new ServiceCollection();
        services.AddSingleton<IDialogService>(dialog);
        var target = new ServerProfileDto
        {
            Id = "srv-1",
            DisplayName = "App1",
            ConnectionType = "SSH",
            RemoteServer = "app1.internal",
            SshPort = 22
        };

        var viewModel = new SshAuthorizedKeysDialogViewModel(
            services.BuildServiceProvider(),
            target,
            new AppSettings(),
            localizer);
        return (viewModel, dialog);
    }
}
