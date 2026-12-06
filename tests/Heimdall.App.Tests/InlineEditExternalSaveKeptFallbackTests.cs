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
using System.Text.RegularExpressions;
using Heimdall.App.Services;
using Heimdall.Core.Localization;
using Heimdall.Core.Logging;
using Heimdall.Core.Utilities;

namespace Heimdall.App.Tests;

/// <summary>
/// The connected status leaves the kept-copy sentence of an external-editor file to the SFTP pane
/// the new session is planned to host. When that pane does not open, or cannot show it, the main
/// status says it instead, exactly once. The coordinator and the view are pinned by source, as the
/// types cannot be constructed here.
/// </summary>
[Collection(DialogVerifierFileLoggerCollection.Name)]
public sealed class InlineEditExternalSaveKeptFallbackTests : IDisposable
{
    private const string FileName = "settings.conf";
    private const string ProfileA = "profile-a";
    private const string ProfileB = "profile-b";
    private const string PaneA = "pane-a";
    private const string PaneB = "pane-b";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "heimdall-external-kept-fallback-" + Guid.NewGuid().ToString("N"));

    private readonly bool _previousLoggingEnabled = FileLogger.IsEnabled;
    private readonly List<Action> _queue = [];
    private readonly List<string> _said = [];

    public InlineEditExternalSaveKeptFallbackTests()
    {
        FileLogger.SetEnabled(true);
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        FileLogger.SetEnabled(_previousLoggingEnabled);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a temporary folder the next run cleans up.
        }
    }

    [Fact]
    public async Task APlannedPaneThatNeverOpens_LetsTheStatusSayTheSentenceOnce()
    {
        LocalizationManager localizer = await EnglishAsync();
        InlineEditRecovery recovery = NewRecovery(localizer);
        recovery.NotifyExternalSaveKept(FileName, ProfileA, PaneA);
        RunQueued();
        recovery.LeaveKeptNoticeToPane(ProfileA);
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));

        InlineEditPaneNotice? fallback = recovery.TakeNoticeOfProfile(ProfileA);

        Assert.NotNull(fallback);
        Assert.Equal(localizer.Format(RecoveredEditLocaleKeys.ExternalSaveKeptStatus, FileName), fallback.Value.Text);
        Assert.Null(recovery.TakeNoticeOfProfile(ProfileA));
        Assert.Null(recovery.TakePaneNotice(PaneB, ProfileA));
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
    }

    [Fact]
    public async Task TheFallbackOfAnotherProfile_GetsNothing()
    {
        InlineEditRecovery recovery = NewRecovery(await EnglishAsync());
        recovery.NotifyExternalSaveKept(FileName, ProfileA, PaneA);
        RunQueued();

        Assert.Null(recovery.TakeNoticeOfProfile(ProfileB));
        Assert.NotNull(recovery.TakeNoticeOfProfile(ProfileA));
    }

    [Fact]
    public async Task WhenThePaneTakesFirst_AsInASftpOnlyTab_TheStatusGetsNothing()
    {
        InlineEditRecovery recovery = NewRecovery(await EnglishAsync());
        recovery.NotifyExternalSaveKept(FileName, ProfileA, PaneA);
        RunQueued();

        Assert.NotNull(recovery.TakePaneNotice(PaneB, ProfileA));

        recovery.LeaveKeptNoticeToPane(ProfileA);
        Assert.Null(recovery.TakeReconnectNoticeSuffix(ProfileA));
        Assert.Null(recovery.TakeNoticeOfProfile(ProfileA));
    }

    [Fact]
    public async Task TheMainStatusSaysTheSentenceItIsGiven()
    {
        InlineEditRecovery recovery = NewRecovery(await EnglishAsync());

        recovery.SayInMainStatus("a sentence");

        Assert.Equal("a sentence", Assert.Single(_said));
    }

    [Fact]
    public void TheCoordinator_LeavesTheSentenceToAPaneThatIsPlannedForAnSshSession()
    {
        string method = CoordinatorMethod("private void CompleteReadySession(");

        SourceStatements.AssertStatementChain(
            method,
            "boolpaneWillSayKeptNotice=string.Equals(connectionType,,StringComparison.OrdinalIgnoreCase)"
            + "||WillOpenSftpCompanion(connectionType,_main.CurrentSettings);");
    }

    [Fact]
    public void TheCoordinator_FallsBackToTheStatus_WhenThePlannedCompanionIsWithdrawn()
    {
        string method = CoordinatorMethod("private void CompleteReadySession(");

        SourceStatements.AssertStatementChain(
            method,
            "if(companionWithdrawn){",
            "AppendHeldKeptNoticeToStatus(originalServerId);");
    }

    [Fact]
    public void TheCoordinator_FallsBackToTheStatus_WhenThePlannedCompanionDoesNotOpen()
    {
        string method = CoordinatorMethod("private async Task AutoOpenSftpAsync(");

        SourceStatements.AssertStatementChain(
            method,
            "finally{",
            "if(!attached){",
            "InvokeOnUi(()=>AppendHeldKeptNoticeToStatus(serverId));");
    }

    [Fact]
    public void TheFallbackAppendsTheNoticeToTheStatus_FromTheNoticeOfTheProfile()
    {
        string method = CoordinatorMethod("private void AppendHeldKeptNoticeToStatus(");

        SourceStatements.AssertStatementChain(
            method,
            "InlineEditPaneNotice?notice=(_embeddedSessionManagerasEmbeddedSessionManager)?.EditRecovery?.TakeNoticeOfProfile(profileId);");
        SourceStatements.AssertStatementChain(
            method,
            "if(noticeisnotnull){",
            "_main.StatusText=ComposeConnectedText(_main.StatusText,null,notice.Value.Text);");
    }

    [Fact]
    public void TheView_PassesItsProfile_ToTakeThePaneNotice()
    {
        string method = ViewMethod("private void ShowKeptEditNoticeOfThisPane(");

        SourceStatements.AssertStatementChain(
            method,
            "InlineEditPaneNotice?notice=EditRecovery?.TakePaneNotice(paneId,_ownerPane?.ProfileLookupServerId);");
    }

    [Fact]
    public void TheView_HandsTheNoticeToTheMainStatus_WhenItCannotShowIt()
    {
        string method = ViewMethod("private async Task ShowKeptEditNoticeAfterNavigationAsync(");

        SourceStatements.AssertStatementChain(
            method,
            "awaitDispatcher.InvokeAsync(()=>",
            "if(_disposed||_viewModel.IsErrorStatus){",
            "EditRecovery?.SayInMainStatus(notice.Text);");
    }

    private static string CoordinatorMethod(string signature)
        => Flatten(SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "Session", "SessionCoordinator.cs"),
            signature));

    private static string ViewMethod(string signature)
        => Flatten(SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSftpView.xaml.cs"),
            signature));

    private static string Flatten(string text) => Regex.Replace(text, @"\s+", string.Empty);

    private void RunQueued()
    {
        List<Action> pending = [.. _queue];
        _queue.Clear();
        foreach (Action action in pending)
        {
            action();
        }
    }

    private InlineEditRecovery NewRecovery(LocalizationManager localizer)
        => new(
            new RecoveredEditStore(_root),
            new QueueingDispatcher(_queue),
            localizer,
            () => false,
            () => false)
        {
            SetStatusText = _said.Add,
        };

    private static async Task<LocalizationManager> EnglishAsync()
    {
        LocalizationManager localizer = new();
        await localizer.LoadAsync(Path.Combine(AppContext.BaseDirectory, "locales"), "en");
        return localizer;
    }

    private sealed class QueueingDispatcher(List<Action> queue) : IUiDispatcher
    {
        public void Invoke(Action action) => throw new NotSupportedException();

        public T Invoke<T>(Func<T> func) => throw new NotSupportedException();

        public Task InvokeAsync(Action action)
        {
            queue.Add(action);
            return Task.CompletedTask;
        }

        public Task InvokeAsync(Func<Task> action) => throw new NotSupportedException();

        public bool CheckAccess() => false;
    }
}
