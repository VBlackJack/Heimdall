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

namespace Heimdall.App.Tests;

/// <summary>
/// Pins two wiring decisions of the tool views: the run button gives its colour back to the accent
/// style once a run ends (it clears its local value instead of setting the body-text brush), and a
/// hosts file that cannot be read is reported through the error line instead of a raw exception text.
/// </summary>
public sealed class ToolRunButtonAndHostsReadSourceTests
{
    [Theory]
    [InlineData("CertInspectorView.xaml.cs", "private void UpdateCheckButtonState(", "BtnCheck")]
    [InlineData("DefaultCredentialView.xaml.cs", "private void UpdateScanButtonState(", "BtnScan")]
    [InlineData("HttpHeaderAnalyzerView.xaml.cs", "private void ApplyBusyButtonState(", "BtnCheck")]
    [InlineData("PingToolView.xaml.cs", "private void ReleaseStartingUiState(", "BtnToggle")]
    [InlineData("SmbEnumeratorView.xaml.cs", "private void ApplyBusyButtonState(", "BtnEnumerate")]
    [InlineData("TcpTracerouteView.xaml.cs", "private void ReleaseTraceUi(", "BtnTrace")]
    public void TheRunButton_ClearsItsLocalForeground_WhenTheRunEnds(string file, string signature, string button)
    {
        AssertStatement(file, signature, [], $"{button}.ClearValue(", $"{button}.ClearValue(Button.ForegroundProperty);");
    }

    [Theory]
    [InlineData("ArpMonitorView.xaml.cs", "private void UpdateMonitoringUi(", "BtnToggle")]
    [InlineData("BannerGrabberView.xaml.cs", "private void RefreshUiFromVm(", "BtnGrab")]
    public void TheRunButton_ClearsItsLocalForeground_InTheIdleBranch(string file, string signature, string button)
    {
        AssertStatement(file, signature, ["else"], $"{button}.ClearValue(", $"{button}.ClearValue(Button.ForegroundProperty);");
    }

    [Theory]
    [InlineData(
        "catch (UnauthorizedAccessException)",
        "ShowErrorState(L(\"ToolHostsEditorReadDenied\"));")]
    [InlineData(
        "catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)",
        "ShowErrorState(L(\"ToolHostsEditorFileNotFound\"));")]
    [InlineData(
        "catch (IOException)",
        "ShowErrorState(L(\"ToolHostsEditorReadFailed\"));")]
    public void TheHostsFileReadFailure_IsShownThroughTheErrorState(string catchClause, string expected)
    {
        AssertStatement(
            "HostsFileEditorView.xaml.cs",
            "private void LoadHostsFile(",
            ["else", catchClause],
            "ShowErrorState(",
            expected);
    }

    /// <summary>
    /// Asserts the call is written as a step of its method, down the chain of enclosing blocks, and
    /// that the whole statement reads as <paramref name="expected"/> in the real source.
    /// </summary>
    private static void AssertStatement(
        string file,
        string signature,
        string[] enclosingAnchors,
        string callAnchor,
        string expected)
    {
        string raw = File.ReadAllText(Path.Combine(
            ViewSource.RepoRoot(), "src", "Heimdall.App", "Views", "Tools", file));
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
