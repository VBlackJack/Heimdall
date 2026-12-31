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
using System.Net.Sockets;
using System.Reflection;
using System.Text.RegularExpressions;
using Heimdall.App.ViewModels.Session;
using Heimdall.Ssh;
using Renci.SshNet.Common;

namespace Heimdall.App.Tests;

/// <summary>
/// A terminal drag-drop upload that fails shows a fixed localized sentence chosen by the kind of
/// failure, never the exception text (it can carry a remote path or a server message).
/// </summary>
public class TerminalDropUploadFailureTests
{
    [Fact]
    public void ATimeout_ChoosesTheTimeoutSentence()
    {
        Assert.Equal("TerminalDropUploadFailedTimeout", SessionCoordinator.DropUploadFailureKey(new TimeoutException("/home/u/secret.txt")));
        Assert.Equal("TerminalDropUploadFailedTimeout", SessionCoordinator.DropUploadFailureKey(new SshOperationTimeoutException("late")));
    }

    [Fact]
    public void APermissionDenial_ChoosesThePermissionSentence()
    {
        Assert.Equal("TerminalDropUploadFailedPermission", SessionCoordinator.DropUploadFailureKey(new UnauthorizedAccessException("C:\\x")));
        Assert.Equal("TerminalDropUploadFailedPermission", SessionCoordinator.DropUploadFailureKey(new SftpPermissionDeniedException("/root/x")));
    }

    [Fact]
    public void ALostConnection_ChoosesTheConnectionSentence()
    {
        Assert.Equal("TerminalDropUploadFailedConnection", SessionCoordinator.DropUploadFailureKey(new SshConnectionException("closed")));
        Assert.Equal("TerminalDropUploadFailedConnection", SessionCoordinator.DropUploadFailureKey(new SocketException()));
        Assert.Equal("TerminalDropUploadFailedConnection", SessionCoordinator.DropUploadFailureKey(new System.IO.IOException("pipe")));
    }

    [Fact]
    public void ALocalFileProblem_IsNotReadAsALostConnection()
    {
        Assert.Equal("TerminalDropUploadFailedOther", SessionCoordinator.DropUploadFailureKey(new System.IO.FileNotFoundException("missing")));
        Assert.Equal("TerminalDropUploadFailedOther", SessionCoordinator.DropUploadFailureKey(new System.IO.DirectoryNotFoundException("missing")));
        Assert.Equal("TerminalDropUploadFailedOther", SessionCoordinator.DropUploadFailureKey(new System.IO.PathTooLongException("missing")));
        Assert.Equal(
            "TerminalDropUploadFailedOther",
            SessionCoordinator.DropUploadFailureKey(new System.IO.IOException("in use", unchecked((int)0x80070020))));
    }

    [Fact]
    public void AnyOtherFailure_ChoosesTheGenericSentence()
    {
        Assert.Equal("TerminalDropUploadFailedOther", SessionCoordinator.DropUploadFailureKey(new InvalidOperationException("/etc/shadow")));
    }

    [Fact]
    public void TheFinalCatch_ShowsTheChosenSentence_AndNeverTheExceptionMessage()
    {
        string method = Flatten(SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "Session", "SessionCoordinator.cs"),
            "private async Task UploadDroppedFilesToTerminalAsync("));

        SourceStatements.AssertStatementChain(
            method,
            "catch(Exceptionex)",
            "stringfailureKey=DropUploadFailureKey(ex);");
        SourceStatements.AssertStatementChain(
            method,
            "catch(Exceptionex)",
            "InvokeOnUi(()=>_main.StatusText=_localizer[failureKey]);");

        Assert.DoesNotContain("ex.Message", method, StringComparison.Ordinal);
    }

    [Fact]
    public void TheFailureLog_NeverCarriesTheExceptionMessage()
    {
        // Read unblanked: the log line is an interpolated literal.
        string raw = File.ReadAllText(Path.Combine(
            Views.EmbeddedRdp.ViewSource.RepoRoot(),
            "src", "Heimdall.App", "ViewModels", "Session", "SessionCoordinator.cs"));
        string method = Views.EmbeddedRdp.ViewSource.HandlerBody(raw, "private async Task UploadDroppedFilesToTerminalAsync(");
        string handler = method[method.LastIndexOf("catch (Exception ex)", StringComparison.Ordinal)..];

        Assert.DoesNotContain("ex.Message", handler, StringComparison.Ordinal);
    }

    // Switching tab unloads the terminal view while the session lives on: only the end of the
    // terminal may cancel an upload, and a cancelled one says how far it got.
    [Fact]
    public void TheUpload_IsCancelledByTheEndOfTheSession_NotByTheViewLeavingTheScreen()
    {
        string method = Flatten(SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "Session", "SessionCoordinator.cs"),
            "private async Task UploadDroppedFilesToTerminalAsync("));

        Assert.DoesNotContain(".Unloaded", method, StringComparison.Ordinal);
        SourceStatements.AssertStatementChain(
            method,
            "try",
            "Action<SshSessionDisconnectInfo>onSessionEnded=CancelWhenSessionEnds(uploadCts,shell);");
        SourceStatements.AssertStatementChain(
            method,
            "try",
            "catch(OperationCanceledException)",
            "InvokeOnUi(()=>_main.StatusText=_localizer.Format(");
    }

    // A session can end while the upload's own SFTP connect is completing: the connection is
    // owned before the cancellation is checked, or nothing would close it.
    [Fact]
    public void TheUploadConnection_IsOwnedBeforeTheCancellationIsChecked()
    {
        string method = Flatten(SourceStatements.Method(
            SourceStatements.Logic("src", "Heimdall.App", "ViewModels", "Session", "SessionCoordinator.cs"),
            "private async Task UploadDroppedFilesToTerminalAsync("));

        SourceStatements.AssertStatementChain(
            method,
            "try",
            "try",
            "if(browserisnull)",
            "transientSession=connectResult.Session;uploadCt.ThrowIfCancellationRequested();");
    }

    // The view disposes its session with Disconnect, and a server drop announces the same way.
    [Fact]
    public void TheEndOfTheShellSession_CancelsTheUpload()
    {
        using SshShellSession session = new();
        using CancellationTokenSource source = new();
        SessionCoordinator.CancelWhenSessionEnds(source, session);
        Assert.False(source.IsCancellationRequested);

        typeof(SshShellSession)
            .GetMethod("NotifyDisconnected", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(session, [SshSessionDisconnectInfo.Clean()]);

        Assert.True(source.IsCancellationRequested);
    }

    private static string Flatten(string text) => Regex.Replace(text, @"\s+", string.Empty);
}
