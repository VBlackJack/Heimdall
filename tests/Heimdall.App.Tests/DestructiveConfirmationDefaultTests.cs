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
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.ViewModels;
using TwinShell.Core.Models;
using ActionModel = TwinShell.Core.Models.Action;

namespace Heimdall.App.Tests;

/// <summary>
/// Pins that a confirmation which destroys something is asked through the labeled overload, whose
/// decline button takes Enter, and not through the plain one that makes the affirmative the default.
/// </summary>
public sealed class DestructiveConfirmationDefaultTests
{
    private static readonly ActionModel Status = CommandLibraryTestHelpers.CreateLinuxAction(
        "status", "Service status", "systemctl status {unit}",
        CommandLibraryTestHelpers.RequiredParameter("unit", "Unit"));

    [Fact]
    public async Task DeleteAction_AsksThroughTheLabeledOverload_WithDeleteAndCancel()
    {
        var dialogs = new SilentDialogService { ConfirmResult = false };
        using var library = await RunbookTestHelpers.CreateLibraryAsync(
            new FakeBatchService(), new CollectingHistoryService(), dialogs, "srv-01", "SSH", Status);

        await library.DeleteActionAsync(library.AllEntries[0]);

        AssertAskedWithDeclineDefault(dialogs, library);
    }

    [Fact]
    public async Task DeleteRunbook_AsksThroughTheLabeledOverload_WithDeleteAndCancel()
    {
        var batches = new FakeBatchService();
        batches.Seed(new CommandBatch { Id = "rb-1", Name = "Restart a unit" });
        var dialogs = new SilentDialogService { ConfirmResult = false };
        using var library = await RunbookTestHelpers.CreateLibraryAsync(
            batches, new CollectingHistoryService(), dialogs, "srv-01", "SSH", Status);
        await library.ToggleRunbooksAsync();
        library.SelectedRunbook = library.Runbooks.Single();

        await library.DeleteRunbookAsync();

        AssertAskedWithDeclineDefault(dialogs, library);
        Assert.Single(batches.Stored);
    }

    [Fact]
    public async Task ClearHistory_AsksThroughTheLabeledOverload_WithDeleteAndCancel()
    {
        var dialogs = new SilentDialogService { ConfirmResult = false };
        using var library = await RunbookTestHelpers.CreateLibraryAsync(
            new FakeBatchService(), new CollectingHistoryService(), dialogs, "srv-01", "SSH", Status);

        await library.ClearHistoryAsync();

        AssertAskedWithDeclineDefault(dialogs, library);
    }

    [Fact]
    public void TheNoteDelete_AsksWithDeleteAndCancel_AndSaysWarning()
    {
        AssertCodeBehindStatement(
            ["src", "Heimdall.App", "Views", "Tools", "NotesToolView.xaml.cs"],
            "private async Task DeleteCurrentNoteAsync(",
            [],
            "var confirmed = await dialogService.ShowConfirmAsync(",
            "var confirmed = await dialogService.ShowConfirmAsync( L(\"ConfirmTitle\"), "
                + "string.Format(L(\"ToolNotesDeleteConfirm\"), SelectedNoteTitleText.Text), "
                + "\"warning\", L(\"BtnDelete\"), L(\"BtnCancel\"));");
    }

    [Fact]
    public void TheSshAgentClear_AsksWithRemoveAndCancel()
    {
        AssertCodeBehindStatement(
            ["src", "Heimdall.App", "Views", "Tools", "SshKeyAuditView.xaml.cs"],
            "private async void OnClearAgentClick(",
            ["try"],
            "var confirmed = await dialogService.ShowConfirmAsync(",
            "var confirmed = await dialogService.ShowConfirmAsync( L(\"ToolSshAuditAgentClearConfirmTitle\"), "
                + "L(\"ToolSshAuditAgentClearConfirmMessage\"), \"warning\", L(\"BtnRemove\"), "
                + "L(\"BtnCancel\")).ConfigureAwait(true);");
    }

    [Fact]
    public void TheKnowledgeBaseClear_AsksAsAWarning_WithClearAndCancel()
    {
        AssertCodeBehindStatement(
            ["src", "Heimdall.App", "Views", "Tools", "NetworkCartographyView.xaml.cs"],
            "private async void OnClearKbClick(",
            [],
            "var confirmed = await dialogService.ShowConfirmAsync(",
            "var confirmed = await dialogService.ShowConfirmAsync( L(\"ToolNetMapTitle\"), "
                + "L(\"ToolNetMapKbClearConfirm\"), \"warning\", L(\"ToolNetMapBtnClearKb\"), L(\"BtnCancel\"));");
    }

    [Fact]
    public void TheCitrixTerminate_AsksWithTerminateAndCancel()
    {
        AssertCodeBehindStatement(
            ["src", "Heimdall.App", "Views", "EmbeddedCitrixView.xaml.cs"],
            "private async void OnTerminateClick(",
            ["try", "if (_dialogService is not null && _localizer is not null)"],
            "bool confirmed = await _dialogService.ShowConfirmAsync(",
            "bool confirmed = await _dialogService.ShowConfirmAsync( _localizer[\"CitrixConfirmTerminateTitle\"], "
                + "_localizer[\"CitrixConfirmTerminateMessage\"], \"warning\", "
                + "_localizer[\"BtnTerminateSession\"], _localizer[\"BtnCancel\"]);");
    }

    private static void AssertAskedWithDeclineDefault(SilentDialogService dialogs, CommandLibraryViewModel library)
    {
        var asked = Assert.Single(dialogs.LabeledConfirms);
        Assert.Equal("warning", asked.Severity);
        Assert.Equal(library.LocalizeKey("BtnDelete"), asked.ConfirmLabel);
        Assert.Equal(library.LocalizeKey("BtnCancel"), asked.DeclineLabel);
        Assert.NotEqual(asked.ConfirmLabel, asked.DeclineLabel);
    }

    /// <summary>
    /// Asserts the call is written as a step of its method, down the chain of enclosing blocks, and
    /// that the whole statement reads as <paramref name="expected"/> in the real source.
    /// </summary>
    private static void AssertCodeBehindStatement(
        string[] relativePath,
        string signature,
        string[] enclosingAnchors,
        string callAnchor,
        string expected)
    {
        string raw = File.ReadAllText(Path.Combine([ViewSource.RepoRoot(), .. relativePath]));
        string rawMethod = ViewSource.HandlerBody(raw, signature);
        string logicMethod = ViewSource.HandlerBody(ViewSource.WithoutCommentsAndLiterals(raw), signature);

        string[] chain = [.. enclosingAnchors, callAnchor];
        string fromCall = SourceStatements.AssertStatementChain(logicMethod, chain);

        // Blanking keeps every offset, so the same range of the real method holds the literals.
        string rawFromCall = rawMethod[(rawMethod.Length - fromCall.Length)..];
        string statement = rawFromCall[..(fromCall.Split(';')[0].Length + 1)];

        Assert.Equal(expected, string.Join(' ', statement.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
    }
}
