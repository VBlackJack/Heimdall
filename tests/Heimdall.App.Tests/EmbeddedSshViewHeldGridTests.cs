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
using FluentAssertions;
using Heimdall.App.Tests.Views.EmbeddedRdp;

namespace Heimdall.App.Tests;

/// <summary>
/// The view tells the page to hold the grid before any output, and the cast recorder follows the
/// held grid and not the pane capacity.
/// </summary>
/// <remarks>Read from source: the view needs a desktop to construct.</remarks>
public sealed class EmbeddedSshViewHeldGridTests
{
    private static string View(params string[] path) =>
        File.ReadAllText(Path.Combine([ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", .. path]));

    private static string Logic(params string[] path) =>
        ViewSource.WithoutCommentsAndLiterals(View(path));

    /// <summary>The offset of a statement of the method body, asserted as such.</summary>
    private static int Step(string method, string statement)
    {
        ViewSource.IsStatementOfTheMethodBody(method, statement).Should().BeTrue(statement);
        return method.IndexOf(statement, StringComparison.Ordinal);
    }

    [Fact]
    public void TheHoldReachesThePageBeforeAnyOutputOfTheSession()
    {
        string attach = ViewSource.HandlerBody(Logic("EmbeddedSshView.xaml.cs"), "public void AttachTerminalSession(");

        int resolve = Step(attach, "_heldGrid = PipeHeldGridPolicy.Resolve(terminalSession, _sessionTab.ConnectionType);");
        int post = Step(attach, "PostHeldGridMessage();");
        int subscribe = Step(attach, "_terminalSession.DataReceived += _terminalDataHandler;");
        int convertEol = Step(attach, "PostTerminalMessage(MsgSetConvertEol");

        post.Should().BeGreaterThan(resolve);
        subscribe.Should().BeGreaterThan(post, "no output can be queued before the hold");
        convertEol.Should().BeGreaterThan(post);

        string poster = ViewSource.HandlerBody(Logic("EmbeddedSshView.xaml.cs"), "private void PostHeldGridMessage(");
        poster.Should().Contain("PostTerminalMessage(PipeHeldGridPolicy.BuildMessage(heldGrid));");
    }

    [Fact]
    public void ThePostGoesThroughTheQueueThatKeepsOrderWhenThePageIsNotReady()
    {
        string post = ViewSource.HandlerBody(Logic("EmbeddedSshView.WebViewMessaging.cs"), "private void PostTerminalMessage(");

        int drain = Step(post, "DrainOutputCoalescer();");
        int ready = Step(post, "if (_terminalReady && TryGetCoreWebView2(out var core))");
        ready.Should().BeGreaterThan(drain, "output already queued precedes the control message");
        post.Should().Contain("_pendingTerminalMessages.Enqueue(message);");
    }

    [Fact]
    public void TheCastRecorderRecordsTheHeldGridAndNoResizeWhileHeld()
    {
        View("EmbeddedSshView.MacrosAndLog.cs").Should().Contain("_heldGrid ?? LastKnownTerminalSize");

        string resize = ViewSource.HandlerBody(Logic("EmbeddedSshView.xaml.cs"), "private void ResizeSession(");
        resize.Should().Contain("if (_heldGrid is null)");
        resize.Should().Contain("WriteResize(clampedColumns, clampedRows);");
    }

    [Fact]
    public void TheHeldStateEndsRightAfterTheSessionEndedMessageIsPosted()
    {
        string disconnected = ViewSource.HandlerBody(
            View("EmbeddedSshView.xaml.cs"),
            "private void OnDisconnected(SshSessionDisconnectInfo disconnectInfo, string? panelReason)");

        disconnected.Should().MatchRegex(
            "\"session-ended:\"\\);\\s*(//[^\\r\\n]*\\s*)*_heldGrid = null;");
    }

    [Fact]
    public void ARecordingStartedWhileConnectingGetsTheHeldSizeOnceWhenTheHoldIsApplied()
    {
        string poster = ViewSource.HandlerBody(Logic("EmbeddedSshView.xaml.cs"), "private void PostHeldGridMessage(");

        poster.Should().Contain("Volatile.Read(ref _castRecorder)?.WriteResize(heldGrid.Columns, heldGrid.Rows);");

        string resize = ViewSource.HandlerBody(Logic("EmbeddedSshView.xaml.cs"), "private void ResizeSession(");
        resize.Should().Contain("if (_heldGrid is null)", "a later pane size is not a resize of the held grid");
    }

    [Fact]
    public void AnUnusableLaunchSizeIsLoggedAndTheViewUsesTheHostLimits()
    {
        string poster = ViewSource.HandlerBody(Logic("EmbeddedSshView.xaml.cs"), "private void PostHeldGridMessage(");
        poster.Should().Contain("PipeHeldGridPolicy.HasUnusableLaunchSize(_terminalSession, _sessionTab?.ConnectionType)");
        poster.Should().Contain("Core.Logging.FileLogger.Warn(");

        string logic = Logic("EmbeddedSshView.xaml.cs");
        logic.Should().Contain("MaxResizeColumns = TerminalSize.MaxColumns;");
        logic.Should().Contain("MaxResizeRows = TerminalSize.MaxRows;");
    }
}
