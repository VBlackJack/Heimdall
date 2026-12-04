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

using Heimdall.App.Services;
using Heimdall.App.Tests.Views.EmbeddedRdp;
using Heimdall.App.Views;

namespace Heimdall.App.Tests;

/// <summary>
/// The stronger question the close guard asks when the last save of a file open in an external
/// editor has not reached the server, where it sits in the guard's order, and what the answer to
/// it does not excuse.
/// </summary>
public sealed class ExternalEditUnsentSaveCloseGuardTests
{
    private const long Epoch = 7;
    private const long Revision = 42;

    [Fact]
    public void PollClose_AnUnsentExternalSave_AsksTheStrongerQuestion()
    {
        SftpCloseGuardSnapshot snapshot = new(false, false, false, true, Epoch, HasUnsentExternalSave: true);

        CloseDecision decision = CreateGuard(() => snapshot).PollClose(Request());

        Assert.Equal(CloseVerdict.Defer, decision.Verdict);
        Assert.Equal(SftpCloseGuardLocaleKeys.ExternalEditUnsentMessage, decision.ReasonKey);
    }

    [Fact]
    public void PollClose_AnExternalEditWithNothingUnsent_KeepsTheOrdinaryQuestion()
    {
        SftpCloseGuardSnapshot snapshot = new(false, false, false, true, Epoch);

        CloseDecision decision = CreateGuard(() => snapshot).PollClose(Request());

        Assert.Equal(SftpCloseGuardLocaleKeys.ExternalEditMessage, decision.ReasonKey);
    }

    [Fact]
    public void PollClose_TheOrderIsTransferThenInlineEditThenExternal()
    {
        SftpCloseGuardSnapshot transfer = new(true, false, true, true, Epoch, HasUnsentExternalSave: true);
        SftpCloseGuardSnapshot dirty = new(false, false, true, true, Epoch, HasUnsentExternalSave: true);

        Assert.Equal(
            SftpCloseGuardLocaleKeys.TransferBlocked,
            CreateGuard(() => transfer).PollClose(Request()).ReasonKey);
        Assert.Equal(
            SftpCloseGuardLocaleKeys.EditorDirtyMessage,
            CreateGuard(() => dirty).PollClose(Request()).ReasonKey);
    }

    [Fact]
    public async Task ResolveClose_AnUnsentExternalSave_AsksWithTheExternalEditorTitle()
    {
        SftpCloseGuardSnapshot snapshot = new(false, false, false, true, Epoch, HasUnsentExternalSave: true);
        List<(string Title, string Message)> asked = [];
        EmbeddedSftpCloseGuard guard = CreateGuard(
            () => snapshot,
            (title, message) =>
            {
                asked.Add((title, message));
                return Task.FromResult(true);
            });

        Assert.True(await guard.ResolveCloseAsync(Request(), CancellationToken.None));

        Assert.Equal(
            [(SftpCloseGuardLocaleKeys.ExternalEditTitle, SftpCloseGuardLocaleKeys.ExternalEditUnsentMessage)],
            asked);
    }

    [Fact]
    public void AYesToTheUnsentQuestion_RecordsNoEditorConsent()
    {
        CloseRequest request = CloseRequest.Interactive(DisconnectReason.TabClose);
        InlineEditConsent consent = new();
        consent.BeginResolve(request);
        consent.Answered(SftpCloseGuardLocaleKeys.ExternalEditUnsentMessage, answeredYes: true, Epoch, Revision);

        consent.NoteTeardown(request);

        Assert.False(consent.IsConsented(Epoch, Revision, shuttingDown: false));
    }

    [Fact]
    public void TheSnapshotWithNoUnsentFlag_IsUnchanged()
    {
        Assert.False(new SftpCloseGuardSnapshot(false, false, false, true, Epoch).HasUnsentExternalSave);
        Assert.True(new SftpCloseGuardSnapshot(false, false, false, true, Epoch, true).IsBusy);
    }

    [Fact]
    public void TheFileView_PassesTheEditorsUnsentSaves_ToTheGuardSnapshot()
    {
        string sample = Flatten(SourceStatements.Method(ViewLogic(), "private SftpCloseGuardSnapshot SampleCloseGuardSnapshot("));

        SourceStatements.AssertStatementChain(
            sample,
            Flatten("return new SftpCloseGuardSnapshot("
                + "isTransferInProgress, _inlineEditorSaveInProgress, HasUnsavedInlineEditorChanges(), HasExternalEdits(), "
                + "transferEpoch + _closeGuardEpoch + (_editor?.EditSessionTransitions ?? 0), "
                + "_editor?.HasUnsentSaves ?? false);"));
    }

    [Fact]
    public void TheFileView_StaysSubscribedWhileTheEditorIsDisposed_SoTheTeardownIsHeard()
    {
        string dispose = Flatten(SourceStatements.Method(ViewLogic(), "public void Dispose("));

        string disposeEditor = Flatten("_editor.Dispose();");
        string unsubscribe = Flatten("_editor.UnsentSaveKept -= OnEditorUnsentSaveKept;");
        SourceStatements.AssertStatementChain(dispose, Flatten("if (_editor is not null)"), disposeEditor);
        SourceStatements.AssertStatementChain(dispose, Flatten("if (_editor is not null)"), unsubscribe);
        Assert.True(
            dispose.IndexOf(disposeEditor, StringComparison.Ordinal) < dispose.IndexOf(unsubscribe, StringComparison.Ordinal),
            "the handler is removed after the editor ended its sessions, not before");
    }

    [Fact]
    public void TheFileView_RoutesTheKeptNotice_ByWhetherThePaneIsBeingTornDown()
    {
        string handler = Flatten(SourceStatements.Method(ViewLogic(), "private void OnEditorUnsentSaveKept("));

        // Torn down: the application's status line, with the profile only for a reconnect.
        SourceStatements.AssertStatementChain(
            handler,
            Flatten("if (_disposed)"),
            Flatten("string? reconnectProfile = _editConsent.NotedReason == DisconnectReason.ReconnectInitiated"
                + " ? _ownerPane?.ProfileLookupServerId : null;"));
        SourceStatements.AssertStatementChain(
            handler,
            Flatten("if (_disposed)"),
            Flatten("EditRecovery?.NotifyExternalSaveKept(fileName, reconnectProfile, _ownerPane?.PaneId, stored);"));

        // Alive: the pane's status, added to an error already there rather than replacing it.
        SourceStatements.AssertStatementChain(
            handler,
            Flatten("void Show()"),
            Flatten("bool errorShown = _viewModel.IsErrorStatus && current.Length > 0;"));
        SourceStatements.AssertStatementChain(
            handler,
            Flatten("void Show()"),
            Flatten("ShowError(errorShown ? string.Concat(current, SentenceSeparator, notice) : notice);"));
    }

    [Fact]
    public void TheFileView_CarriesTheKeptNoticeIntoTheEditingStatusOfAReopen()
    {
        string logic = ViewLogic();
        string open = Flatten(SourceStatements.Method(logic, "private async Task<bool> OpenInExternalEditorAsync("));
        string editing = Flatten(SourceStatements.Method(logic, "private void ShowEditingStatus("));
        string handler = Flatten(SourceStatements.Method(logic, "private void OnEditorUnsentSaveKept("));

        // The raw status replaced the notice on every re-open.
        Assert.DoesNotContain("UpdateStatus(LF(", open, StringComparison.Ordinal);
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(open, Flatten("_ = Interlocked.Increment(ref _externalOpensInFlight);")),
            "the opening is counted, so a notice raised by its own close is known to belong to it");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(editing, Flatten("string? kept = Interlocked.Exchange(ref _keptNoticeForOpen, null);")),
            "the editing status takes the pending notice");
        SourceStatements.AssertStatementChain(
            handler,
            Flatten("void Show()"),
            Flatten("if (duringOpen)"),
            Flatten("_ = Interlocked.Exchange(ref _keptNoticeForOpen, notice);"));
    }

    [Fact]
    public void TheFileView_KeepsTheKeptNoticeInAFailedReopen()
    {
        string logic = ViewLogic();
        string open = Flatten(SourceStatements.Method(logic, "private async Task<bool> OpenInExternalEditorAsync("));
        string failure = Flatten(SourceStatements.Method(logic, "private void ShowOpenFailure("));

        // A failure shown as a plain error replaced the notice, and the opening's end forgot it.
        Assert.DoesNotContain("ShowError(_viewModel.DescribeTransferError(ex))", open, StringComparison.Ordinal);
        Assert.DoesNotContain("ShowError(LF(", open, StringComparison.Ordinal);
        SourceStatements.AssertStatementChain(
            open,
            Flatten("catch (Exception ex)"),
            Flatten("ShowOpenFailure(_viewModel.DescribeTransferError(ex));"));
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(failure, Flatten("string? kept = Interlocked.Exchange(ref _keptNoticeForOpen, null);")),
            "the helper takes the pending notice");
        Assert.True(
            ViewSource.IsStatementOfTheMethodBody(
                failure,
                Flatten("ShowError(kept is null ? failure : string.Concat(failure, SentenceSeparator, kept));")),
            "the notice follows the failure in the same line");
    }

    [Fact]
    public void TheFileView_CountsTheSudoReopenToo()
    {
        string edit = Flatten(SourceStatements.Method(ViewLogic(), "private async Task EditFileCoreAsync("));

        SourceStatements.AssertStatementChain(
            edit,
            "try",
            Flatten("catch (Exception ex) when (_sshParams is not null && EmbeddedSftpViewModel.IsPermissionDenied(ex))"),
            Flatten("if (_editor is not null)"),
            Flatten("_ = Interlocked.Increment(ref _externalOpensInFlight);"));
    }

    private static CloseRequest Request() => CloseRequest.Interactive(DisconnectReason.TabClose);

    private static EmbeddedSftpCloseGuard CreateGuard(
        Func<SftpCloseGuardSnapshot> sample,
        Func<string, string, Task<bool>>? confirmAsync = null)
        => new(
            sample,
            confirmAsync ?? ((_, _) => Task.FromResult(true)),
            () => "srv01");

    private static string ViewLogic()
        => SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs");

    private static string Flatten(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", string.Empty);
}
