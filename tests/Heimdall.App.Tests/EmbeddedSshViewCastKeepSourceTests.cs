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

using Xunit;

namespace Heimdall.App.Tests;

/// <summary>
/// A recording that ends because the session disconnected or the tab closed is kept for a later
/// export, with no dialog. Read from source because the view needs a desktop to construct.
/// </summary>
public sealed class EmbeddedSshViewCastKeepSourceTests
{
    private const string SilentStopSignature = "private void StopCastRecorderSilently()";
    private const string DisposeSignature = "public void Dispose()";
    private const string DisconnectSignature =
        "private void OnDisconnected(SshSessionDisconnectInfo disconnectInfo, string? panelReason)";
    private const string SilentStopCall = "StopCastRecorderSilently();";

    private static string SilentStop() => SourceStatements.Method(
        SourceStatements.Logic("src", "Heimdall.App", "Views", "EmbeddedSshView.MacrosAndLog.cs"),
        SilentStopSignature);

    [Fact]
    public void TheSilentStop_TakesTheRecorder_StopsIt_ThenKeepsIt()
    {
        string logic = SilentStop();

        SourceStatements.AssertStatementChain(logic, "var recorder = Interlocked.Exchange(ref _castRecorder, null);");
        SourceStatements.AssertStatementChain(logic, "recorder?.Stop();");
        SourceStatements.AssertStatementChain(
            logic,
            "if (recorder is not null)",
            "LastCastRecordingStore.Shared.Keep(recorder, _sessionLogDisplayName);");

        int exchange = logic.IndexOf("Interlocked.Exchange", StringComparison.Ordinal);
        int stop = logic.IndexOf("recorder?.Stop();", StringComparison.Ordinal);
        int keep = logic.IndexOf("LastCastRecordingStore.Shared.Keep", StringComparison.Ordinal);
        Assert.True(exchange < stop && stop < keep, "The recorder must be taken, stopped, then kept.");
    }

    [Fact]
    public void TheSilentStop_AsksNothing_AndExportsNothing()
    {
        string logic = SilentStop();

        Assert.DoesNotContain("ShowChoiceAsync", logic, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveCastRecordingAsync", logic, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveFileDialog", logic, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(DisposeSignature)]
    [InlineData(DisconnectSignature)]
    public void TheTabCloseAndTheDisconnect_EachGoThroughTheSilentStopOnce(string signature)
    {
        string logic = SourceStatements.Method(SourceStatements.ViewLogic(), signature);

        int count = logic
            .Split('\n')
            .Count(line => string.Equals(line.Trim(), SilentStopCall, StringComparison.Ordinal));

        Assert.True(count == 1, $"Expected exactly one '{SilentStopCall}' in {signature}, found {count}.");
    }
}
